using Practicum.Contracts;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Domain.Models;

namespace Practicum.Events.Application.Services;

public sealed class BookingSeatHandler(IEventRepository events, IBookingSeatStore seats, IUnitOfWork unitOfWork)
{
    public Task HandleAsync(ReserveSeats command, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            if (await seats.FindAsync(command.BookingId, cancellationToken) is { } prior)
            {
                if (!prior.Cancelled && prior.EventId == command.EventId &&
                    !await seats.HasPendingResultAsync(command.BookingId, cancellationToken))
                    seats.AddResult(new BookingSeatResult(command.BookingId, command.EventId, prior.ReservedSeats > 0));
                return true;
            }

            var item = await events.GetForUpdateAsync(command.EventId, cancellationToken: cancellationToken);
            var reserved = item is not null && item.StartAt > DateTime.UtcNow && item.TryReserveSeats();
            seats.Add(new BookingSeatReservation(command.BookingId, command.EventId, reserved ? 1 : 0));
            seats.AddResult(new BookingSeatResult(command.BookingId, command.EventId, reserved));
            return true;
        }, cancellationToken);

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

    public Task HandleAsync(ReleaseSeats command, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            var reservation = await seats.FindAsync(command.BookingId, cancellationToken);
            if (reservation is null)
            {
                seats.Add(new BookingSeatReservation(command.BookingId, command.EventId, 0, cancelled: true));
                return true;
            }

            if (reservation.Cancelled || reservation.EventId != command.EventId)
                return false;

            if (reservation.ReservedSeats > 0)
            {
                var item = await events.GetForUpdateAsync(
                    command.EventId, includeDeleted: true, cancellationToken: cancellationToken);
                item?.ReleaseSeats(reservation.ReservedSeats);
            }

            reservation.Cancel();
            return true;
        }, cancellationToken);
}
