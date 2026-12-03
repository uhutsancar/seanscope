using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Terminal.Modules.PaperTrading.Migrations
{
    /// <inheritdoc />
    public partial class ReconciliationWatermark : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "job_watermarks",
                schema: "paper",
                columns: table => new
                {
                    name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    checked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_watermarks", x => x.name);
                });

            migrationBuilder.CreateIndex(
                name: "ix_orders_updated_at",
                schema: "paper",
                table: "orders",
                column: "updated_at");

            migrationBuilder.CreateIndex(
                name: "ix_ledger_entries_created_at",
                schema: "paper",
                table: "ledger_entries",
                column: "created_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "job_watermarks",
                schema: "paper");

            migrationBuilder.DropIndex(
                name: "ix_orders_updated_at",
                schema: "paper",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "ix_ledger_entries_created_at",
                schema: "paper",
                table: "ledger_entries");
        }
    }
}
