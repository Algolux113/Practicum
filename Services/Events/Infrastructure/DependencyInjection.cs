using System.Text;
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

    public static void ApplyInfrastructureMigrations(this IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
        if (context.Database.IsRelational())
            context.Database.Migrate();
    }
}
