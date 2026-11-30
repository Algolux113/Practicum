using System.Text.Json;
using Practicum.Users.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using UserMiddleware = Practicum.Users.Presentation.Middlewares.GlobalExceptionHandlingMiddleware;
using EventMiddleware = Practicum.Events.Presentation.Middlewares.GlobalExceptionHandlingMiddleware;
using BookingMiddleware = Practicum.Bookings.Presentation.Middlewares.GlobalExceptionHandlingMiddleware;

namespace Practicum.UnitTests;

public class ProblemDetailsTests
{
    [Theory]
    [InlineData("Users")]
    [InlineData("Events")]
    [InlineData("Bookings")]
    public async Task UnexpectedError_IsHiddenFromHttpResponse(string service)
    {
        const string internalMessage = "Внутренняя диагностическая информация";
        RequestDelegate next = _ => throw new InvalidOperationException(internalMessage);
        RequestDelegate invoke = service switch
        {
            "Users" => new UserMiddleware(next, NullLogger<UserMiddleware>.Instance).InvokeAsync,
            "Events" => new EventMiddleware(next, NullLogger<EventMiddleware>.Instance).InvokeAsync,
            "Bookings" => new BookingMiddleware(next, NullLogger<BookingMiddleware>.Instance).InvokeAsync,
            _ => throw new ArgumentOutOfRangeException(nameof(service))
        };
        using var provider = new ServiceCollection().AddOptions().BuildServiceProvider();
        await using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = provider };
        context.Response.Body = body;

        await invoke(context);

        body.Position = 0;
        using var json = await JsonDocument.ParseAsync(body);
        Assert.Equal(500, context.Response.StatusCode);
        Assert.Equal("Внутренняя ошибка сервера.", json.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task InvalidCredentials_ShouldReturn400ProblemDetails()
    {
        using var provider = new ServiceCollection().AddOptions().BuildServiceProvider();
        await using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = provider };
        context.Response.Body = body;
        var middleware = new UserMiddleware(_ => throw new InvalidCredentialsException(),
            NullLogger<UserMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        body.Position = 0;
        using var json = await JsonDocument.ParseAsync(body);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Неверный логин или пароль.", json.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task ConcurrencyConflict_ShouldReturn409ProblemDetails()
    {
        using var provider = new ServiceCollection().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = provider };
        await using var body = new MemoryStream();
        context.Response.Body = body;
        var middleware = new EventMiddleware(_ => throw new Practicum.Events.Domain.Exceptions.ConcurrencyConflictException(),
            NullLogger<EventMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        body.Position = 0;
        using var json = await JsonDocument.ParseAsync(body);
        Assert.Equal(409, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        Assert.Equal(409, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Concurrency conflict", json.RootElement.GetProperty("title").GetString());
    }
}
