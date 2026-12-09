using Practicum.Users.Application;
using Practicum.Users.Infrastructure;
using Practicum.Users.Infrastructure.Security;
using Practicum.Users.Presentation.Middlewares;
using Practicum.Shared.Presentation;

namespace Practicum.Users.Presentation;

public partial class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(builder.Configuration.GetConnectionString("DefaultConnection"));
        builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
        builder.Services.AddPresentation();
        builder.Services.AddJwtAuthentication(builder.Configuration.GetSection(JwtOptions.SectionName));
        builder.Services.AddAuthorization();

        var app = builder.Build();

        app.UseMiddleware<GlobalExceptionHandlingMiddleware>();
        app.Services.ApplyInfrastructureMigrations();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwaggerUi(options =>
            {
                options.SwaggerRoutes.Add(new NSwag.AspNetCore.SwaggerUiRoute("Practicum Users", "/openapi/v1.json"));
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
