using Practicum.Contracts;
using Practicum.Events.Domain.Models;

namespace Practicum.Events.Application.Interfaces;

public interface IBookingSeatStore
{
    Task<BookingSeatReservation?> FindAsync(Guid bookingId, CancellationToken cancellationToken);
    void Add(BookingSeatReservation reservation);
    void AddResult(BookingSeatResult result);
}
