using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ParkingGent.Api.Data.Migrations;

// Handmatig geschreven, zoals EventPlaceCoordinates.
[DbContext(typeof(AppDbContext))]
[Migration("20261202130000_AddLinkups")]
public partial class AddLinkups : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Linkups",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                PlaceName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Latitude = table.Column<double>(type: "double precision", nullable: false),
                Longitude = table.Column<double>(type: "double precision", nullable: false),
                EventId = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                ScheduledAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                IsNow = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Linkups", x => x.Id);
                table.ForeignKey(
                    name: "FK_Linkups_ChatConversations_ConversationId",
                    column: x => x.ConversationId,
                    principalTable: "ChatConversations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "LinkupParticipants",
            columns: table => new
            {
                LinkupId = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                EtaAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                EtaComputedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ArrivedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LinkupParticipants", x => new { x.LinkupId, x.UserId });
                table.ForeignKey(
                    name: "FK_LinkupParticipants_Linkups_LinkupId",
                    column: x => x.LinkupId,
                    principalTable: "Linkups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Linkups_ConversationId_ScheduledAtUtc",
            table: "Linkups",
            columns: new[] { "ConversationId", "ScheduledAtUtc" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "LinkupParticipants");
        migrationBuilder.DropTable(name: "Linkups");
    }
}
