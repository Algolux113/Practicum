using Practicum.Bookings.Application;
using Practicum.Bookings.Infrastructure;
using Practicum.Bookings.Infrastructure.Messaging;
using Practicum.Bookings.Infrastructure.Security;
using Practicum.Bookings.Presentation.Middlewares;

namespace Practicum.Bookings.Presentation;

public partial class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddApplication();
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
            app.UseSwaggerUi(options => options.DocumentPath = "/openapi/v1.json");
        }

        app.UseHttpsRedirection();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.Run();
    }
}
