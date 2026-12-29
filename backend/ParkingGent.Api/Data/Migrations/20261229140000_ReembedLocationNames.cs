using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ParkingGent.Api.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261229140000_ReembedLocationNames")]
public partial class ReembedLocationNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""UPDATE "Locations" SET "Embedding" = NULL WHERE "Embedding" IS NOT NULL;""");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""UPDATE "Locations" SET "Embedding" = NULL WHERE "Embedding" IS NOT NULL;""");
    }
}
