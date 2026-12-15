using Practicum.Events.Application.Cache;
using Practicum.Events.Application.DTOs;
using Practicum.Events.Application.Interfaces;

namespace Practicum.Events.Application.Services;

public sealed class TopEventsQuery(IEventRepository repository, ICacheService cache, TopEventsCacheOptions options)
{
    private const int Limit = 10;

    public async Task<EventResponse[]> GetAsync(CancellationToken cancellationToken = default)
    {
        var cached = await cache.GetAsync<EventResponse[]>(CacheKeys.TopEvents, cancellationToken);
        if (cached is { Length: <= Limit } && Array.TrueForAll(cached, item => item is not null))
            return cached;

        var events = await repository.GetTopByPopularityAsync(Limit, cancellationToken);
        var response = events.Select(EventResponse.From).ToArray();
        await cache.SetAsync(CacheKeys.TopEvents, response, options.Ttl, cancellationToken);
        return response;
    }
}
