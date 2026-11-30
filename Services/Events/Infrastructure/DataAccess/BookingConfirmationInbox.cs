using Microsoft.EntityFrameworkCore;
using Practicum.Events.Application.Interfaces;

namespace Practicum.Events.Infrastructure.DataAccess;

internal sealed class BookingConfirmationInbox(EventsDbContext context) : IBookingConfirmationInbox
{
    public Task<bool> ContainsAsync(Guid bookingId, CancellationToken cancellationToken) =>
        context.ProcessedBookingConfirmations.AnyAsync(item => item.BookingId == bookingId, cancellationToken);

    public void Add(Guid bookingId) =>
        context.ProcessedBookingConfirmations.Add(new ProcessedBookingConfirmation(bookingId));
}

internal sealed record ProcessedBookingConfirmation(Guid BookingId);
