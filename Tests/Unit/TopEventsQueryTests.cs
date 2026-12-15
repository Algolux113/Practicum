using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Practicum.Events.Application.Cache;
using Practicum.Events.Application.DTOs;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Application.Services;
using Practicum.Events.Domain.Models;
using Practicum.Events.Infrastructure.Caching;
using StackExchange.Redis;

namespace Practicum.UnitTests;

public sealed class TopEventsQueryTests
{
    private const string Key = "events:top10";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(43);
    private readonly Mock<IEventRepository> _repository = new(MockBehavior.Strict);
    private readonly Mock<ICacheService> _cache = new(MockBehavior.Strict);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetAsync_CacheHitReturnsArrayWithoutRepositoryOrCacheWrite(bool empty)
    {
        EventResponse[] cached = empty ? [] : [EventResponse.From(CreateEvent("Концерт", 5))];
        _cache.Setup(cache => cache.GetAsync<EventResponse[]>(Key, CancellationToken.None)).ReturnsAsync(cached);

        Assert.Same(cached, await CreateQuery().GetAsync());

        _repository.VerifyNoOtherCalls();
        _cache.Verify(cache => cache.GetAsync<EventResponse[]>(Key, CancellationToken.None), Times.Once);
        _cache.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetAsync_CacheMissStoresRepositoryResultWithConfiguredTtl(bool empty)
    {
        using var request = new CancellationTokenSource();
        var token = request.Token;
        Event[] events = empty ? [] : [CreateEvent("Первое", 4), CreateEvent("Второе", 10)];
        var expected = events.Select(EventResponse.From).ToArray();
        _cache.Setup(cache => cache.GetAsync<EventResponse[]>(Key, token)).ReturnsAsync((EventResponse[]?)null);
        _repository.Setup(repository => repository.GetTopByPopularityAsync(10, token)).ReturnsAsync(events);
        _cache.Setup(cache => cache.SetAsync(Key, It.Is<EventResponse[]>(items => items.SequenceEqual(expected)),
            CacheTtl, token)).Returns(Task.CompletedTask);

        Assert.Equal(expected, await CreateQuery().GetAsync(token));

        _repository.Verify(repository => repository.GetTopByPopularityAsync(10, token), Times.Once);
        _cache.Verify(cache => cache.SetAsync(Key, It.Is<EventResponse[]>(items => items.SequenceEqual(expected)),
            CacheTtl, token), Times.Once);
    }

    [Fact]
    public async Task GetAsync_OversizedCachedArrayIsReplacedFromRepository()
    {
        var card = EventResponse.From(CreateEvent("Концерт", 5));
        _cache.Setup(cache => cache.GetAsync<EventResponse[]>(Key, CancellationToken.None))
            .ReturnsAsync(Enumerable.Repeat(card, 11).ToArray());
        _repository.Setup(repository => repository.GetTopByPopularityAsync(10, CancellationToken.None))
            .ReturnsAsync(Array.Empty<Event>());
        _cache.Setup(cache => cache.SetAsync(Key, It.Is<EventResponse[]>(items => items.Length == 0),
            CacheTtl, CancellationToken.None)).Returns(Task.CompletedTask);

        Assert.Empty(await CreateQuery().GetAsync());
        _repository.Verify(repository => repository.GetTopByPopularityAsync(10, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task GetAsync_RedisReadAndWriteFailureReturnsRepositoryResult()
    {
        var database = new Mock<IDatabase>(MockBehavior.Strict);
        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(multiplexer => multiplexer.GetDatabase(-1, null)).Returns(database.Object);
        var cache = new RedisCacheService(connection.Object, Options.Create(new RedisOptions()),
            NullLogger<RedisCacheService>.Instance);
        var unavailable = new RedisConnectionException(ConnectionFailureType.UnableToConnect, CommandFlags.None,
            "Redis недоступен.", null, default);
        database.Setup(db => db.StringGetAsync(Key, CommandFlags.None)).ThrowsAsync(unavailable);
        database.Setup(db => db.StringSetAsync(Key, It.IsAny<RedisValue>(), CacheTtl, false, When.Always, CommandFlags.None))
            .ThrowsAsync(unavailable);
        var item = CreateEvent("Фестиваль", 100);
        _repository.Setup(repository => repository.GetTopByPopularityAsync(10, CancellationToken.None))
            .ReturnsAsync(new[] { item });

        Assert.Equal(EventResponse.From(item), Assert.Single(await CreateQuery(cache).GetAsync()));
        _repository.Verify(repository => repository.GetTopByPopularityAsync(10, CancellationToken.None), Times.Once);
        database.Verify(db => db.StringSetAsync(Key, It.IsAny<RedisValue>(), CacheTtl, false, When.Always, CommandFlags.None),
            Times.Once);
    }

    [Fact]
    public async Task GetAsync_RepositoryFailurePropagatesWithoutWritingCache()
    {
        var failure = new InvalidOperationException("Ошибка чтения PostgreSQL.");
        _cache.Setup(cache => cache.GetAsync<EventResponse[]>(Key, CancellationToken.None)).ReturnsAsync((EventResponse[]?)null);
        _repository.Setup(repository => repository.GetTopByPopularityAsync(10, CancellationToken.None)).ThrowsAsync(failure);

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => CreateQuery().GetAsync()));
        _cache.Verify(cache => cache.GetAsync<EventResponse[]>(Key, CancellationToken.None), Times.Once);
        _cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetAsync_CancelledCacheReadDoesNotQueryRepository()
    {
        using var request = new CancellationTokenSource();
        request.Cancel();
        var token = request.Token;
        _cache.Setup(cache => cache.GetAsync<EventResponse[]>(Key, token))
            .Returns(Task.FromCanceled<EventResponse[]?>(token));

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateQuery().GetAsync(token));
        Assert.Equal(token, failure.CancellationToken);
        _repository.VerifyNoOtherCalls();
    }

    [Fact]
    public void RedisOptions_DefaultTopTtlIsSixtySeconds() =>
        Assert.Equal(60, new RedisOptions().TopEventsTtlSeconds);

    private TopEventsQuery CreateQuery(ICacheService? cache = null) =>
        new(_repository.Object, cache ?? _cache.Object, new(CacheTtl));

    private static Event CreateEvent(string title, int seats) =>
        Event.Create(title, null, DateTime.UnixEpoch, DateTime.UnixEpoch.AddHours(1), seats);
}
