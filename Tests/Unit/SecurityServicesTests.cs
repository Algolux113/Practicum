using System.IdentityModel.Tokens.Jwt;
using System.Text;
using Practicum.Users.Application.Interfaces;
using Practicum.Users.Domain.Models;
using Practicum.Users.Infrastructure;
using Practicum.Users.Infrastructure.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Practicum.UnitTests;

public class SecurityServicesTests
{
    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    public async Task JwtConfiguration_ShouldValidateAtHostStartup(string environment, bool starts)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration
            .SetBasePath(Path.GetFullPath("../../../../../Services/Users/Presentation", AppContext.BaseDirectory))
            .AddJsonFile("appsettings.json")
            .AddJsonFile($"appsettings.{environment}.json", optional: true);
        builder.Services.AddInfrastructure(builder.Configuration.GetConnectionString("DefaultConnection"));
        builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
        // Проверяем запуск хоста и JWT независимо от PostgreSQL и фоновой обработки.
        builder.Services.RemoveAll<IHostedService>();
        using var host = builder.Build();

        if (!starts)
        {
            var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
            Assert.Contains("Секрет JWT должен содержать не менее 32 байт", error.Message);
            return;
        }

        await host.StartAsync();
        var user = User.Create("test-user", "test-hash");
        var token = host.Services.GetRequiredService<IJwtTokenService>().GenerateToken(user);
        Assert.Equal(user.Id.ToString(), new JwtSecurityTokenHandler().ReadJwtToken(token).Subject);
        await host.StopAsync();
    }

    [Fact]
    public void JwtTokenService_ShouldSignUserClaimsWithConfiguredSettings()
    {
        const string secret = "test-signing-key-with-at-least-32-bytes";
        var services = new ServiceCollection();
        services.AddInfrastructure("Host=localhost;Database=practicum");
        services.Configure<JwtOptions>(options =>
        {
            options.Secret = secret;
            options.Issuer = "test-issuer";
            options.Audience = "test-audience";
            options.LifetimeMinutes = 15;
        });
        using var provider = services.BuildServiceProvider();
        var hasher = provider.GetRequiredService<IPasswordHasher>();
        var user = User.Create("admin", hasher.Hash("password"), UserRole.Admin);

        var token = provider.GetRequiredService<IJwtTokenService>().GenerateToken(user);
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var principal = handler.ValidateToken(token, new TokenValidationParameters
        {
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)),
            ValidateIssuerSigningKey = true,
            ValidIssuer = "test-issuer",
            ValidAudience = "test-audience",
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.Zero
        }, out var validatedToken);

        Assert.Equal(user.Id.ToString(), principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value);
        Assert.Equal(user.Login, principal.FindFirst(JwtRegisteredClaimNames.UniqueName)?.Value);
        Assert.Equal("Admin", principal.FindFirst("role")?.Value);
        Assert.Equal(TimeSpan.FromMinutes(15), validatedToken.ValidTo - validatedToken.ValidFrom);
    }
}
