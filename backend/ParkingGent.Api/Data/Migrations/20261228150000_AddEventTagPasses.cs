using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ParkingGent.Api.Data.Migrations;

// Handmatig geschreven, zoals AddEventTags. Bestaande evenementen beginnen op 0 rondes en worden dus
// opnieuw drie keer getagd.
[DbContext(typeof(AppDbContext))]
[Migration("20261228150000_AddEventTagPasses")]
public partial class AddEventTagPasses : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "TagPasses", table: "Events", type: "integer", nullable: false, defaultValue: 0);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "TagPasses", table: "Events");
    }
}
