using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ParkingGent.Api.Data.Migrations;

// Handmatig geschreven, zoals AddEventTags. Vereist Postgres met de pgvector-extensie
// (image pgvector/pgvector:pg16). Bestaande evenementen krijgen hun vector van de achtergrondtaak.
[DbContext(typeof(AppDbContext))]
[Migration("20261229120000_AddVectorSearch")]
public partial class AddVectorSearch : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS vector;");

        migrationBuilder.Sql("""
            ALTER TABLE "Events" ADD COLUMN IF NOT EXISTS "Embedding" vector(1024) NULL;
            ALTER TABLE "Events" ADD COLUMN IF NOT EXISTS "EmbeddedHash" character varying(64) NULL;
            CREATE INDEX IF NOT EXISTS "IX_Events_Embedding" ON "Events" USING hnsw ("Embedding" vector_cosine_ops);

            CREATE TABLE IF NOT EXISTS "Locations" (
                "Id" uuid NOT NULL PRIMARY KEY,
                "Name" character varying(300) NOT NULL,
                "Kind" character varying(20) NOT NULL,
                "Aliases" character varying(1000) NULL,
                "SearchKey" character varying(1400) NOT NULL,
                "Latitude" double precision NOT NULL,
                "Longitude" double precision NOT NULL,
                "Source" character varying(20) NOT NULL,
                "SourceId" character varying(60) NOT NULL,
                "Embedding" vector(1024) NULL,
                "UpdatedAtUtc" timestamp with time zone NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Locations_Source_SourceId" ON "Locations" ("Source", "SourceId");
            CREATE INDEX IF NOT EXISTS "IX_Locations_Embedding" ON "Locations" USING hnsw ("Embedding" vector_cosine_ops);

            CREATE TABLE IF NOT EXISTS "EventTagDefinitions" (
                "Tag" character varying(60) NOT NULL PRIMARY KEY,
                "Group" character varying(20) NOT NULL,
                "Description" character varying(500) NOT NULL,
                "IsProposed" boolean NOT NULL,
                "UseCount" integer NOT NULL,
                "Embedding" vector(1024) NULL,
                "CreatedAtUtc" timestamp with time zone NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_EventTagDefinitions_Embedding" ON "EventTagDefinitions" USING hnsw ("Embedding" vector_cosine_ops);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "EventTagDefinitions";
            DROP TABLE IF EXISTS "Locations";
            DROP INDEX IF EXISTS "IX_Events_Embedding";
            ALTER TABLE "Events" DROP COLUMN IF EXISTS "EmbeddedHash";
            ALTER TABLE "Events" DROP COLUMN IF EXISTS "Embedding";
            """);
    }
}
