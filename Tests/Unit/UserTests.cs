using Practicum.Users.Domain.Exceptions;
using Practicum.Users.Domain.Models;

namespace Practicum.UnitTests;

public sealed class UserTests
{
    [Theory]
    [InlineData("", "hash", UserRole.User)]
    [InlineData("user", " ", UserRole.User)]
    [InlineData("user", "hash", (UserRole)999)]
    public void Create_RejectsInvalidCredentialsOrRole(string login, string hash, UserRole role) =>
        Assert.Throws<ValidationException>(() => User.Create(login, hash, role));

    [Fact]
    public void UpdatePasswordHash_RejectsBlankHashAndPreservesOldHash()
    {
        var user = User.Create("user", "original-hash");
        Assert.Throws<ValidationException>(() => user.UpdatePasswordHash(" "));
        Assert.Equal("original-hash", user.PasswordHash);
    }
}
