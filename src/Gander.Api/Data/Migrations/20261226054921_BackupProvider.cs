using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gander.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BackupProvider : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FallbackReason",
                table: "Reviews",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FallbackProviderId",
                table: "Providers",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FallbackReason",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "FallbackProviderId",
                table: "Providers");
        }
    }
}
