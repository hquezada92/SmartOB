using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartOB.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCatalogMatchCacheAndTtl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CatalogCacheTtlHours",
                table: "ai_provider_configs",
                type: "integer",
                nullable: false,
                defaultValue: 48);

            migrationBuilder.CreateTable(
                name: "catalog_match_cache",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    CacheKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    CountryCode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    NormalizedItemText = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    SecondaryStrategy = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    MatchesJson = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastHitAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    HitCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_match_cache", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_catalog_match_cache_TenantId_CacheKey",
                table: "catalog_match_cache",
                columns: new[] { "TenantId", "CacheKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_catalog_match_cache_TenantId_ExpiresAt",
                table: "catalog_match_cache",
                columns: new[] { "TenantId", "ExpiresAt" });

            migrationBuilder.Sql("""
                ALTER TABLE "catalog_match_cache" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "catalog_match_cache" FORCE ROW LEVEL SECURITY;

                CREATE POLICY tenant_isolation ON "catalog_match_cache"
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid
                    );

                DO $$
                BEGIN
                  IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'smartob_app') THEN
                    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE "catalog_match_cache" TO smartob_app;
                  END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS tenant_isolation ON "catalog_match_cache";
                ALTER TABLE "catalog_match_cache" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE "catalog_match_cache" DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropTable(
                name: "catalog_match_cache");

            migrationBuilder.DropColumn(
                name: "CatalogCacheTtlHours",
                table: "ai_provider_configs");
        }
    }
}
