using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gander.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MemberAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AllRepositories",
                table: "Users",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "CanReview",
                table: "Users",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "UserRepositories",
                columns: table => new
                {
                    RepositoriesId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserRepositories", x => new { x.RepositoriesId, x.UserId });
                    table.ForeignKey(
                        name: "FK_UserRepositories_Repositories_RepositoriesId",
                        column: x => x.RepositoriesId,
                        principalTable: "Repositories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UserRepositories_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserRepositories_UserId",
                table: "UserRepositories",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserRepositories");

            migrationBuilder.DropColumn(
                name: "AllRepositories",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "CanReview",
                table: "Users");
        }
    }
}
