using Practicum.Contracts;

namespace Practicum.Bookings.Application.Interfaces;

public interface IBookingMessagePublisher
{
    Task PublishAsync(BookingConfirmed confirmation, CancellationToken cancellationToken);
    Task PublishAsync(BookingSeatCommand command, CancellationToken cancellationToken);
}
