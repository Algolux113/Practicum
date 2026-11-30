namespace Practicum.Events.Application.Interfaces;

public interface IBookingConfirmationInbox
{
    Task<bool> ContainsAsync(Guid bookingId, CancellationToken cancellationToken);
    void Add(Guid bookingId);
}
