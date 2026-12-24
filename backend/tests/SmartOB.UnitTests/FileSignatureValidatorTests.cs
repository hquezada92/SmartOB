using Shouldly;
using SmartOB.Modules.Orders.Application;
using SmartOB.SharedKernel.Security;
using Xunit;

namespace SmartOB.UnitTests;

public sealed class FileSignatureValidatorTests
{
    [Fact]
    public void Matches_accepts_valid_png_jpeg_and_webp_signatures()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
        byte[] webp = [(byte)'R', (byte)'I', (byte)'F', (byte)'F', 0x24, 0x00, 0x00, 0x00, (byte)'W', (byte)'E', (byte)'B', (byte)'P'];

        FileSignatureValidator.Matches("image/png", png).ShouldBeTrue();
        FileSignatureValidator.Matches("image/jpeg", jpeg).ShouldBeTrue();
        FileSignatureValidator.Matches("image/webp", webp).ShouldBeTrue();
    }

    [Fact]
    public void Matches_rejects_spoofed_html_or_mismatched_content_types()
    {
        var html = "<html><script>alert(1)</script></html>"u8.ToArray();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

        FileSignatureValidator.Matches("image/png", html).ShouldBeFalse();
        FileSignatureValidator.Matches("image/jpeg", png).ShouldBeFalse();
        FileSignatureValidator.Matches("image/svg+xml", "<svg></svg>"u8).ShouldBeFalse();
        FileSignatureValidator.Matches("image/webp", [0x52, 0x49, 0x46]).ShouldBeFalse();
    }

    [Fact]
    public void BuildStorageKey_neutralizes_path_traversal_and_scopes_to_tenant()
    {
        var tenantId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        var key = UploadItemPhotoHandler.BuildStorageKey(tenantId, orderId, itemId, "../../etc/passwd;rm -rf.png");

        key.ShouldStartWith($"tenants/{tenantId}/orders/{orderId}/items/{itemId}/");
        key.ShouldNotContain("..");
        key.ShouldNotContain(";");
        key.ShouldNotContain(" ");
    }
}
