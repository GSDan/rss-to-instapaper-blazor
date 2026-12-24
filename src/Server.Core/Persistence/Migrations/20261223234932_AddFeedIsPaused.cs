using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RssToInstapaper.Server.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261223234932_AddFeedIsPaused : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsPaused",
            table: "FeedSubscriptions",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsPaused",
            table: "FeedSubscriptions");
    }
}
