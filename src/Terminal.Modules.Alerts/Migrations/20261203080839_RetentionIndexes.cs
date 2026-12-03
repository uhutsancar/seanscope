using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Terminal.Modules.Alerts.Migrations
{
    /// <inheritdoc />
    public partial class RetentionIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_outbox_published_at",
                schema: "alerts",
                table: "outbox",
                column: "published_at",
                filter: "published_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_inbox_processed_at",
                schema: "alerts",
                table: "inbox",
                column: "processed_at");

            migrationBuilder.CreateIndex(
                name: "ix_alert_events_triggered_at",
                schema: "alerts",
                table: "alert_events",
                column: "triggered_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_published_at",
                schema: "alerts",
                table: "outbox");

            migrationBuilder.DropIndex(
                name: "ix_inbox_processed_at",
                schema: "alerts",
                table: "inbox");

            migrationBuilder.DropIndex(
                name: "ix_alert_events_triggered_at",
                schema: "alerts",
                table: "alert_events");
        }
    }
}
