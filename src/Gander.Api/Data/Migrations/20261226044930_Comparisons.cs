using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gander.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Comparisons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RequestedModel",
                table: "Reviews",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Variant",
                table: "Reviews",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Comparisons",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RepositoryId = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Comparisons", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Comparisons_Repositories_RepositoryId",
                        column: x => x.RepositoryId,
                        principalTable: "Repositories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Adding the foreign key separately makes EF rebuild the table outside a transaction, which an interrupted upgrade cannot recover from.
            migrationBuilder.Sql("""ALTER TABLE "Reviews" ADD "ComparisonId" INTEGER NULL CONSTRAINT "FK_Reviews_Comparisons_ComparisonId" REFERENCES "Comparisons" ("Id");""");

            migrationBuilder.CreateIndex(
                name: "IX_Reviews_ComparisonId",
                table: "Reviews",
                column: "ComparisonId");

            migrationBuilder.CreateIndex(
                name: "IX_Comparisons_RepositoryId",
                table: "Comparisons",
                column: "RepositoryId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Reviews_Comparisons_ComparisonId",
                table: "Reviews");

            migrationBuilder.DropTable(
                name: "Comparisons");

            migrationBuilder.DropIndex(
                name: "IX_Reviews_ComparisonId",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "ComparisonId",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "RequestedModel",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "Variant",
                table: "Reviews");
        }
    }
}
