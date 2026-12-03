using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Terminal.Modules.MarketRead.Migrations
{
    /// <inheritdoc />
    public partial class UserBackfillRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "user_backfill_requests",
                schema: "market",
                columns: table => new
                {
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reserved_requests = table.Column<int>(type: "integer", nullable: false),
                    used_requests = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_backfill_requests", x => x.command_id);
                    table.CheckConstraint("ck_user_backfill_requests_reserved", "reserved_requests > 0");
                    table.CheckConstraint("ck_user_backfill_requests_used", "used_requests IS NULL OR used_requests >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_user_backfill_requests_requested_at",
                schema: "market",
                table: "user_backfill_requests",
                column: "requested_at");

            migrationBuilder.CreateIndex(
                name: "ix_user_backfill_requests_user_id_requested_at",
                schema: "market",
                table: "user_backfill_requests",
                columns: new[] { "user_id", "requested_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "user_backfill_requests",
                schema: "market");
        }
    }
}
