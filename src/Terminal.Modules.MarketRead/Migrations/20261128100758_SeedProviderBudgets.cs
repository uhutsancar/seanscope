using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Terminal.Modules.MarketRead.Migrations
{
    /// <summary>
    /// plan-05 §1: adds the live budget rows only where they are missing. Running it again (or after a row is
    /// deleted from the history table) never touches an existing counter, so no deploy can reset the 500 total.
    /// </summary>
    public partial class SeedProviderBudgets : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO market.provider_budgets (provider, scope, request_limit, used_requests, updated_at)
                VALUES ('alpaca', 'live', 500, 0, now()), ('apinoktam', 'live', 500, 0, now())
                ON CONFLICT (provider, scope) DO NOTHING;
                """);
        }

        // Deleting the rows would reset the counters; rolling back leaves them in place on purpose.
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
