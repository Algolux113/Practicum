using Practicum.Bookings.Domain.Exceptions;
using Practicum.Bookings.Domain.Models;

namespace Practicum.UnitTests;

public sealed class BookingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Create_RequiresBothExternalIdentifiers(bool missingEvent)
    {
        var eventId = missingEvent ? Guid.Empty : Guid.NewGuid();
        var userId = missingEvent ? Guid.NewGuid() : Guid.Empty;
        Assert.Throws<ValidationException>(() => Booking.Create(eventId, userId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancel_WhenCalledAgain_PreservesProcessingTime(bool confirmed)
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid());
        if (confirmed)
            booking.Confirm();

        booking.Cancel();
        var processedAt = booking.ProcessedAt;
        booking.Cancel();
        booking.Reject();

        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.NotNull(processedAt);
        Assert.Equal(processedAt, booking.ProcessedAt);
    }

    [Fact]
    public void Confirm_WhenCalledAgain_PreservesProcessingTime()
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(BookingStatus.Pending, booking.Status);
        Assert.Null(booking.ProcessedAt);

        booking.Confirm();
        var processedAt = booking.ProcessedAt;
        booking.Confirm();

        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.NotNull(processedAt);
        Assert.Equal(processedAt, booking.ProcessedAt);
    }

    [Theory]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Rejected)]
    public void Confirm_WhenBookingHasTerminalStatus_Throws(BookingStatus status)
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid());
        if (status == BookingStatus.Cancelled)
            booking.Cancel();
        else
            booking.Reject();

        Assert.Throws<ValidationException>(booking.Confirm);
        Assert.Equal(status, booking.Status);
    }
}
