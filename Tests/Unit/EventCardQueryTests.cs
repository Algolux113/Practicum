using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Practicum.Events.Application.Cache;
using Practicum.Events.Application.DTOs;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Application.Services;
using Practicum.Events.Domain.Exceptions;
using Practicum.Events.Domain.Models;
using Practicum.Events.Infrastructure.Caching;
using StackExchange.Redis;

namespace Practicum.UnitTests;

public sealed class EventCardQueryTests
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(173);
    private readonly Mock<IEventRepository> _repository = new(MockBehavior.Strict);
    private readonly Mock<ICacheService> _cache = new(MockBehavior.Strict);
    private readonly Event _event = Event.Create("Концерт", "Описание", DateTime.UnixEpoch,
        DateTime.UnixEpoch.AddHours(1), 50);

    private string Key => $"event:{_event.Id:D}";

    [Fact]
    public async Task GetAsync_CacheHitReturnsCardWithoutQueryingRepository()
    {
        var card = EventResponse.From(_event);
        _cache.Setup(cache => cache.GetAsync<EventResponse>(Key, CancellationToken.None)).ReturnsAsync(card);

        Assert.Same(card, await CreateQuery().GetAsync(_event.Id));
        _repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetAsync_CacheMissReadsRepositoryAndStoresMappedCardWithConfiguredTtl()
    {
        using var request = new CancellationTokenSource();
        var token = request.Token;
        Assert.True(_event.TryReserveSeats(3));
        var card = EventResponse.From(_event);
        _cache.Setup(cache => cache.GetAsync<EventResponse>(Key, token)).ReturnsAsync((EventResponse?)null);
        _repository.Setup(repository => repository.GetAsync(_event.Id, false, token)).ReturnsAsync(_event);
        _cache.Setup(cache => cache.SetAsync(Key, card, CacheTtl, token)).Returns(Task.CompletedTask);

        Assert.Equal(card, await CreateQuery().GetAsync(_event.Id, token));

        _cache.Verify(cache => cache.GetAsync<EventResponse>(Key, token), Times.Once);
        _repository.Verify(repository => repository.GetAsync(_event.Id, false, token), Times.Once);
        _cache.Verify(cache => cache.SetAsync(Key, card, CacheTtl, token), Times.Once);
    }

    [Fact]
    public async Task GetAsync_CardWithWrongIdIsCacheMiss()
    {
        var card = EventResponse.From(_event);
        _cache.Setup(cache => cache.GetAsync<EventResponse>(Key, CancellationToken.None))
            .ReturnsAsync(card with { Id = Guid.NewGuid() });
        _repository.Setup(repository => repository.GetAsync(_event.Id, false, CancellationToken.None)).ReturnsAsync(_event);
        _cache.Setup(cache => cache.SetAsync(Key, card, CacheTtl, CancellationToken.None)).Returns(Task.CompletedTask);

        Assert.Equal(card, await CreateQuery().GetAsync(_event.Id));
        _cache.Verify(cache => cache.SetAsync(Key, card, CacheTtl, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task GetAsync_MissingOrDeletedEventRetainsNotFoundAndDoesNotPopulateCache()
    {
        _cache.Setup(cache => cache.GetAsync<EventResponse>(Key, CancellationToken.None)).ReturnsAsync((EventResponse?)null);
        _repository.Setup(repository => repository.GetAsync(_event.Id, false, CancellationToken.None)).ReturnsAsync((Event?)null);

        var exception = await Assert.ThrowsAsync<NotFoundException>(() => CreateQuery().GetAsync(_event.Id));
        Assert.Equal(new NotFoundException("Event", _event.Id).Message, exception.Message);
        _cache.Verify(cache => cache.GetAsync<EventResponse>(Key, CancellationToken.None), Times.Once);
        _cache.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetAsync_RedisReadOrWriteFailureReturnsRepositoryCard(bool failRead)
    {
        var database = new Mock<IDatabase>(MockBehavior.Strict);
        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(multiplexer => multiplexer.GetDatabase(-1, null)).Returns(database.Object);
        var cache = new RedisCacheService(connection.Object, Options.Create(new RedisOptions()),
            NullLogger<RedisCacheService>.Instance);
        var unavailable = new RedisConnectionException(ConnectionFailureType.UnableToConnect, CommandFlags.None,
            "Redis недоступен.", null, default);
        var read = database.Setup(db => db.StringGetAsync(Key, CommandFlags.None));
        if (failRead)
            read.ThrowsAsync(unavailable);
        else
            read.ReturnsAsync(RedisValue.Null);
        database.Setup(db => db.StringSetAsync(Key, It.IsAny<RedisValue>(), CacheTtl, false, When.Always, CommandFlags.None))
            .ThrowsAsync(unavailable);
        _repository.Setup(repository => repository.GetAsync(_event.Id, false, CancellationToken.None)).ReturnsAsync(_event);

        Assert.Equal(EventResponse.From(_event), await CreateQuery(cache).GetAsync(_event.Id));

        _repository.Verify(repository => repository.GetAsync(_event.Id, false, CancellationToken.None), Times.Once);
        database.Verify(db => db.StringSetAsync(Key, It.IsAny<RedisValue>(), CacheTtl, false, When.Always, CommandFlags.None),
            Times.Once);
    }

    [Fact]
    public async Task GetAsync_RepositoryFailurePropagatesWithoutWritingCache()
    {
        var failure = new InvalidOperationException("Ошибка чтения PostgreSQL.");
        _cache.Setup(cache => cache.GetAsync<EventResponse>(Key, CancellationToken.None)).ReturnsAsync((EventResponse?)null);
        _repository.Setup(repository => repository.GetAsync(_event.Id, false, CancellationToken.None)).ThrowsAsync(failure);

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => CreateQuery().GetAsync(_event.Id)));
        _cache.Verify(cache => cache.GetAsync<EventResponse>(Key, CancellationToken.None), Times.Once);
        _cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetAsync_CancelledCacheReadDoesNotQueryRepository()
    {
        using var request = new CancellationTokenSource();
        request.Cancel();
        var token = request.Token;
        _cache.Setup(cache => cache.GetAsync<EventResponse>(Key, token))
            .Returns(Task.FromCanceled<EventResponse?>(token));

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateQuery().GetAsync(_event.Id, token));
        Assert.Equal(token, failure.CancellationToken);
        _repository.VerifyNoOtherCalls();
    }

    private EventCardQuery CreateQuery(ICacheService? cache = null) =>
        new(new EventService(_repository.Object, Mock.Of<IUnitOfWork>(), new(Mock.Of<ICacheService>())),
            cache ?? _cache.Object, new(CacheTtl));
}
