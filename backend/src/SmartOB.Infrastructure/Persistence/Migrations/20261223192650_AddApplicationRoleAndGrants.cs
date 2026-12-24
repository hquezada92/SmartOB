using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartOB.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddApplicationRoleAndGrants : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
              IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'smartob_app') THEN
                CREATE ROLE smartob_app LOGIN PASSWORD 'smartob_app_dev_pwd'
                  NOSUPERUSER NOCREATEDB NOCREATEROLE;
              END IF;
            END $$;

            GRANT USAGE ON SCHEMA public TO smartob_app;
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO smartob_app;
            GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO smartob_app;

            ALTER DEFAULT PRIVILEGES FOR ROLE smartob IN SCHEMA public
              GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO smartob_app;
            ALTER DEFAULT PRIVILEGES FOR ROLE smartob IN SCHEMA public
              GRANT USAGE, SELECT ON SEQUENCES TO smartob_app;

            REVOKE UPDATE ON audit_logs FROM smartob_app;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
              IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'smartob_app') THEN
                REVOKE ALL PRIVILEGES ON ALL TABLES IN SCHEMA public FROM smartob_app;
                REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM smartob_app;
                REVOKE USAGE ON SCHEMA public FROM smartob_app;
              END IF;
            END $$;
            """);
    }
}
