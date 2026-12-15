using Practicum.Events.Application.Cache;
using Practicum.Events.Application.DTOs;
using Practicum.Events.Application.Interfaces;

namespace Practicum.Events.Application.Services;

public sealed class EventCardQuery(IEventService events, ICacheService cache, EventCardCacheOptions options)
{
    public async Task<EventResponse> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var key = CacheKeys.Event(id);
        var cached = await cache.GetAsync<EventResponse>(key, cancellationToken);
        if (cached?.Id == id)
            return cached;

        var eventItem = await events.GetAsync(id, cancellationToken);
        var response = EventResponse.From(eventItem);
        await cache.SetAsync(key, response, options.Ttl, cancellationToken);
        return response;
    }
}
