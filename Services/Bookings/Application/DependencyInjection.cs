using Practicum.Bookings.Application.Interfaces;
using Practicum.Bookings.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Practicum.Bookings.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<IBookingService, BookingService>();
        return services;
    }
}
