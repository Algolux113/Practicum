using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Practicum.Events.Application.Cache;
using Practicum.Events.Application.DTOs;
using Practicum.Events.Infrastructure;
using Practicum.Events.Infrastructure.Caching;
using StackExchange.Redis;

namespace Practicum.UnitTests;

public sealed class RedisCacheServiceTests
{
    private static readonly EventResponse Event = new(Guid.NewGuid(), "Концерт", null,
        DateTime.UnixEpoch, DateTime.UnixEpoch.AddHours(1), 100, 25);
    private static readonly string Key = CacheKeys.Event(Event.Id);
    private readonly Mock<IDatabase> _database = new(MockBehavior.Strict);

    [Fact]
    public async Task SetAndGet_RoundTripDtoWithTtl()
    {
        var ttl = TimeSpan.FromSeconds(300);
        RedisValue stored = RedisValue.Null;
        _database.Setup(database => database.StringSetAsync(Key, It.IsAny<RedisValue>(), ttl,
                false, When.Always, CommandFlags.None))
            .Callback<RedisKey, RedisValue, TimeSpan?, bool, When, CommandFlags>(
                (_, value, _, _, _, _) => stored = value)
            .ReturnsAsync(true);
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None)).ReturnsAsync(() => stored);
        var cache = CreateCache();

        await cache.SetAsync(Key, Event, ttl);

        using var document = JsonDocument.Parse((string)stored!);
        Assert.Equal(25, document.RootElement.GetProperty("availableSeats").GetInt32());
        Assert.Equal(Event, await cache.GetAsync<EventResponse>(Key));
    }

    [Fact]
    public async Task Get_MissingKeyReturnsNull()
    {
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None)).ReturnsAsync(RedisValue.Null);
        Assert.Null(await CreateCache().GetAsync<EventResponse>(Key));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{}")]
    [InlineData("[]")]
    public async Task Get_IncompatiblePayloadReturnsNull(string payload)
    {
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None)).ReturnsAsync((RedisValue)payload);
        Assert.Null(await CreateCache().GetAsync<EventResponse>(Key));
    }

    [Fact]
    public async Task Remove_DeletesRequestedKey()
    {
        _database.Setup(database => database.KeyDeleteAsync(Key, CommandFlags.None)).ReturnsAsync(true);
        await CreateCache().RemoveAsync(Key);
        _database.Verify(database => database.KeyDeleteAsync(Key, CommandFlags.None), Times.Once);
    }

    [Fact]
    public async Task ConnectionFailure_DegradesAllOperations()
    {
        var failure = new RedisConnectionException(ConnectionFailureType.UnableToConnect, CommandFlags.None,
            "Redis недоступен.", null, default);
        var ttl = TimeSpan.FromSeconds(1);
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None)).ThrowsAsync(failure);
        _database.Setup(database => database.StringSetAsync(Key, It.IsAny<RedisValue>(), ttl,
                false, When.Always, CommandFlags.None)).ThrowsAsync(failure);
        _database.Setup(database => database.KeyDeleteAsync(Key, CommandFlags.None)).ThrowsAsync(failure);
        var cache = CreateCache();

        Assert.Null(await cache.GetAsync<EventResponse>(Key));
        await cache.SetAsync(Key, Event, ttl);
        await cache.RemoveAsync(Key);
    }

    [Theory]
    [InlineData(RedisErrorKind.NoReplicas)]
    [InlineData(RedisErrorKind.ReadOnly)]
    [InlineData(RedisErrorKind.Loading)]
    [InlineData(RedisErrorKind.MasterDown)]
    [InlineData(RedisErrorKind.ClusterDown)]
    [InlineData(RedisErrorKind.TryAgain)]
    [InlineData(RedisErrorKind.OutOfMemory)]
    [InlineData(RedisErrorKind.Busy)]
    [InlineData(RedisErrorKind.Misconfigured)]
    public async Task TransientServerError_DegradesReadsAndWrites(RedisErrorKind kind)
    {
        var failure = new RedisServerException(kind, CommandFlags.None, "Сообщение сервера не определяет категорию.");
        var ttl = TimeSpan.FromSeconds(1);
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None)).ThrowsAsync(failure);
        _database.Setup(database => database.StringSetAsync(Key, It.IsAny<RedisValue>(), ttl,
            false, When.Always, CommandFlags.None)).ThrowsAsync(failure);
        _database.Setup(database => database.KeyDeleteAsync(Key, CommandFlags.None)).ThrowsAsync(failure);
        var cache = CreateCache();

        Assert.Null(await cache.GetAsync<EventResponse>(Key));
        await cache.SetAsync(Key, Event, ttl);
        await cache.RemoveAsync(Key);
    }

    [Theory]
    [InlineData(RedisErrorKind.NoAuth)]
    [InlineData(RedisErrorKind.WrongPass)]
    [InlineData(RedisErrorKind.NoPermission)]
    [InlineData(RedisErrorKind.UnknownCommand)]
    [InlineData(RedisErrorKind.WrongType)]
    [InlineData(RedisErrorKind.Unknown)]
    public async Task PermanentOrUnknownServerError_PropagatesOnWrite(RedisErrorKind kind)
    {
        var failure = new RedisServerException(kind, CommandFlags.None, "Ошибка Redis.");
        _database.Setup(database => database.KeyDeleteAsync(Key, CommandFlags.None)).ThrowsAsync(failure);

        Assert.Same(failure, await Assert.ThrowsAsync<RedisServerException>(() => CreateCache().RemoveAsync(Key)));
    }

    [Fact]
    public async Task WrongTypeOnRead_ReturnsCacheMiss()
    {
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None))
            .ThrowsAsync(new RedisServerException(RedisErrorKind.WrongType, CommandFlags.None, "Другой тип значения."));

        Assert.Null(await CreateCache().GetAsync<EventResponse>(Key));
    }

    [Fact]
    public async Task ConnectionAuthenticationFailure_Propagates()
    {
        var failure = new RedisConnectionException(ConnectionFailureType.AuthenticationFailure, CommandFlags.None,
            "Ошибка аутентификации.", null, default);
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None)).ThrowsAsync(failure);

        Assert.Same(failure, await Assert.ThrowsAsync<RedisConnectionException>(() => CreateCache().GetAsync<EventResponse>(Key)));
    }

    [Fact]
    public async Task Cancellation_PropagatesWhenWriteIsRejected()
    {
        using var request = new CancellationTokenSource();
        _database.Setup(database => database.KeyDeleteAsync(Key, CommandFlags.None)).Returns(() =>
        {
            request.Cancel();
            return Task.FromException<bool>(new RedisServerException(RedisErrorKind.NoReplicas, CommandFlags.None,
                "Недостаточно реплик."));
        });

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateCache().RemoveAsync(Key, request.Token));
        Assert.Equal(request.Token, failure.CancellationToken);
    }

    [Fact]
    public async Task Timeout_WithNoReplyReturnsCacheMiss()
    {
        var pending = new TaskCompletionSource<RedisValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None)).Returns(pending.Task);
        var read = CreateCache(asyncTimeout: 25).GetAsync<EventResponse>(Key);

        Assert.Null(await read.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(pending.Task.IsCompleted);
    }

    [Fact]
    public async Task Cancellation_AlreadyCancelledDoesNotIssueCommands()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var cache = CreateCache();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetAsync<EventResponse>(Key, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.SetAsync(Key, Event, TimeSpan.FromSeconds(1), source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.RemoveAsync(Key, source.Token));
        _database.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Cancellation_StopsWaitingWithoutCancellingRedisCommand()
    {
        var pending = new TaskCompletionSource<RedisValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None)).Returns(pending.Task);
        using var source = new CancellationTokenSource();
        var read = CreateCache(asyncTimeout: 5000).GetAsync<EventResponse>(Key, source.Token);

        source.Cancel();

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.Equal(source.Token, failure.CancellationToken);
        Assert.False(pending.Task.IsCompleted);
    }

    [Fact]
    public async Task UnexpectedException_Propagates()
    {
        _database.Setup(database => database.StringGetAsync(Key, CommandFlags.None))
            .ThrowsAsync(new InvalidOperationException("Ошибка приложения."));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateCache().GetAsync<EventResponse>(Key));
    }

    [Theory]
    [InlineData("ConnectionString", "")]
    [InlineData("EventTtlSeconds", "0")]
    [InlineData("TopEventsTtlSeconds", "-1")]
    [InlineData("ConnectTimeout", "0")]
    [InlineData("AsyncTimeout", "0")]
    [InlineData("SyncTimeout", "0")]
    [InlineData("ConnectRetry", "-1")]
    [InlineData("AbortOnConnectFail", "true")]
    public void InvalidConfiguration_ThrowsValidationError(string setting, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { [$"Redis:{setting}"] = value }).Build();
        using var provider = new ServiceCollection()
            .AddRedisCache()
            .Configure<RedisOptions>(configuration.GetSection(RedisOptions.SectionName))
            .BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<RedisOptions>>().Value);
    }

    private RedisCacheService CreateCache(int asyncTimeout = 500)
    {
        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(multiplexer => multiplexer.GetDatabase(-1, null)).Returns(_database.Object);
        return new RedisCacheService(connection.Object, Options.Create(new RedisOptions { AsyncTimeout = asyncTimeout }),
            NullLogger<RedisCacheService>.Instance);
    }
}
