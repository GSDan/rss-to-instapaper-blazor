using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RssToInstapaper.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFeedBackfillCutoff : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "BackfillCutoffUtc",
                table: "FeedSubscriptions",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BackfillCutoffUtc",
                table: "FeedSubscriptions");
        }
    }
}
