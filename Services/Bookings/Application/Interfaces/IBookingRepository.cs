using Practicum.Bookings.Domain.Models;

namespace Practicum.Bookings.Application.Interfaces;

public interface IBookingRepository
{
    Task<Booking?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Booking?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default);
    Task AddAsync(Booking booking, CancellationToken cancellationToken = default);
    Task LockActiveBookingsAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<Booking?> FindByIdempotencyKeyAsync(Guid userId, string key, CancellationToken cancellationToken);
    Task<int> CountActiveAsync(Guid userId, CancellationToken cancellationToken = default);
}
