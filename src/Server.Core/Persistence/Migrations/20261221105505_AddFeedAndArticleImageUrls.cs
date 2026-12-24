using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RssToInstapaper.Server.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261221105505_AddFeedAndArticleImageUrls : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ImageUrl",
            table: "FeedSubscriptions",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ImageUrl",
            table: "FeedArticles",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ImageUrl",
            table: "FeedSubscriptions");

        migrationBuilder.DropColumn(
            name: "ImageUrl",
            table: "FeedArticles");
    }
}
