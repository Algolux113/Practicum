using Moq;
using Practicum.Bookings.Application.Interfaces;
using Practicum.Bookings.Application.Services;
using Practicum.Bookings.Domain.Exceptions;
using Practicum.Bookings.Domain.Models;
using Practicum.Contracts;

namespace Practicum.UnitTests;

public sealed class BookingServiceTests
{
    private readonly Mock<IBookingRepository> _repository = new();
    private readonly Mock<IBookingOutbox> _outbox = new();
    private readonly Booking _booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid());
    private readonly BookingService _service;

    public BookingServiceTests()
    {
        _service = new BookingService(_repository.Object, _outbox.Object, new ImmediateUnitOfWork());
        _repository.Setup(repo => repo.GetAsync(_booking.Id, default)).ReturnsAsync(_booking);
        _repository.Setup(repo => repo.GetForUpdateAsync(_booking.Id, default)).ReturnsAsync(_booking);
    }

    [Fact]
    public async Task Create_LocksOwnerBeforeCountingAndWritesReservationCommand()
    {
        var operations = new List<string>();
        _repository.Setup(repo => repo.LockActiveBookingsAsync(_booking.UserId, default))
            .Callback(() => operations.Add("lock")).Returns(Task.CompletedTask);
        _repository.Setup(repo => repo.CountActiveAsync(_booking.UserId, default))
            .Callback(() => operations.Add("count")).ReturnsAsync(9);
        _repository.Setup(repo => repo.AddAsync(It.IsAny<Booking>(), default))
            .Callback(() => operations.Add("add")).Returns(Task.CompletedTask);

        var created = await _service.CreateBookingAsync(_booking.EventId, _booking.UserId);

        Assert.Equal(BookingStatus.Pending, created.Status);
        Assert.Equal(_booking.UserId, created.UserId);
        Assert.Equal(new[] { "lock", "count", "add" }, operations);
        _repository.Verify(repo => repo.AddAsync(created, default), Times.Once);
        _outbox.Verify(outbox => outbox.Add(new ReserveSeats(created.Id, _booking.EventId)), Times.Once);
        _outbox.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_AtLimitDoesNotWriteBookingOrOutbox()
    {
        _repository.Setup(repo => repo.CountActiveAsync(_booking.UserId, default)).ReturnsAsync(10);

        await Assert.ThrowsAsync<ActiveBookingLimitExceededException>(() =>
            _service.CreateBookingAsync(_booking.EventId, _booking.UserId));

        _repository.Verify(repo => repo.AddAsync(It.IsAny<Booking>(), default), Times.Never);
        _outbox.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Get_AllowsOwnerAndAdmin(bool admin)
    {
        var loaded = await _service.GetAsync(
            _booking.Id, admin ? Guid.NewGuid() : _booking.UserId, admin ? UserRole.Admin : UserRole.User);
        Assert.Same(_booking, loaded);
    }

    [Fact]
    public async Task GetAndCancel_RejectForeignBookingAndMissingId()
    {
        var other = Guid.NewGuid();
        var missing = Guid.NewGuid();
        await Assert.ThrowsAsync<ForbiddenOperationException>(() => _service.GetAsync(_booking.Id, other, UserRole.User));
        await Assert.ThrowsAsync<ForbiddenOperationException>(() => _service.CancelAsync(_booking.Id, other, UserRole.User));
        await Assert.ThrowsAsync<NotFoundException>(() => _service.GetAsync(missing, other, UserRole.Admin));
        await Assert.ThrowsAsync<NotFoundException>(() => _service.CancelAsync(missing, other, UserRole.Admin));
        _outbox.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancel_EnqueuesOneReleaseAndIgnoresLateReservationResult(bool confirmed)
    {
        if (confirmed)
            _booking.Confirm();

        Assert.Equal(BookingStatus.Cancelled, await _service.CancelAsync(_booking.Id, _booking.UserId, UserRole.User));
        Assert.Equal(BookingStatus.Cancelled, await _service.CancelAsync(_booking.Id, Guid.NewGuid(), UserRole.Admin));
        await ApplyResult(reserved: true);

        Assert.Equal(BookingStatus.Cancelled, _booking.Status);
        _outbox.Verify(outbox => outbox.Add(new ReleaseSeats(_booking.Id, _booking.EventId)), Times.Once);
        _outbox.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Cancel_RejectedBookingDoesNotEnqueueRelease()
    {
        _booking.Reject();

        await Assert.ThrowsAsync<ValidationException>(() =>
            _service.CancelAsync(_booking.Id, _booking.UserId, UserRole.User));

        _outbox.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SuccessfulResult_ConfirmsAndEnqueuesOneMatchingEvent()
    {
        await ApplyResult(reserved: true);
        await ApplyResult(reserved: true);
        await ApplyResult(reserved: false);

        Assert.Equal(BookingStatus.Confirmed, _booking.Status);
        _outbox.Verify(outbox => outbox.Add(new BookingConfirmed(
            _booking.Id, _booking.EventId, _booking.UserId, 1,
            new DateTimeOffset(_booking.ProcessedAt!.Value))), Times.Once);
        _outbox.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeniedResult_RejectsAndCannotBeReversed()
    {
        await ApplyResult(reserved: false);
        await ApplyResult(reserved: true);

        Assert.Equal(BookingStatus.Rejected, _booking.Status);
        _outbox.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResultForMissingBookingOrWrongEvent_IsIgnored()
    {
        await _service.ApplySeatResultAsync(new BookingSeatResult(Guid.NewGuid(), _booking.EventId, true), default);
        await _service.ApplySeatResultAsync(new BookingSeatResult(_booking.Id, Guid.NewGuid(), true), default);

        Assert.Equal(BookingStatus.Pending, _booking.Status);
        _outbox.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_ReusesKeyForSameEventEvenAtLimit()
    {
        _repository.Setup(repo => repo.FindByIdempotencyKeyAsync(_booking.UserId, "retry", default))
            .ReturnsAsync(_booking);
        var saved = await _service.CreateBookingAsync(_booking.EventId, _booking.UserId, idempotencyKey: "retry");
        Assert.Same(_booking, saved);
        await Assert.ThrowsAsync<IdempotencyConflictException>(() =>
            _service.CreateBookingAsync(Guid.NewGuid(), _booking.UserId, idempotencyKey: "retry"));
        _repository.Verify(repo => repo.CountActiveAsync(_booking.UserId, default), Times.Never);
        _outbox.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Completion_OnlyTransitionsConfirmedAndDoesNotReleaseSeats()
    {
        var result = new BookingSeatResult(_booking.Id, _booking.EventId, Reserved: true, Completed: true);
        await _service.ApplySeatResultAsync(result, default);
        Assert.Equal(BookingStatus.Pending, _booking.Status);

        _booking.Confirm();
        await _service.ApplySeatResultAsync(result, default);
        await _service.ApplySeatResultAsync(result, default);
        Assert.Equal(BookingStatus.Completed, _booking.Status);
        _outbox.VerifyNoOtherCalls();
    }

    private Task ApplyResult(bool reserved) =>
        _service.ApplySeatResultAsync(new BookingSeatResult(_booking.Id, _booking.EventId, reserved), default);

    private sealed class ImmediateUnitOfWork : IUnitOfWork
    {
        public Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken = default) => operation();
    }
}
