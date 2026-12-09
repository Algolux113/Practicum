using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Moq;
using Practicum.Users.Application.Interfaces;
using Practicum.Users.Domain.Exceptions;
using Practicum.Users.Domain.Models;
using Practicum.Users.Presentation.Controllers;

namespace Practicum.UnitTests;

public sealed class AdminRegistrationTests
{
    [Theory]
    [InlineData("Development", null, false)]
    [InlineData("Development", "false", false)]
    [InlineData("Development", "incorrect", false)]
    [InlineData("Development", "true", true)]
    [InlineData("Production", "true", false)]
    [InlineData("Staging", "true", false)]
    public async Task AdminRegistration_RequiresDevelopmentAndExplicitOptIn(
        string name, string? flag, bool allowed)
    {
        var users = new Mock<IUserService>();
        var controller = CreateController(name, flag, users);
        var request = new AuthController.RegistrationRequest("test-user", "test-password", UserRole.Admin);

        if (!allowed)
        {
            await Assert.ThrowsAsync<ForbiddenOperationException>(() => controller.Register(request, default));
            users.VerifyNoOtherCalls();
            return;
        }

        Assert.IsType<NoContentResult>(await controller.Register(request, default));
        users.Verify(service => service.RegisterAsync(request.Login, request.Password, UserRole.Admin, default), Times.Once);
    }

    [Fact]
    public async Task StandardRegistration_RemainsAvailableWithAdminOptInDisabled()
    {
        var users = new Mock<IUserService>();
        var controller = CreateController("Production", null, users);
        var request = new AuthController.RegistrationRequest("test-user", "test-password");

        Assert.IsType<NoContentResult>(await controller.Register(request, default));
        users.Verify(service => service.RegisterAsync(request.Login, request.Password, UserRole.User, default), Times.Once);
    }

    private static AuthController CreateController(string name, string? flag, Mock<IUserService> users)
    {
        var environment = new Mock<IWebHostEnvironment>();
        environment.SetupGet(host => host.EnvironmentName).Returns(name);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Users:AllowAdminRegistration"] = flag }).Build();
        return new AuthController(users.Object, environment.Object, configuration);
    }
}
