using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StreamPlatformBackend.Migrations
{
    /// <inheritdoc />
    public partial class ReportStreamLinkAndTitleSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ComplaintOffsetSeconds",
                table: "PlatformReports",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StreamTitleAtReport",
                table: "PlatformReports",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE "PlatformReports" AS r
                SET "StreamId" = NULL
                WHERE r."StreamId" IS NOT NULL
                  AND NOT EXISTS (
                    SELECT 1 FROM "Streams" AS s WHERE s."Id" = r."StreamId"
                  );
                """);

            migrationBuilder.CreateIndex(
                name: "IX_PlatformReports_StreamId",
                table: "PlatformReports",
                column: "StreamId");

            migrationBuilder.AddForeignKey(
                name: "FK_PlatformReports_Streams_StreamId",
                table: "PlatformReports",
                column: "StreamId",
                principalTable: "Streams",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PlatformReports_Streams_StreamId",
                table: "PlatformReports");

            migrationBuilder.DropIndex(
                name: "IX_PlatformReports_StreamId",
                table: "PlatformReports");

            migrationBuilder.DropColumn(
                name: "ComplaintOffsetSeconds",
                table: "PlatformReports");

            migrationBuilder.DropColumn(
                name: "StreamTitleAtReport",
                table: "PlatformReports");
        }
    }
}
