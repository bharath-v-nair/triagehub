using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Paper.Internal.Migrations
{
    /// <summary>A first entry that began with the photo reader keeps its AI call (ADR 0051), so mistakes of both ways can be compared.</summary>
    [DbContext(typeof(PaperDbContext))]
    [Migration("20261225180000_PaperPhotoMark")]
    internal sealed class PaperPhotoMark : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table paper.entry add column photo_call_id uuid constraint ck_entry_photo check (photo_call_id is null or kind = 'first');
            create unique index ux_entry_photo on paper.entry (photo_call_id) where photo_call_id is not null;
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("alter table paper.entry drop column photo_call_id;");
    }
}
