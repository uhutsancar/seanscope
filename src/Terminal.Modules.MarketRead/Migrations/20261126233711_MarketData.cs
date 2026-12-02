using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Terminal.Modules.MarketRead.Migrations
{
    /// <inheritdoc />
    public partial class MarketData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "reference_price",
                schema: "market",
                table: "instruments",
                type: "numeric(28,8)",
                precision: 28,
                scale: 8,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "bars",
                schema: "market",
                columns: table => new
                {
                    instrument_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feed = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    interval = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    bucket_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    open = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false),
                    high = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false),
                    low = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false),
                    close = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false),
                    volume = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false),
                    trade_count = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    session_date = table.Column<DateOnly>(type: "date", nullable: false),
                    is_final = table.Column<bool>(type: "boolean", nullable: false),
                    seq = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bars", x => new { x.instrument_id, x.feed, x.interval, x.bucket_start });
                    table.ForeignKey(
                        name: "fk_bars_instruments_instrument_id",
                        column: x => x.instrument_id,
                        principalSchema: "market",
                        principalTable: "instruments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tick_size_rules",
                schema: "market",
                columns: table => new
                {
                    market = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    price_from = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false),
                    price_to = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: true),
                    tick = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tick_size_rules", x => new { x.market, x.price_from });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bars",
                schema: "market");

            migrationBuilder.DropTable(
                name: "tick_size_rules",
                schema: "market");

            migrationBuilder.DropColumn(
                name: "reference_price",
                schema: "market",
                table: "instruments");
        }
    }
}
