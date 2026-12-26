using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gander.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ThreadReplies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ReplyToComments",
                table: "Repositories",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "ThreadReplies",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    FindingId = table.Column<int>(type: "INTEGER", nullable: false),
                    GitHubCommentId = table.Column<long>(type: "INTEGER", nullable: false),
                    Done = table.Column<bool>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ThreadReplies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ThreadReplies_Findings_FindingId",
                        column: x => x.FindingId,
                        principalTable: "Findings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Findings_GitHubCommentId",
                table: "Findings",
                column: "GitHubCommentId");

            migrationBuilder.CreateIndex(
                name: "IX_ThreadReplies_FindingId",
                table: "ThreadReplies",
                column: "FindingId");

            migrationBuilder.CreateIndex(
                name: "IX_ThreadReplies_GitHubCommentId",
                table: "ThreadReplies",
                column: "GitHubCommentId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ThreadReplies");

            migrationBuilder.DropIndex(
                name: "IX_Findings_GitHubCommentId",
                table: "Findings");

            migrationBuilder.DropColumn(
                name: "ReplyToComments",
                table: "Repositories");
        }
    }
}
