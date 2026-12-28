using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gander.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SeveralGitHubApps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GitHubAppId",
                table: "Installations",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // Until now there was at most one app, so everything belongs to it.
            migrationBuilder.Sql("UPDATE Installations SET GitHubAppId = (SELECT Id FROM GitHubApps LIMIT 1) WHERE EXISTS (SELECT 1 FROM GitHubApps);");
            migrationBuilder.Sql("UPDATE Repositories SET InstallationId = NULL WHERE NOT EXISTS (SELECT 1 FROM GitHubApps);");
            migrationBuilder.Sql("DELETE FROM Installations WHERE NOT EXISTS (SELECT 1 FROM GitHubApps);");

            migrationBuilder.CreateIndex(
                name: "IX_Installations_GitHubAppId",
                table: "Installations",
                column: "GitHubAppId");

            migrationBuilder.CreateIndex(
                name: "IX_GitHubApps_AppId",
                table: "GitHubApps",
                column: "AppId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Installations_GitHubApps_GitHubAppId",
                table: "Installations",
                column: "GitHubAppId",
                principalTable: "GitHubApps",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Installations_GitHubApps_GitHubAppId",
                table: "Installations");

            migrationBuilder.DropIndex(
                name: "IX_Installations_GitHubAppId",
                table: "Installations");

            migrationBuilder.DropIndex(
                name: "IX_GitHubApps_AppId",
                table: "GitHubApps");

            migrationBuilder.DropColumn(
                name: "GitHubAppId",
                table: "Installations");
        }
    }
}
