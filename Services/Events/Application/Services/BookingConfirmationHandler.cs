using Practicum.Contracts;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Domain.Models;

namespace Practicum.Events.Application.Services;

public sealed class BookingConfirmationHandler(
    IEventRepository events,
    IBookingConfirmationInbox inbox,
    IBookingSeatStore seats,
    IUnitOfWork unitOfWork)
{
    public Task<BookingConfirmationResult> HandleAsync(
        BookingConfirmed confirmation, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            if (await inbox.ContainsAsync(confirmation.BookingId, cancellationToken))
                return BookingConfirmationResult.AlreadyProcessed;

            inbox.Add(confirmation.BookingId);
            var reservation = await seats.FindAsync(confirmation.BookingId, cancellationToken);
            if (reservation is not null)
                return BookingConfirmationResult.AlreadyProcessed;

            // Подтверждения старого формата могли быть опубликованы до введения резерва.
            var eventItem = await events.GetForUpdateAsync(confirmation.EventId, cancellationToken: cancellationToken);

            if (eventItem is null)
                return BookingConfirmationResult.EventNotFound;

            if (!eventItem.TryReserveSeats(confirmation.SeatCount))
                return BookingConfirmationResult.InsufficientSeats;

            seats.Add(new BookingSeatReservation(confirmation.BookingId, confirmation.EventId, confirmation.SeatCount));
            return BookingConfirmationResult.Applied;
        }, cancellationToken);
}

public enum BookingConfirmationResult
{
    Applied,
    AlreadyProcessed,
    EventNotFound,
    InsufficientSeats
}
