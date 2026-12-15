using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
using Practicum.Events.Infrastructure.DataAccess;
using Practicum.Events.Infrastructure.DataAccess.Repositories;
using StackExchange.Redis;
using System.Transactions;

namespace Practicum.UnitTests;

public sealed class EventCardInvalidationTests
{
    private readonly EventDTO _update = new()
    {
        Title = "Новое название",
        StartAt = DateTime.UtcNow.AddDays(1),
        EndAt = DateTime.UtcNow.AddDays(2),
        TotalSeats = 12
    };

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("delete")]
    public async Task Crud_InvalidatesOnlyAfterSaving(string operation)
    {
        var cache = new Mock<ICacheService>(MockBehavior.Strict);
        var save = new ObservedSave();
        var options = CreateOptions(save);
        var existingId = operation == "create" ? Guid.Empty : await SeedAsync(options);
        await using var context = new EventsDbContext(options);
        var service = CreateService(context, cache.Object);
        save.BeforeSave = _ =>
        {
            cache.VerifyNoOtherCalls();
            if (operation == "create")
                existingId = context.Events.Local.Single().Id;
        };
        cache.Setup(item => item.RemoveAsync(It.IsAny<string>(), CancellationToken.None)).Returns(
            async (string key, CancellationToken _) =>
            {
                Assert.Equal(CacheKeys.Event(existingId), key);
                await using var reader = new EventsDbContext(options);
                var persisted = await reader.Events.SingleAsync(item => item.Id == existingId);
                if (operation == "delete")
                    Assert.True(persisted.IsDeleted);
                else
                    Assert.Equal(_update.Title, persisted.Title);
            });

        if (operation == "create")
            Assert.Equal((await service.CreateAsync(_update)).Id, existingId);
        else if (operation == "update")
            await service.UpdateAsync(existingId, _update);
        else
            await service.DeleteAsync(existingId);

        cache.Verify(item => item.RemoveAsync(CacheKeys.Event(existingId), CancellationToken.None), Times.Once);
        cache.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Update_WhenSaveFailsOrIsCancelled_KeepsCacheAndDatabase(bool cancel)
    {
        var cache = new Mock<ICacheService>(MockBehavior.Strict);
        var save = new ObservedSave();
        var options = CreateOptions(save);
        var id = await SeedAsync(options);
        using var request = new CancellationTokenSource();
        save.BeforeSave = token =>
        {
            if (cancel)
            {
                request.Cancel();
                token.ThrowIfCancellationRequested();
            }
            throw new DbUpdateException("Запись откатилась.");
        };
        await using var context = new EventsDbContext(options);
        var service = CreateService(context, cache.Object);

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.UpdateAsync(id, _update, request.Token));
        else
            await Assert.ThrowsAsync<DbUpdateException>(() => service.UpdateAsync(id, _update, request.Token));

        await using var reader = new EventsDbContext(options);
        Assert.Equal("Исходное название", (await reader.Events.SingleAsync()).Title);
        cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Delete_WithActiveReservation_KeepsCache()
    {
        var cache = new Mock<ICacheService>(MockBehavior.Strict);
        var options = CreateOptions(new ObservedSave());
        var id = await SeedAsync(options, reserve: true);
        await using var context = new EventsDbContext(options);

        await Assert.ThrowsAsync<EventHasReservationsException>(() => CreateService(context, cache.Object).DeleteAsync(id));

        cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Update_WhenRequestIsCancelledAfterSave_StillInvalidates()
    {
        var cache = new Mock<ICacheService>(MockBehavior.Strict);
        var save = new ObservedSave();
        var options = CreateOptions(save);
        var id = await SeedAsync(options);
        using var request = new CancellationTokenSource();
        save.AfterSave = request.Cancel;
        cache.Setup(item => item.RemoveAsync(CacheKeys.Event(id), CancellationToken.None))
            .Callback(() => Assert.True(request.IsCancellationRequested))
            .Returns(Task.CompletedTask);
        await using var context = new EventsDbContext(options);

        await CreateService(context, cache.Object).UpdateAsync(id, _update, request.Token);

        cache.Verify(item => item.RemoveAsync(CacheKeys.Event(id), CancellationToken.None), Times.Once);
        cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Update_WhenRedisIsUnavailable_PreservesCommittedUpdate()
    {
        var options = CreateOptions(new ObservedSave());
        var id = await SeedAsync(options);
        var database = new Mock<IDatabase>(MockBehavior.Strict);
        database.Setup(item => item.KeyDeleteAsync(CacheKeys.Event(id), CommandFlags.None))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, CommandFlags.None,
                "Redis недоступен.", null, default));
        var connection = new Mock<IConnectionMultiplexer>();
        connection.Setup(item => item.GetDatabase(-1, null)).Returns(database.Object);
        var cache = new RedisCacheService(connection.Object, Options.Create(new RedisOptions()),
            NullLogger<RedisCacheService>.Instance);
        await using var context = new EventsDbContext(options);

        await CreateService(context, cache).UpdateAsync(id, _update);

        await using var reader = new EventsDbContext(options);
        Assert.Equal(_update.Title, (await reader.Events.SingleAsync()).Title);
        database.Verify(item => item.KeyDeleteAsync(CacheKeys.Event(id), CommandFlags.None), Times.Once);
    }

    [Fact]
    public async Task UnitOfWork_RejectsExternalTransactionBeforeInvokingOperation()
    {
        var options = new DbContextOptionsBuilder<EventsDbContext>()
            .UseNpgsql("Host=localhost;Database=events").Options;
        await using var context = new EventsDbContext(options);
        using var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
        var invoked = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => new UnitOfWork(context).ExecuteAsync(() =>
        {
            invoked = true;
            return Task.FromResult(true);
        }));

        Assert.False(invoked);
    }

    private static EventService CreateService(EventsDbContext context, ICacheService cache) =>
        new(new EventRepository(context), new UnitOfWork(context), new EventCardCacheInvalidator(cache));

    private static DbContextOptions<EventsDbContext> CreateOptions(ObservedSave save) =>
        new DbContextOptionsBuilder<EventsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(save).Options;

    private static async Task<Guid> SeedAsync(DbContextOptions<EventsDbContext> options, bool reserve = false)
    {
        await using var context = new EventsDbContext(options);
        var item = Event.Create("Исходное название", null, DateTime.UtcNow.AddDays(1), DateTime.UtcNow.AddDays(2), 5);
        if (reserve)
            Assert.True(item.TryReserveSeats());
        await context.Events.AddAsync(item);
        await context.SaveChangesAsync();
        return item.Id;
    }

    private sealed class ObservedSave : SaveChangesInterceptor
    {
        public Action<CancellationToken>? BeforeSave { get; set; }
        public Action? AfterSave { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            BeforeSave?.Invoke(cancellationToken);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            AfterSave?.Invoke();
            return ValueTask.FromResult(result);
        }
    }
}
