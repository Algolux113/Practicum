using Practicum.Contracts;

namespace Practicum.Bookings.Application.Interfaces;

public interface IBookingOutbox
{
    void Add(BookingConfirmed confirmation);
    void Add(BookingSeatCommand command);
}
