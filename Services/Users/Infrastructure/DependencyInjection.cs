using System.Text;
using Practicum.Users.Application.Interfaces;
using Practicum.Users.Infrastructure.DataAccess;
using Practicum.Users.Infrastructure.DataAccess.Repositories;
using Practicum.Users.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Practicum.Users.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string? connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<UsersDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddOptions<JwtOptions>()
            .Validate(options => !string.IsNullOrWhiteSpace(options.Secret) &&
                                 Encoding.UTF8.GetByteCount(options.Secret) >= 32,
                "Секрет JWT должен содержать не менее 32 байт в UTF-8.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Issuer) &&
                                 !string.IsNullOrWhiteSpace(options.Audience),
                "Издатель и аудитория JWT обязательны.")
            .Validate(options => options.LifetimeMinutes > 0,
                "Время жизни JWT должно быть положительным.")
            .ValidateOnStart();

        return services;
    }

    public static void ApplyInfrastructureMigrations(this IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<UsersDbContext>();
        if (context.Database.IsRelational())
            context.Database.Migrate();
    }
}
