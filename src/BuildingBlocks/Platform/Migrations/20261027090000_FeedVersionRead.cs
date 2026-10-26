using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static TriageHub.BuildingBlocks.Persistence.SiteIsolationMigrations;

#nullable disable

namespace TriageHub.BuildingBlocks.Platform.Migrations
{
    /// <summary>
    /// Catch-up reads (<c>GET /changes</c>, <c>GET /display/changes</c>, step 1.6b) report the site's current feed version,
    /// so the app role reads its own site's <c>feed_version</c> row (the table already has forced site isolation).
    /// </summary>
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261027090000_FeedVersionRead")]
    internal sealed class FeedVersionRead : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql($"grant select on platform.feed_version to {AppRole};");

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql($"revoke select on platform.feed_version from {AppRole};");
    }
}
