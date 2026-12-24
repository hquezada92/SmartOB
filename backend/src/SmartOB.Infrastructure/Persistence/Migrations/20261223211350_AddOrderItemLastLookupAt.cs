using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartOB.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderItemLastLookupAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastLookupAt",
                table: "order_items",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastLookupAt",
                table: "order_items");
        }
    }
}
