using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RssToInstapaper.Server.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261221114013_AddFeedArticleCategories : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Categories",
            table: "FeedArticles",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Categories",
            table: "FeedArticles");
    }
}
