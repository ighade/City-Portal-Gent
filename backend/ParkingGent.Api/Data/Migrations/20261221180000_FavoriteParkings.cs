using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ParkingGent.Api.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261221180000_FavoriteParkings")]
public partial class FavoriteParkings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FavoriteParkings",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                ParkingId = table.Column<int>(type: "integer", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FavoriteParkings", x => new { x.UserId, x.ParkingId });
                table.ForeignKey("FK_FavoriteParkings_FriendUsers_UserId", x => x.UserId, "FriendUsers", "Id", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_FavoriteParkings_Parkings_ParkingId", x => x.ParkingId, "Parkings", "Id", onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex("IX_FavoriteParkings_ParkingId", "FavoriteParkings", "ParkingId");
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("FavoriteParkings");
}
