using Practicum.Bookings.Domain.Exceptions;
using Practicum.Bookings.Application.Interfaces;
using Practicum.Bookings.Domain.Models;
using Practicum.Contracts;

namespace Practicum.Bookings.Application.Services;

public class BookingService(
    IBookingRepository bookingRepository,
    IBookingOutbox confirmationOutbox,
    IUnitOfWork unitOfWork) : IBookingService
{
    private const int ActiveBookingLimit = 10;

    public async Task<Booking> GetAsync(Guid id, Guid userId, UserRole role, CancellationToken cancellationToken = default)
    {
        var booking = await bookingRepository.GetAsync(id, cancellationToken)
            ?? throw new NotFoundException("Booking", id);
        EnsureAccess(booking, userId, role);
        return booking;
    }

    public Task<Booking> CreateBookingAsync(Guid eventId, Guid userId, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            var booking = Booking.Create(eventId, userId);
            await bookingRepository.LockActiveBookingsAsync(userId, cancellationToken);
            if (await bookingRepository.CountActiveAsync(userId, cancellationToken) >= ActiveBookingLimit)
                throw new ActiveBookingLimitExceededException(ActiveBookingLimit);

            await bookingRepository.AddAsync(booking, cancellationToken);
            confirmationOutbox.Add(new ReserveSeats(booking.Id, booking.EventId));
            return booking;
        }, cancellationToken);

    public Task<BookingStatus> CancelAsync(
        Guid id, Guid userId, UserRole role, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            var booking = await GetForUpdateAsync(id, cancellationToken);
            EnsureAccess(booking, userId, role);
            if (booking.Status == BookingStatus.Cancelled)
                return booking.Status;

            booking.Cancel();
            confirmationOutbox.Add(new ReleaseSeats(booking.Id, booking.EventId));
            return booking.Status;
        }, cancellationToken);

    public Task ApplySeatResultAsync(BookingSeatResult result, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            var booking = await bookingRepository.GetForUpdateAsync(result.BookingId, cancellationToken);
            if (booking is null || booking.EventId != result.EventId || booking.Status != BookingStatus.Pending)
                return false;

            if (!result.Reserved)
                booking.Reject();
            else
            {
                booking.Confirm();
                confirmationOutbox.Add(new BookingConfirmed(
                    booking.Id, booking.EventId, booking.UserId, SeatCount: 1,
                    ConfirmedAt: new DateTimeOffset(booking.ProcessedAt!.Value)));
            }
            return true;
        }, cancellationToken);

    private async Task<Booking> GetForUpdateAsync(Guid id, CancellationToken cancellationToken) =>
        await bookingRepository.GetForUpdateAsync(id, cancellationToken)
        ?? throw new NotFoundException("Booking", id);

    private static void EnsureAccess(Booking booking, Guid userId, UserRole role)
    {
        if (userId == Guid.Empty || (role != UserRole.Admin && booking.UserId != userId))
            throw new ForbiddenOperationException();
    }
}
