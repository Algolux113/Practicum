using Microsoft.EntityFrameworkCore;
using Practicum.Contracts;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Domain.Models;

namespace Practicum.Events.Infrastructure.DataAccess;

internal sealed class BookingSeatStore(EventsDbContext context) : IBookingSeatStore
{
    public Task<BookingSeatReservation?> FindAsync(Guid bookingId, CancellationToken cancellationToken) =>
        context.BookingSeatReservations.SingleOrDefaultAsync(item => item.BookingId == bookingId, cancellationToken);

    public void Add(BookingSeatReservation reservation) => context.BookingSeatReservations.Add(reservation);

    public Task<bool> HasPendingResultAsync(Guid bookingId, CancellationToken cancellationToken) =>
        context.PendingSeatResults.AnyAsync(item => item.BookingId == bookingId, cancellationToken);

    public void AddResult(BookingSeatResult result) =>
        context.PendingSeatResults.Add(new PendingSeatResult(result.BookingId, result.EventId, result.Reserved, result.Completed));
}

internal sealed record PendingSeatResult(Guid BookingId, Guid EventId, bool Reserved, bool Completed);
