using Practicum.Events.Application.Interfaces;

namespace Practicum.Events.Application.Cache;

public sealed class EventCardCacheInvalidator(ICacheService cache)
{
    // Вызывается после фиксации PostgreSQL. Отмена запроса не отменяет попытку удалить ключ.
    public Task InvalidateAsync(Guid eventId) =>
        cache.RemoveAsync(CacheKeys.Event(eventId), CancellationToken.None);
}
