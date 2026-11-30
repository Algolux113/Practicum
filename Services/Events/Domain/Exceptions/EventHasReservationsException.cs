namespace Practicum.Events.Domain.Exceptions;

public sealed class EventHasReservationsException()
    : Exception("Нельзя удалить событие, пока в нём есть занятые места.");
