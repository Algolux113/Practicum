using Moq;
using Practicum.Contracts;
using Practicum.Events.Application.Cache;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Application.Services;
using Practicum.Events.Domain.Models;

namespace Practicum.UnitTests;

public sealed class BookingMessageHandlerTests
{
    private readonly Mock<IEventRepository> _events = new();
    private readonly Mock<IBookingSeatStore> _store = new();
    private readonly Mock<IBookingConfirmationInbox> _inbox = new();
    private readonly Mock<ICacheService> _cache = new(MockBehavior.Strict);
    private readonly ObservedUnitOfWork _unitOfWork = new();
    private readonly List<BookingSeatResult> _results = [];
    private readonly Dictionary<Guid, BookingSeatReservation> _reservations = [];
    private readonly HashSet<Guid> _confirmed = [];
    private readonly BookingSeatHandler _seatHandler;
    private readonly BookingConfirmationHandler _confirmationHandler;
    private readonly Event _event;
    private readonly Guid _bookingId = Guid.NewGuid();

    public BookingMessageHandlerTests()
    {
        var start = DateTime.UtcNow.AddDays(1);
        _event = Event.Create("Тест", null, start, start.AddHours(1), 4);
        _events.Setup(repository => repository.GetForUpdateAsync(_event.Id, It.IsAny<bool>(), default))
            .ReturnsAsync((Guid _, bool includeDeleted, CancellationToken _) =>
                !_event.IsDeleted || includeDeleted ? _event : null);
        _store.Setup(store => store.FindAsync(It.IsAny<Guid>(), default))
            .ReturnsAsync((Guid id, CancellationToken _) => _reservations.GetValueOrDefault(id));
        _store.Setup(store => store.Add(It.IsAny<BookingSeatReservation>()))
            .Callback<BookingSeatReservation>(reservation => _reservations.Add(reservation.BookingId, reservation));
        _store.Setup(store => store.HasPendingResultAsync(It.IsAny<Guid>(), default))
            .ReturnsAsync((Guid id, CancellationToken _) => _results.Any(result => result.BookingId == id));
        _store.Setup(store => store.AddResult(It.IsAny<BookingSeatResult>()))
            .Callback<BookingSeatResult>(_results.Add);
        _inbox.Setup(inbox => inbox.ContainsAsync(It.IsAny<Guid>(), default))
            .ReturnsAsync((Guid id, CancellationToken _) => _confirmed.Contains(id));
        _inbox.Setup(inbox => inbox.Add(It.IsAny<Guid>())).Callback<Guid>(id => _confirmed.Add(id));
        _cache.Setup(cache => cache.RemoveAsync(CacheKeys.Event(_event.Id), CancellationToken.None))
            .Returns(Task.CompletedTask);
        var invalidator = new EventCardCacheInvalidator(_cache.Object);
        _seatHandler = new BookingSeatHandler(_events.Object, _store.Object, _unitOfWork, invalidator);
        _confirmationHandler = new BookingConfirmationHandler(
            _events.Object, _inbox.Object, _store.Object, _unitOfWork, invalidator);
    }

