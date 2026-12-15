using Practicum.Contracts;
using Practicum.Events.Application.Cache;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Domain.Models;

namespace Practicum.Events.Application.Services;

public sealed class BookingSeatHandler(
    IEventRepository events, IBookingSeatStore seats, IUnitOfWork unitOfWork,
    EventCardCacheInvalidator cacheInvalidator)
{
    public async Task HandleAsync(ReserveSeats command, CancellationToken cancellationToken)
    {
        var invalidate = await unitOfWork.ExecuteAsync(async () =>
        {
            if (await seats.FindAsync(command.BookingId, cancellationToken) is { } prior)
            {
                if (prior.Cancelled || prior.EventId != command.EventId)
                    return false;

                if (!await seats.HasPendingResultAsync(command.BookingId, cancellationToken))
                    seats.AddResult(new BookingSeatResult(command.BookingId, command.EventId, prior.ReservedSeats > 0));

                // Повтор успешной команды восстанавливает инвалидацию без повторного резерва.
                return prior.ReservedSeats > 0;
            }

            var item = await events.GetForUpdateAsync(command.EventId, cancellationToken: cancellationToken);
            var reserved = item is not null && item.StartAt > DateTime.UtcNow && item.TryReserveSeats();
            seats.Add(new BookingSeatReservation(command.BookingId, command.EventId, reserved ? 1 : 0));
            seats.AddResult(new BookingSeatResult(command.BookingId, command.EventId, reserved));
            return reserved;
        }, cancellationToken);

        if (invalidate)
            await cacheInvalidator.InvalidateAsync(command.EventId);
    }

    public Task HandleAsync(CheckBookingCompletion command, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            var item = await events.GetAsync(command.EventId, includeDeleted: true, cancellationToken: cancellationToken);
            if (item is null || item.EndAt > DateTime.UtcNow ||
                await seats.HasPendingResultAsync(command.BookingId, cancellationToken))
                return false;

            seats.AddResult(new BookingSeatResult(command.BookingId, command.EventId, Reserved: true, Completed: true));
            return true;
        }, cancellationToken);

    public async Task HandleAsync(ReleaseSeats command, CancellationToken cancellationToken)
    {
        var invalidate = await unitOfWork.ExecuteAsync(async () =>
        {
            var reservation = await seats.FindAsync(command.BookingId, cancellationToken);
            if (reservation is null)
            {
                seats.Add(new BookingSeatReservation(command.BookingId, command.EventId, 0, cancelled: true));
                return false;
            }

            if (reservation.EventId != command.EventId)
                return false;

            if (reservation.Cancelled)
                return reservation.ReservedSeats > 0;

            var released = false;
            if (reservation.ReservedSeats > 0)
            {
                var item = await events.GetForUpdateAsync(
                    command.EventId, includeDeleted: true, cancellationToken: cancellationToken);
                if (item is not null)
                {
                    var before = item.AvailableSeats;
                    item.ReleaseSeats(reservation.ReservedSeats);
                    released = item.AvailableSeats != before;
                }
            }

            reservation.Cancel();
            return released;
        }, cancellationToken);

        if (invalidate)
            await cacheInvalidator.InvalidateAsync(command.EventId);
    }
}
