namespace SmartOB.SharedKernel.Security;

public static class FileSignatureValidator
{
    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegMagic = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] RiffMagic = "RIFF"u8.ToArray();
    private static readonly byte[] WebpMagic = "WEBP"u8.ToArray();
    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();

    public static readonly IReadOnlySet<string> AllowedImageContentTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/png",
        "image/webp",
    };

    public static bool Matches(string contentType, ReadOnlySpan<byte> content) =>
        contentType.ToLowerInvariant() switch
        {
            "image/png" => content.StartsWith(PngMagic),
            "image/jpeg" => content.StartsWith(JpegMagic),
            "image/webp" => content.Length >= 12 && content[..4].SequenceEqual(RiffMagic) && content[8..12].SequenceEqual(WebpMagic),
            "application/pdf" => content.StartsWith(PdfMagic),
            _ => false,
        };
}
