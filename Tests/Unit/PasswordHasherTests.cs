using System.Security.Cryptography;
using System.Text;
using Practicum.Users.Infrastructure.Security;

namespace Practicum.UnitTests;

public sealed class PasswordHasherTests
{
    private readonly Pbkdf2PasswordHasher _hasher = new();

    [Fact]
    public void Hash_UsesDifferentSaltsAndVerifiesPassword()
    {
        const string password = "пароль-test";
        var first = _hasher.Hash(password);
        var second = _hasher.Hash(password);

        Assert.NotEqual(first, second);
        Assert.True(_hasher.Verify(password, first));
        Assert.True(_hasher.Verify(password, second));
        Assert.False(_hasher.Verify("неверный", first));
        Assert.False(_hasher.NeedsRehash(first));
    }

    [Fact]
    public void LegacyHash_VerifiesAsCandidateForUpgrade()
    {
        const string password = "legacy-test";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));

        Assert.True(_hasher.Verify(password, hash));
        Assert.True(_hasher.NeedsRehash(hash));
        Assert.False(_hasher.Verify("wrong", hash));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("pbkdf2-sha256-v1:invalid")]
    public void Verify_RejectsInvalidStoredHash(string hash) =>
        Assert.False(_hasher.Verify("test", hash));
}
