using Microsoft.Extensions.Configuration;
using Shouldly;
using SmartOB.Api.Security;
using Xunit;

namespace SmartOB.UnitTests;

public sealed class StartupSecurityValidatorTests
{
    private static IConfiguration BuildConfig(string? jwtKey, string? fieldKey) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = jwtKey,
                ["Security:FieldEncryptionKey"] = fieldKey,
            })
            .Build();

    [Fact]
    public void Production_rejects_dev_placeholder_keys()
    {
        var devJwt = "DEV-ONLY-smartob-jwt-signing-key-replace-in-prod-0123456789";
        var devField = StartupSecurityValidator.KnownDevFieldEncryptionKey;

        Should.Throw<InvalidOperationException>(() =>
            StartupSecurityValidator.Validate(BuildConfig(devJwt, Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray())), isDevelopment: false));

        Should.Throw<InvalidOperationException>(() =>
            StartupSecurityValidator.Validate(BuildConfig("prod-super-strong-signing-key-0123456789-abcdef", devField), isDevelopment: false));
    }

    [Fact]
    public void Rejects_short_jwt_or_invalid_base64_field_key_in_all_environments()
    {
        var validField = Convert.ToBase64String(Enumerable.Range(10, 32).Select(i => (byte)i).ToArray());

        Should.Throw<InvalidOperationException>(() =>
            StartupSecurityValidator.Validate(BuildConfig("too-short", validField), isDevelopment: true));

        Should.Throw<InvalidOperationException>(() =>
            StartupSecurityValidator.Validate(BuildConfig("prod-super-strong-signing-key-0123456789-abcdef", "not-base64!!!"), isDevelopment: true));
    }

    [Fact]
    public void Production_accepts_strong_non_placeholder_keys()
    {
        var strongJwt = "prod-random-jwt-signing-key-9f8e7d6c5b4a3210-extra";
        var strongField = Convert.ToBase64String(Enumerable.Range(42, 32).Select(i => (byte)i).ToArray());

        Should.NotThrow(() => StartupSecurityValidator.Validate(BuildConfig(strongJwt, strongField), isDevelopment: false));
    }
}
