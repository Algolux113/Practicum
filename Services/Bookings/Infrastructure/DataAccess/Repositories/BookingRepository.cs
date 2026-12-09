using Microsoft.EntityFrameworkCore;
using Practicum.Bookings.Application.Interfaces;
using Practicum.Bookings.Domain.Models;

namespace Practicum.Bookings.Infrastructure.DataAccess.Repositories;

public class BookingRepository(BookingsDbContext context) : IBookingRepository
{
    private readonly BookingsDbContext _context = context;

    public Task<Booking?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        _context.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

    public async Task<Booking?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var tracked = _context.Bookings.Local.FirstOrDefault(entity => entity.Id == id);
        if (tracked is not null)
            await _context.Entry(tracked).ReloadAsync(cancellationToken);

        var query = _context.Bookings.Where(entity => entity.Id == id);
        return await query.SingleOrDefaultAsync(cancellationToken);
    }

    public async Task AddAsync(Booking booking, CancellationToken cancellationToken = default) =>
        await _context.Bookings.AddAsync(booking, cancellationToken);

    public Task LockActiveBookingsAsync(Guid userId, CancellationToken cancellationToken = default) =>
        _context.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({userId}::text, 0))", cancellationToken);

    public Task<Booking?> FindByIdempotencyKeyAsync(Guid userId, string key, CancellationToken cancellationToken) =>
        _context.Bookings.AsNoTracking().SingleOrDefaultAsync(
            b => b.UserId == userId && b.IdempotencyKey == key, cancellationToken);

    public Task<int> CountActiveAsync(Guid userId, CancellationToken cancellationToken = default) =>
        _context.Bookings.CountAsync(b => b.UserId == userId &&
            (b.Status == BookingStatus.Pending || b.Status == BookingStatus.Confirmed), cancellationToken);
}
