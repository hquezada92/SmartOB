using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartOB.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddRowLevelSecurity : Migration
{
    private static readonly string[] TenantTables =
    [
        "ai_provider_configs",
        "store_configs",
        "orders",
        "order_items",
        "product_matches",
        "audit_logs",
        "outbox_messages",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var table in TenantTables)
        {
            migrationBuilder.Sql($"""
                ALTER TABLE "{table}" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "{table}" FORCE ROW LEVEL SECURITY;

                CREATE POLICY tenant_isolation ON "{table}"
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid
                    );
                """);
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in TenantTables)
        {
            migrationBuilder.Sql($"""
                DROP POLICY IF EXISTS tenant_isolation ON "{table}";
                ALTER TABLE "{table}" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE "{table}" DISABLE ROW LEVEL SECURITY;
                """);
        }
    }
}
