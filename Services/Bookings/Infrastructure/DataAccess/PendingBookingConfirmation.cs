namespace Practicum.Bookings.Infrastructure.DataAccess;

internal sealed record PendingBookingConfirmation(
    Guid BookingId, Guid EventId, Guid UserId, int SeatCount, DateTimeOffset ConfirmedAt);
