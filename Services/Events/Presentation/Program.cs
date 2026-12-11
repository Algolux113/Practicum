using Microsoft.Extensions.Options;
using Practicum.Events.Application;
using Practicum.Events.Application.Cache;
using Practicum.Events.Infrastructure;
using Practicum.Events.Infrastructure.Caching;
using Practicum.Events.Infrastructure.Messaging;
using Practicum.Events.Infrastructure.Security;
using Practicum.Events.Presentation.Middlewares;
using Practicum.Shared.Presentation;

namespace Practicum.Events.Presentation;

public partial class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddApplication();
        builder.Services.AddRedisCache();
        builder.Services.Configure<RedisOptions>(builder.Configuration.GetSection(RedisOptions.SectionName));
        builder.Services.AddSingleton(provider => new EventCardCacheOptions(TimeSpan.FromSeconds(
            provider.GetRequiredService<IOptions<RedisOptions>>().Value.EventTtlSeconds)));
        builder.Services.AddSingleton(provider => new TopEventsCacheOptions(TimeSpan.FromSeconds(
            provider.GetRequiredService<IOptions<RedisOptions>>().Value.TopEventsTtlSeconds)));
        builder.Services.AddInfrastructure(builder.Configuration.GetConnectionString("DefaultConnection"));
        builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
        builder.Services.Configure<KafkaOptions>(builder.Configuration.GetSection(KafkaOptions.SectionName));
        builder.Services.AddPresentation();
        builder.Services.AddJwtAuthentication();
        builder.Services.AddAuthorization();

        var app = builder.Build();

        app.UseMiddleware<GlobalExceptionHandlingMiddleware>();
        app.Services.ApplyInfrastructureMigrations();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwaggerUi(options =>
            {
                options.SwaggerRoutes.Add(new NSwag.AspNetCore.SwaggerUiRoute("Practicum Events", "/openapi/v1.json"));
                options.DocExpansion = "list";
                options.DefaultModelsExpandDepth = -1;
            });
        }

        app.UseHttpsRedirection();
        app.UseAuthProblemDetails();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.Run();
    }
}
