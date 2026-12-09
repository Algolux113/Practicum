namespace Practicum.Bookings.Domain.Exceptions;

public sealed class IdempotencyConflictException()
    : Exception("Этот ключ идемпотентности уже использован для другого события.")
{
}
