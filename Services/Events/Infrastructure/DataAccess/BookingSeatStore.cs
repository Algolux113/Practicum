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

    public void AddResult(BookingSeatResult result) =>
        context.PendingSeatResults.Add(new PendingSeatResult(result.BookingId, result.EventId, result.Reserved));
}

internal sealed record PendingSeatResult(Guid BookingId, Guid EventId, bool Reserved);
