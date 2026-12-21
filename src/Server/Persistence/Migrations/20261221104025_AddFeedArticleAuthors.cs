using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RssToInstapaper.Server.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261221104025_AddFeedArticleAuthors : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Authors",
            table: "FeedArticles",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Authors",
            table: "FeedArticles");
    }
}
