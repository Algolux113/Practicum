using Practicum.Bookings.Application.Interfaces;
using Practicum.Contracts;

namespace Practicum.Bookings.Infrastructure.DataAccess;

internal sealed class BookingOutbox(BookingsDbContext context) : IBookingOutbox
{
    public void Add(BookingConfirmed confirmation) =>
        context.PendingConfirmations.Add(new PendingBookingConfirmation(
            confirmation.BookingId, confirmation.EventId, confirmation.UserId,
            confirmation.SeatCount, confirmation.ConfirmedAt));

    public void Add(BookingSeatCommand command) =>
        context.PendingSeatCommands.Add(new PendingSeatCommand(
            Guid.NewGuid(), command.BookingId, command.EventId, command is ReleaseSeats, DateTime.UtcNow, command is CheckBookingCompletion));
}

internal sealed record PendingSeatCommand(Guid Id, Guid BookingId, Guid EventId, bool Cancel, DateTime CreatedAt, bool CheckCompletion);
