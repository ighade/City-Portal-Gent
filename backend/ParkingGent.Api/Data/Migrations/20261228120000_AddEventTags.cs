using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ParkingGent.Api.Data.Migrations;

// Handmatig geschreven, zoals EventDescription. De standaardwaarde blijft staan: scripts/import-events.sh
// voegt rijen toe zonder Tags.
[DbContext(typeof(AppDbContext))]
[Migration("20261228120000_AddEventTags")]
public partial class AddEventTags : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string[]>(name: "Tags", table: "Events", type: "text[]", nullable: false, defaultValueSql: "'{}'");
        migrationBuilder.AddColumn<DateTime>(name: "TagsGeneratedAtUtc", table: "Events", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<bool>(name: "TagsUsedDescription", table: "Events", type: "boolean", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Tags", table: "Events");
        migrationBuilder.DropColumn(name: "TagsGeneratedAtUtc", table: "Events");
        migrationBuilder.DropColumn(name: "TagsUsedDescription", table: "Events");
    }
}
