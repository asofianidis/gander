using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gander.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Alerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AlertError",
                table: "Settings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AlertOnBudget",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "AlertOnCritical",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "AlertOnFailure",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "AlertService",
                table: "Settings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EncryptedAlertUrl",
                table: "Settings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastBudgetAlert",
                table: "Settings",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AlertError",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "AlertOnBudget",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "AlertOnCritical",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "AlertOnFailure",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "AlertService",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "EncryptedAlertUrl",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "LastBudgetAlert",
                table: "Settings");
        }
    }
}
