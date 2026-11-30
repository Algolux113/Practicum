namespace Practicum.Events.Domain.Models;

public sealed class BookingSeatReservation(Guid bookingId, Guid eventId, int reservedSeats, bool cancelled = false)
{
    public Guid BookingId { get; private set; } = bookingId;
    public Guid EventId { get; private set; } = eventId;
    public int ReservedSeats { get; private set; } = reservedSeats;
    public bool Cancelled { get; private set; } = cancelled;

    public void Cancel() => Cancelled = true;
}
