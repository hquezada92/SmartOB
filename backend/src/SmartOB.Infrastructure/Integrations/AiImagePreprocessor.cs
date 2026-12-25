using SkiaSharp;

namespace SmartOB.Infrastructure.Integrations;

/// <summary>
/// Downscales and compresses large mobile camera images before sending them to multimodal AI APIs,
/// cutting payload upload and vision tokenization latency while preserving printed label/SKU readability.
/// </summary>
public static class AiImagePreprocessor
{
    public static (byte[] Bytes, string ContentType) PrepareForAi(
        byte[]? rawBytes,
        string? contentType,
        int maxDimensionPx = 1024,
        int jpegQuality = 80)
    {
        if (rawBytes is null || rawBytes.Length == 0)
        {
            return (Array.Empty<byte>(), contentType ?? "image/jpeg");
        }

        var effectiveContentType = string.IsNullOrWhiteSpace(contentType) ? "image/jpeg" : contentType;
        if (maxDimensionPx <= 0 || rawBytes.Length < 40_000)
        {
            return (rawBytes, effectiveContentType);
        }

        try
        {
            using var original = SKBitmap.Decode(rawBytes);
            if (original is null || original.Width <= 0 || original.Height <= 0)
            {
                return (rawBytes, effectiveContentType);
            }

            var longestEdge = Math.Max(original.Width, original.Height);
            var quality = Math.Clamp(jpegQuality, 50, 95);

            SKBitmap target = original;
            var resized = false;
            if (longestEdge > maxDimensionPx)
            {
                var scale = (double)maxDimensionPx / longestEdge;
                var newWidth = Math.Max(1, (int)Math.Round(original.Width * scale));
                var newHeight = Math.Max(1, (int)Math.Round(original.Height * scale));
                var info = new SKImageInfo(newWidth, newHeight, original.ColorType, original.AlphaType);
                var scaled = original.Resize(info, SKSamplingOptions.Default);
                if (scaled is not null)
                {
                    target = scaled;
                    resized = true;
                }
            }

            try
            {
                using var image = SKImage.FromBitmap(target);
                using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality);
                if (encoded is null)
                {
                    return (rawBytes, effectiveContentType);
                }

                var resultBytes = encoded.ToArray();
                // Keep compressed output only if it actually shrank the payload or resized dimensions
                if (resized || resultBytes.Length < rawBytes.Length)
                {
                    return (resultBytes, "image/jpeg");
                }

                return (rawBytes, effectiveContentType);
            }
            finally
            {
                if (resized && !ReferenceEquals(target, original))
                {
                    target.Dispose();
                }
            }
        }
        catch
        {
            // Never fail a lookup due to image decode/resize issues; fall back to original bytes.
            return (rawBytes, effectiveContentType);
        }
    }
}
