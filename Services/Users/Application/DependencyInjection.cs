using Practicum.Users.Application.Interfaces;
using Practicum.Users.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Practicum.Users.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<IUserService, UserService>();
        return services;
    }
}
