using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Practicum.Events.Application.Interfaces;
using StackExchange.Redis;

namespace Practicum.Events.Infrastructure.Caching;

public sealed class RedisCacheService(
    IConnectionMultiplexer connection,
    IOptions<RedisOptions> options,
    ILogger<RedisCacheService> logger) : ICacheService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true
    };
    private readonly IDatabase _database = connection.GetDatabase();
    private readonly TimeSpan _commandTimeout = TimeSpan.FromMilliseconds(options.Value.AsyncTimeout);

    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var value = await _database.StringGetAsync(key).WaitAsync(_commandTimeout, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return value.IsNull ? null : JsonSerializer.Deserialize<T>((string)value!, JsonOptions);
        }
        catch (RedisServerException exception) when (exception.Message.StartsWith("WRONGTYPE ", StringComparison.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning("Значение в Redis имеет неподдерживаемый тип.");
            return null;
        }
        catch (JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning("Значение в Redis не удалось прочитать как {CacheValueType}.", typeof(T).Name);
            return null;
        }
        catch (Exception exception) when (IsCacheUnavailable(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            LogFailure("чтение", exception);
            return null;
        }
    }

    public Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(value);
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
        var json = JsonSerializer.Serialize(value, JsonOptions);

        return ExecuteAsync("запись", () => _database.StringSetAsync(key, json, ttl, keepTtl: false, When.Always, CommandFlags.None), cancellationToken);
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default) =>
        ExecuteAsync("удаление", () => _database.KeyDeleteAsync(key), cancellationToken);

    private async Task ExecuteAsync(string operation, Func<Task<bool>> command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await command().WaitAsync(_commandTimeout, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception exception) when (IsCacheUnavailable(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            LogFailure(operation, exception);
        }
    }

    private static bool IsCacheUnavailable(Exception exception)
    {
        if (exception is RedisConnectionException or RedisTimeoutException or TimeoutException)
            return true;

        if (exception is not RedisServerException serverError)
            return false;

        var code = serverError.Message.Split(' ', 2)[0];
        return code is "LOADING" or "READONLY" or "TRYAGAIN" or "CLUSTERDOWN"
            or "MASTERDOWN" or "BUSY" or "OOM" or "MISCONF";
    }

    private void LogFailure(string operation, Exception exception) =>
        logger.LogWarning("Операция Redis «{CacheOperation}» не выполнена: {FailureType}.",
            operation, exception.GetType().Name);
}
