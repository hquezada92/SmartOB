using Shouldly;
using SmartOB.Api.Diagnostics;
using SmartOB.Infrastructure.Audit;
using SmartOB.Infrastructure.Identity;
using SmartOB.Infrastructure.Outbox;
using SmartOB.Modules.Orders.Domain;
using Xunit;

namespace SmartOB.UnitTests;

public sealed class CorrelationIdAndAuditTests
{
    [Theory]
    [InlineData("req-123_abc.456", "req-123_abc.456")]
    [InlineData("  trace.id-99  ", "trace.id-99")]
    [InlineData("bad\r\nheader: injected", null)]
    [InlineData("has space", null)]
    [InlineData("quote\"attempt", null)]
    [InlineData("", null)]
    public void Sanitize_enforces_strict_correlation_id_characters(string input, string? expected)
    {
        CorrelationIdMiddleware.Sanitize(input).ShouldBe(expected);
    }

    [Fact]
    public void Sanitize_rejects_overlong_correlation_id()
    {
        var overlong = new string('a', 65);
        CorrelationIdMiddleware.Sanitize(overlong).ShouldBeNull();
    }

    [Fact]
    public void AuditEntryFactory_filters_boilerplate_and_internal_tables()
    {
        AuditEntryFactory.ShouldAudit(typeof(Order)).ShouldBeTrue();
        AuditEntryFactory.ShouldAudit(typeof(AuditLog)).ShouldBeFalse();
        AuditEntryFactory.ShouldAudit(typeof(RefreshToken)).ShouldBeFalse();
        AuditEntryFactory.ShouldAudit(typeof(OutboxMessage)).ShouldBeFalse();

        var formatted = AuditEntryFactory.FormatChangedFields(["Title", "CreatedAt", "Status", "Title", "UpdatedBy", "TotalAmount"]);
        formatted.ShouldBe("Status, Title, TotalAmount");
    }
}
