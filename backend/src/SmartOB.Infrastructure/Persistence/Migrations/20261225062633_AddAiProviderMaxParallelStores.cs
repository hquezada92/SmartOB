using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartOB.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiProviderMaxParallelStores : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxParallelStores",
                table: "ai_provider_configs",
                type: "integer",
                nullable: false,
                defaultValue: 2);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MaxParallelStores",
                table: "ai_provider_configs");
        }
    }
}
