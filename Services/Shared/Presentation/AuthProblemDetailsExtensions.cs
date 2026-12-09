using Microsoft.AspNetCore.Mvc;

namespace Practicum.Shared.Presentation;

internal static class AuthProblemDetailsExtensions
{
    internal static IApplicationBuilder UseAuthProblemDetails(this IApplicationBuilder app)
    {
        // JWT формирует стандартный WWW-Authenticate до заполнения пустого ответа.
        return app.UseStatusCodePages(context =>
        {
            var http = context.HttpContext;
            var problem = http.Response.StatusCode switch
            {
                StatusCodes.Status401Unauthorized => new ProblemDetails
                {
                    Title = "Требуется аутентификация",
                    Type = "https://www.rfc-editor.org/rfc/rfc9110#section-15.5.2",
                    Detail = "Для запроса требуется действительный токен доступа."
                },
                StatusCodes.Status403Forbidden => new ProblemDetails
                {
                    Title = "Доступ запрещён",
                    Type = "https://www.rfc-editor.org/rfc/rfc9110#section-15.5.4",
                    Detail = "Недостаточно прав для выполнения запроса."
                },
                _ => null
            };

            if (problem is null || HttpMethods.IsHead(http.Request.Method))
            {
                return Task.CompletedTask;
            }

            problem.Status = http.Response.StatusCode;
            problem.Instance = http.Request.Path;
            return http.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json");
        });
    }
}
