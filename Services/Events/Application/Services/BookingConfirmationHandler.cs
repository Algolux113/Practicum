using Practicum.Contracts;
using Practicum.Events.Application.Cache;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Domain.Models;

namespace Practicum.Events.Application.Services;

public sealed class BookingConfirmationHandler(
    IEventRepository events,
    IBookingConfirmationInbox inbox,
    IBookingSeatStore seats,
    IUnitOfWork unitOfWork,
    EventCardCacheInvalidator cacheInvalidator)
{
    public async Task<BookingConfirmationResult> HandleAsync(
        BookingConfirmed confirmation, CancellationToken cancellationToken)
    {
        var (result, invalidate) = await unitOfWork.ExecuteAsync(async () =>
        {
            if (await inbox.ContainsAsync(confirmation.BookingId, cancellationToken))
            {
                // У старого подтверждения резерв мог появиться до сбоя при инвалидации.
                var prior = await seats.FindAsync(confirmation.BookingId, cancellationToken);
                return (BookingConfirmationResult.AlreadyProcessed,
                    prior is { ReservedSeats: > 0 } && prior.EventId == confirmation.EventId);
            }

            inbox.Add(confirmation.BookingId);
            var reservation = await seats.FindAsync(confirmation.BookingId, cancellationToken);
            if (reservation is not null)
                return (BookingConfirmationResult.AlreadyProcessed, false);

            // Подтверждения старого формата могли быть опубликованы до введения резерва.
            var eventItem = await events.GetForUpdateAsync(confirmation.EventId, cancellationToken: cancellationToken);
            if (eventItem is null)
                return (BookingConfirmationResult.EventNotFound, false);

            if (!eventItem.TryReserveSeats(confirmation.SeatCount))
                return (BookingConfirmationResult.InsufficientSeats, false);

            seats.Add(new BookingSeatReservation(confirmation.BookingId, confirmation.EventId, confirmation.SeatCount));
            return (BookingConfirmationResult.Applied, true);
        }, cancellationToken);

        if (invalidate)
            await cacheInvalidator.InvalidateAsync(confirmation.EventId);

        return result;
    }
}

public enum BookingConfirmationResult
{
    Applied,
    AlreadyProcessed,
    EventNotFound,
    InsufficientSeats
}
