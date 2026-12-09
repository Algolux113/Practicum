using Practicum.Bookings.Domain.Exceptions;

namespace Practicum.Bookings.Domain.Models;

public class Booking
{
    private Booking() { }

    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public Guid UserId { get; private set; }
    public BookingStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? ProcessedAt { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public DateTime? NextCheckAt { get; private set; }

    public static Booking Create(Guid eventId, Guid userId, string? idempotencyKey = null)
    {
        if (eventId == Guid.Empty)
            throw new ValidationException(nameof(eventId), "Идентификатор события обязателен.");
        if (userId == Guid.Empty)
            throw new ValidationException(nameof(userId), "Идентификатор пользователя обязателен.");

        if (idempotencyKey is not null && (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128 || idempotencyKey.Contains(',') || idempotencyKey.Any(char.IsControl)))
            throw new ValidationException(nameof(IdempotencyKey), "Некорректный ключ идемпотентности.");

        return new Booking
        {
            Id = Guid.NewGuid(), EventId = eventId, UserId = userId,
            Status = BookingStatus.Pending, CreatedAt = DateTime.UtcNow, IdempotencyKey = idempotencyKey
        };
    }

    public void Confirm()
    {
        if (Status == BookingStatus.Confirmed)
            return;
        if (Status == BookingStatus.Rejected)
            throw new ValidationException(nameof(Status), "Отклонённую бронь нельзя подтвердить.");
        if (Status == BookingStatus.Cancelled)
            throw new ValidationException(nameof(Status), "Отменённую бронь нельзя подтвердить.");
        Status = BookingStatus.Confirmed;
        ProcessedAt = DateTime.UtcNow;
    }

    public void Reject()
    {
        if (Status is BookingStatus.Rejected or BookingStatus.Cancelled)
            return;
        Status = BookingStatus.Rejected;
        ProcessedAt = DateTime.UtcNow;
    }

    public void ScheduleCheck(DateTime nextCheckAt) => NextCheckAt = nextCheckAt;

    public void Complete()
    {
        if (Status != BookingStatus.Confirmed)
            return;
        Status = BookingStatus.Completed;
        ProcessedAt = DateTime.UtcNow;
    }

    public void Cancel()
    {
        if (Status == BookingStatus.Cancelled)
            return;
        if (Status is BookingStatus.Rejected or BookingStatus.Completed)
            throw new ValidationException(nameof(Status), "Отклонённую или завершённую бронь нельзя отменить.");
        Status = BookingStatus.Cancelled;
        ProcessedAt = DateTime.UtcNow;
    }
}