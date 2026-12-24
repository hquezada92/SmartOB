using System.Text;
using SmartOB.Infrastructure.Identity;
using SmartOB.Infrastructure.Security;

namespace SmartOB.Api.Security;

public static class StartupSecurityValidator
{
    public const string KnownDevFieldEncryptionKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
    private const int MinJwtKeyBytes = 32;

    public static void Validate(IConfiguration configuration, bool isDevelopment)
    {
        var jwt = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
        if (Encoding.UTF8.GetByteCount(jwt.Key ?? string.Empty) < MinJwtKeyBytes)
        {
            throw new InvalidOperationException($"Jwt:Key must be at least {MinJwtKeyBytes} bytes.");
        }

        if (!isDevelopment && IsDevPlaceholderKey(jwt.Key!))
        {
            throw new InvalidOperationException("Jwt:Key must not use a dev/test placeholder outside Development.");
        }

        var security = configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>() ?? new SecurityOptions();
        byte[] keyBytes;
        try
        {
            keyBytes = Convert.FromBase64String(security.FieldEncryptionKey ?? string.Empty);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("Security:FieldEncryptionKey must be valid base64.", ex);
        }

        if (keyBytes.Length != 32)
        {
            throw new InvalidOperationException("Security:FieldEncryptionKey must decode to exactly 32 bytes (AES-256).");
        }

        if (!isDevelopment && string.Equals(security.FieldEncryptionKey, KnownDevFieldEncryptionKey, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Security:FieldEncryptionKey must not use the dev placeholder outside Development.");
        }
    }

    private static bool IsDevPlaceholderKey(string key) =>
        key.Contains("DEV-ONLY", StringComparison.OrdinalIgnoreCase)
        || key.Contains("integration-test", StringComparison.OrdinalIgnoreCase);
}
