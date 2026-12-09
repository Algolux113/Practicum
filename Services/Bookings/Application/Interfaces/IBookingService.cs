using Practicum.Bookings.Domain.Models;
using Practicum.Contracts;

namespace Practicum.Bookings.Application.Interfaces;

public interface IBookingService
{
    Task<Booking> GetAsync(Guid id, Guid userId, UserRole role, CancellationToken cancellationToken = default);
    Task<Booking> CreateBookingAsync(Guid eventId, Guid userId, CancellationToken cancellationToken = default, string? idempotencyKey = null);
    Task<BookingStatus> CancelAsync(Guid id, Guid userId, UserRole role, CancellationToken cancellationToken = default);
    Task ApplySeatResultAsync(BookingSeatResult result, CancellationToken cancellationToken);
}