    [Fact]
    public async Task CancellationBeforeReservation_PreventsLateReservationAndConfirmation()
    {
        await Command(cancel: true);
        await Command(cancel: false);
        await Command(cancel: true);
        Assert.Equal(BookingConfirmationResult.AlreadyProcessed, await Confirm(1));

        Assert.True(_reservations[_bookingId].Cancelled);
        Assert.Equal(0, _reservations[_bookingId].ReservedSeats);
        Assert.Empty(_results);
        Assert.Equal(4, _event.AvailableSeats);
        _events.VerifyNoOtherCalls();
        _cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RepeatedCommands_DoNotReserveOrReleaseTwice()
    {
        await Command(cancel: false);
        await Command(cancel: false);
        Assert.Equal(new BookingSeatResult(_bookingId, _event.Id, true), Assert.Single(_results));
        Assert.Equal(3, _event.AvailableSeats);
        VerifyInvalidations(2);

        await Command(cancel: true);
        Assert.Equal(4, _event.AvailableSeats);
        Assert.True(_event.TryReserveSeats());
        await Command(cancel: true);
        Assert.Equal(3, _event.AvailableSeats);
        VerifyInvalidations(4);
    }

    [Fact]
    public async Task Reconciliation_RepublishesMissingResultWithoutReservingAgain()
    {
        await Command(cancel: false);
        _results.Clear();

        await Command(cancel: false);

        Assert.Equal(new BookingSeatResult(_bookingId, _event.Id, true), Assert.Single(_results));
        Assert.Equal(3, _event.AvailableSeats);
        VerifyInvalidations(2);
    }

    [Fact]
    public async Task CompletionCheck_UsesCurrentEndTimeWithoutChangingSeats()
    {
        _events.Setup(repository => repository.GetAsync(_event.Id, true, default)).ReturnsAsync(_event);
        var command = new CheckBookingCompletion(_bookingId, _event.Id);
        await _seatHandler.HandleAsync(command, default);
        Assert.Empty(_results);

        var past = DateTime.UtcNow.AddHours(-2);
        _event.Update(_event.Title, null, past, past.AddHours(1), 4);
        await _seatHandler.HandleAsync(command, default);
        await _seatHandler.HandleAsync(command, default);

        Assert.True(Assert.Single(_results).Completed);
        Assert.Equal(4, _event.AvailableSeats);
        _cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Cancellation_ReturnsSeatFromPreviouslyDeletedEvent()
    {
        // Снимок данных, созданных до запрета удаления с резервами.
        _event.Delete();
        Assert.True(_event.TryReserveSeats());
        _reservations.Add(_bookingId, new BookingSeatReservation(_bookingId, _event.Id, 1));

        await Command(cancel: true);

        Assert.Equal(4, _event.AvailableSeats);
        Assert.True(_reservations[_bookingId].Cancelled);
    }

    [Fact]
    public async Task CancellationForDifferentEvent_LeavesReservationActive()
    {
        await Command(cancel: false);
        await _seatHandler.HandleAsync(new ReleaseSeats(_bookingId, Guid.NewGuid()), default);

        Assert.False(_reservations[_bookingId].Cancelled);
        Assert.Equal(3, _event.AvailableSeats);
    }

    [Theory]
    [InlineData("full")]
    [InlineData("deleted")]
    [InlineData("missing")]
    [InlineData("started")]
    public async Task Reservation_WhenUnavailable_RejectsOnce(string reason)
    {
        var eventId = _event.Id;
        if (reason == "full")
            Assert.True(_event.TryReserveSeats(4));
        else if (reason == "deleted")
            _event.Delete();
        else if (reason == "missing")
            eventId = Guid.NewGuid();
        else
        {
            var start = DateTime.UtcNow.AddHours(-1);
            _event.Update(_event.Title, null, start, start.AddHours(2), 4);
        }
        var before = _event.AvailableSeats;
        var command = new ReserveSeats(_bookingId, eventId);

        await _seatHandler.HandleAsync(command, default);
        await _seatHandler.HandleAsync(command, default);
        await _seatHandler.HandleAsync(new ReleaseSeats(_bookingId, eventId), default);

        Assert.Equal(new BookingSeatResult(_bookingId, eventId, false), Assert.Single(_results));
        Assert.Equal(0, _reservations[_bookingId].ReservedSeats);
        Assert.Equal(before, _event.AvailableSeats);
        _cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ConfirmationForExistingReservation_RecordsInboxWithoutReducingSeats()
    {
        await Command(cancel: false);

        Assert.Equal(BookingConfirmationResult.AlreadyProcessed, await Confirm(3));
        Assert.Contains(_bookingId, _confirmed);
        Assert.Equal(3, _event.AvailableSeats);
        VerifyInvalidations(1);
    }

    [Fact]
    public async Task LegacyConfirmation_ReservesSeatCountOnceAndCancellationReturnsIt()
    {
        Assert.Equal(BookingConfirmationResult.Applied, await Confirm(3));
        Assert.Equal(BookingConfirmationResult.AlreadyProcessed, await Confirm(3));
        Assert.Equal(3, _reservations[_bookingId].ReservedSeats);
        Assert.Equal(1, _event.AvailableSeats);
        VerifyInvalidations(2);

        await Command(cancel: true);
        Assert.Equal(4, _event.AvailableSeats);
    }

    [Theory]
    [InlineData(false, BookingConfirmationResult.EventNotFound)]
    [InlineData(true, BookingConfirmationResult.InsufficientSeats)]
    public async Task LegacyConfirmation_WhenUnavailable_RecordsOutcomeWithoutReservation(
        bool eventExists, BookingConfirmationResult expected)
    {
        if (!eventExists)
            _event.Delete();

        Assert.Equal(expected, await Confirm(5));
        Assert.Equal(BookingConfirmationResult.AlreadyProcessed, await Confirm(5));
        Assert.Empty(_reservations);
        Assert.Equal(4, _event.AvailableSeats);
        _cache.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task SeatCommand_InvalidatesOnlyWhenUnitOfWorkSucceeds(bool reserve, bool rollback)
    {
        if (!reserve)
        {
            Assert.True(_event.TryReserveSeats());
            _reservations.Add(_bookingId, new BookingSeatReservation(_bookingId, _event.Id, 1));
        }

        _unitOfWork.BeforeCommit = () =>
        {
            _cache.VerifyNoOtherCalls();
            if (rollback)
                throw new InvalidOperationException("Сохранение не выполнено.");
        };

        if (rollback)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Command(cancel: !reserve));
            _cache.VerifyNoOtherCalls();
        }
        else
        {
            await Command(cancel: !reserve);
            VerifyInvalidations(1);
        }
    }

    [Fact]
    public async Task SuccessfulReservation_WhenStoppingAfterCommit_AttemptsInvalidation()
    {
        using var stopping = new CancellationTokenSource();
        _events.Setup(repository => repository.GetForUpdateAsync(_event.Id, false, stopping.Token))
            .ReturnsAsync(_event);
        _unitOfWork.AfterCommit = stopping.Cancel;

        await _seatHandler.HandleAsync(new ReserveSeats(_bookingId, _event.Id), stopping.Token);

        Assert.Equal(3, _event.AvailableSeats);
        VerifyInvalidations(1);
    }

    private void VerifyInvalidations(int count)
    {
        _cache.Verify(cache => cache.RemoveAsync(CacheKeys.Event(_event.Id), CancellationToken.None), Times.Exactly(count));
        _cache.VerifyNoOtherCalls();
    }

    private Task Command(bool cancel) =>
        cancel
            ? _seatHandler.HandleAsync(new ReleaseSeats(_bookingId, _event.Id), default)
            : _seatHandler.HandleAsync(new ReserveSeats(_bookingId, _event.Id), default);

    private Task<BookingConfirmationResult> Confirm(int count) =>
        _confirmationHandler.HandleAsync(
            new BookingConfirmed(_bookingId, _event.Id, Guid.NewGuid(), count, DateTimeOffset.UtcNow), default);

    private sealed class ObservedUnitOfWork : IUnitOfWork
    {
        public Action? BeforeCommit { get; set; }
        public Action? AfterCommit { get; set; }

        public async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken = default)
        {
            var result = await operation();
            BeforeCommit?.Invoke();
            AfterCommit?.Invoke();
            return result;
        }
    }
}
