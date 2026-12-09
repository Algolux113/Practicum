using System.Text;
using Practicum.Bookings.Application.Interfaces;
using Practicum.Bookings.Infrastructure.DataAccess;
using Practicum.Bookings.Infrastructure.DataAccess.Repositories;
using Practicum.Bookings.Infrastructure.Hosting;
using Practicum.Bookings.Infrastructure.Messaging;
using Practicum.Bookings.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Practicum.Bookings.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string? connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<BookingsDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<IBookingRepository, BookingRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IBookingOutbox, BookingOutbox>();
        services.AddSingleton<IBookingMessagePublisher, KafkaBookingMessagePublisher>();
        services.AddHostedService<BookingOutboxPublisher>();
        services.AddHostedService<BookingReconciliationWorker>();
        services.AddHostedService<BookingSeatResultSubscriber>();
        services.AddOptions<KafkaOptions>()
            .Validate(options => !string.IsNullOrWhiteSpace(options.BootstrapServers),
                "Адрес брокера Kafka обязателен.")
            .ValidateOnStart();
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
        var context = scope.ServiceProvider.GetRequiredService<BookingsDbContext>();
        if (context.Database.IsRelational())
            context.Database.Migrate();
    }
}
