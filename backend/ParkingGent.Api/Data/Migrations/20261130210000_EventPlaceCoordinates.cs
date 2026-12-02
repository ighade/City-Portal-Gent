using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ParkingGent.Api.Data.Migrations;

// Handmatig geschreven, zoals EventDescription.
[DbContext(typeof(AppDbContext))]
[Migration("20261130210000_EventPlaceCoordinates")]
public partial class EventPlaceCoordinates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(name: "Latitude", table: "EventPlaces", type: "double precision", nullable: true);
        migrationBuilder.AddColumn<double>(name: "Longitude", table: "EventPlaces", type: "double precision", nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "GeocodedAtUtc", table: "EventPlaces", type: "timestamp with time zone", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Latitude", table: "EventPlaces");
        migrationBuilder.DropColumn(name: "Longitude", table: "EventPlaces");
        migrationBuilder.DropColumn(name: "GeocodedAtUtc", table: "EventPlaces");
    }
}
