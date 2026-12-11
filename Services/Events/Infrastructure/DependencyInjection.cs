using System.Text;
using Practicum.Events.Infrastructure.Caching;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Infrastructure.DataAccess;
using Practicum.Events.Infrastructure.DataAccess.Repositories;
using Practicum.Events.Infrastructure.Security;
using Practicum.Events.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Practicum.Events.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string? connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<EventsDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<IEventRepository, EventRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IBookingConfirmationInbox, BookingConfirmationInbox>();
        services.AddScoped<IBookingSeatStore, BookingSeatStore>();
        services.AddOptions<KafkaOptions>()
            .Validate(options => !string.IsNullOrWhiteSpace(options.BootstrapServers) &&
                                 !string.IsNullOrWhiteSpace(options.ConsumerGroup),
                "Адрес брокера и группа потребителей Kafka обязательны.")
            .ValidateOnStart();
        services.AddSingleton<KafkaTopicInitializer>();
        services.AddHostedService(provider => provider.GetRequiredService<KafkaTopicInitializer>());
        services.AddHostedService<BookingMessageSubscriber>();
        services.AddHostedService<BookingSeatResultPublisher>();
        services.AddOptions<JwtOptions>()
            .Validate(options => !string.IsNullOrWhiteSpace(options.Secret) &&
                                 Encoding.UTF8.GetByteCount(options.Secret) >= 32,
                "Секрет JWT должен содержать не менее 32 байт в UTF-8.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Issuer) &&
                                 !string.IsNullOrWhiteSpace(options.Audience),
                "Издатель и аудитория JWT обязательны.")
            .ValidateOnStart();

        return services;
    }

    public static IServiceCollection AddRedisCache(this IServiceCollection services)
    {
        services.AddOptions<RedisOptions>()
            .Validate(options => options.HasValidConnectionString(), "Строка подключения Redis некорректна.")
            .Validate(options => options.EventTtlSeconds > 0 && options.TopEventsTtlSeconds > 0,
                "TTL для карточки события и топа должны быть положительными.")
            .Validate(options => options.ConnectTimeout > 0 && options.AsyncTimeout > 0 && options.SyncTimeout > 0,
                "Тайм-ауты Redis должны быть положительными.")
            .Validate(options => options.ConnectRetry >= 0 && !options.AbortOnConnectFail,
                "Число повторов Redis должно быть неотрицательным, а AbortOnConnectFail должен быть false.")
            .ValidateOnStart();

        // Контейнер создаёт подключение при первом обращении к кэшу и освобождает его при остановке.
        services.AddSingleton<IConnectionMultiplexer>(provider =>
            ConnectionMultiplexer.Connect(provider.GetRequiredService<IOptions<RedisOptions>>().Value.CreateConnectionOptions()));
        services.AddSingleton<ICacheService, RedisCacheService>();
        return services;
    }

    public static void ApplyInfrastructureMigrations(this IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
        if (context.Database.IsRelational())
            context.Database.Migrate();
    }
}
