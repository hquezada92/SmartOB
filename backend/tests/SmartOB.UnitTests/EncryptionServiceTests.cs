using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Shouldly;
using SmartOB.Api.Security;
using SmartOB.Infrastructure.Security;
using Xunit;

namespace SmartOB.UnitTests;

public sealed class EncryptionServiceTests
{
    private static EncryptionService CreateService(string? key = null) =>
        new(Options.Create(new SecurityOptions
        {
            FieldEncryptionKey = key ?? StartupSecurityValidator.KnownDevFieldEncryptionKey,
        }));

    [Fact]
    public void Encrypt_and_decrypt_string_round_trips_and_uses_unique_nonces()
    {
        var sut = CreateService();
        const string secret = "sk-live-secret-api-key-987654321";

        var c1 = sut.Encrypt(secret);
        var c2 = sut.Encrypt(secret);

        c1.ShouldNotBe(secret);
        c1.ShouldNotBe(c2);
        sut.Decrypt(c1).ShouldBe(secret);
        sut.Decrypt(c2).ShouldBe(secret);
    }

    [Fact]
    public void DecryptBytes_throws_when_ciphertext_is_tampered()
    {
        var sut = CreateService();
        var original = "sensitive-photo-bytes"u8.ToArray();
        var encrypted = sut.EncryptBytes(original);

        encrypted[^1] ^= 0xFF;

        Should.Throw<CryptographicException>(() => sut.DecryptBytes(encrypted));
    }

    [Fact]
    public void Constructor_rejects_non_32_byte_key()
    {
        var shortKey = Convert.ToBase64String(new byte[16]);
        Should.Throw<InvalidOperationException>(() => CreateService(shortKey));
    }
}
