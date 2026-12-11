using StackExchange.Redis;

namespace Practicum.Events.Infrastructure.Caching;

public sealed class RedisOptions
{
    public const string SectionName = "Redis";

    public string ConnectionString { get; set; } = "localhost:6379";
    public int EventTtlSeconds { get; set; } = 300;
    public int TopEventsTtlSeconds { get; set; } = 60;
    public int ConnectTimeout { get; set; } = 1000;
    public int AsyncTimeout { get; set; } = 500;
    public int SyncTimeout { get; set; } = 500;
    public bool AbortOnConnectFail { get; set; }
    public int ConnectRetry { get; set; } = 1;

    internal bool HasValidConnectionString()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
            return false;

        try
        {
            return ConfigurationOptions.Parse(ConnectionString).EndPoints.Count > 0;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    internal ConfigurationOptions CreateConnectionOptions()
    {
        var config = ConfigurationOptions.Parse(ConnectionString);
        config.ConnectTimeout = ConnectTimeout;
        config.AsyncTimeout = AsyncTimeout;
        config.SyncTimeout = SyncTimeout;
        config.AbortOnConnectFail = AbortOnConnectFail;
        config.ConnectRetry = ConnectRetry;
        config.BacklogPolicy = BacklogPolicy.FailFast;
        return config;
    }
}
