using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheSqlODataMcp.Persistence.CatalogStore.Migrations
{
    /// <inheritdoc />
    public partial class AddOverlaySources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OverlaySources",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UploadedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    MarkdownText = table.Column<string>(type: "TEXT", nullable: false),
                    YamlText = table.Column<string>(type: "TEXT", nullable: true),
                    RevisionId = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OverlaySources", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OverlaySources");
        }
    }
}
