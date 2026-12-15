using Practicum.Events.Application.Cache;
using Practicum.Events.Application.Interfaces;
using Practicum.Events.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Practicum.Events.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<IEventService, EventService>();
        services.AddSingleton<EventCardCacheInvalidator>();
        services.AddScoped<EventCardQuery>();
        services.AddScoped<TopEventsQuery>();
        services.AddScoped<BookingConfirmationHandler>();
        services.AddScoped<BookingSeatHandler>();
        return services;
    }
}
