using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ParkingGent.Api.Data.Migrations;

// Handmatig geschreven, zoals AddLinkups.
[DbContext(typeof(AppDbContext))]
[Migration("20261203090000_AddLinkupRoutes")]
public partial class AddLinkupRoutes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(name: "DepartAtUtc", table: "LinkupParticipants", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<double>(name: "StartLat", table: "LinkupParticipants", type: "double precision", nullable: true);
        migrationBuilder.AddColumn<double>(name: "StartLon", table: "LinkupParticipants", type: "double precision", nullable: true);
        migrationBuilder.AddColumn<bool>(name: "AvoidLez", table: "LinkupParticipants", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<string>(name: "ParkingName", table: "LinkupParticipants", type: "character varying(200)", maxLength: 200, nullable: true);
        migrationBuilder.AddColumn<string>(name: "RouteJson", table: "LinkupParticipants", type: "text", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var column in new[] { "DepartAtUtc", "StartLat", "StartLon", "AvoidLez", "ParkingName", "RouteJson" })
            migrationBuilder.DropColumn(name: column, table: "LinkupParticipants");
    }
}
