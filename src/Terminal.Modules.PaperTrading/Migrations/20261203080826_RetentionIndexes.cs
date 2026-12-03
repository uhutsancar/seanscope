using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Terminal.Modules.PaperTrading.Migrations
{
    /// <inheritdoc />
    public partial class RetentionIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_outbox_published_at",
                schema: "paper",
                table: "outbox",
                column: "published_at",
                filter: "published_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_inbox_processed_at",
                schema: "paper",
                table: "inbox",
                column: "processed_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_published_at",
                schema: "paper",
                table: "outbox");

            migrationBuilder.DropIndex(
                name: "ix_inbox_processed_at",
                schema: "paper",
                table: "inbox");
        }
    }
}
