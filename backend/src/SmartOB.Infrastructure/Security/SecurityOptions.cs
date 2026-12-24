namespace SmartOB.Infrastructure.Security;

public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    public string FieldEncryptionKey { get; set; } = string.Empty;
}
