using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gander.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SpendLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "MonthlyBudgetUsd",
                table: "Settings",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SinceSha",
                table: "Reviews",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MonthlyBudgetUsd",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "SinceSha",
                table: "Reviews");
        }
    }
}
