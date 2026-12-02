using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Terminal.Hosting;

namespace Terminal.Modules.MarketRead.Providers;

public sealed record BudgetChange(string Provider, string Scope, int OldLimit, int NewLimit, int Used);

/// <summary>
/// Operator-only changes, reachable from the admin command line and never from HTTP (plan-05 §1): raising a budget
/// limit and clearing a provider state that blocks refreshes (an invalid key or an open circuit).
/// </summary>
internal static class ProviderAdmin
{
    /// <summary>Null when the row is missing or the new limit is below what was already used.</summary>
    public static async Task<BudgetChange?> SetBudgetLimitAsync(IServiceProvider services, string provider, int limit, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
        var budgetScope = scope.ServiceProvider.GetRequiredService<IOptions<MarketModeOptions>>().Value.BudgetScope;
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        var rows = await db.Database.SqlQuery<BudgetChange>($"""
            UPDATE market.provider_budgets AS b SET request_limit = {limit}, updated_at = {now}
            FROM (SELECT provider, scope, request_limit FROM market.provider_budgets WHERE provider = {provider} AND scope = {budgetScope} FOR UPDATE) AS old
            WHERE b.provider = old.provider AND b.scope = old.scope AND b.used_requests <= {limit}
            RETURNING b.provider, b.scope, old.request_limit AS old_limit, b.request_limit AS new_limit, b.used_requests AS used
            """).ToListAsync(cancellationToken);
        return rows.Count == 1 ? rows[0] : null;
    }

    public static async Task<bool> ResetStateAsync(IServiceProvider services, string provider, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
        var budgetScope = scope.ServiceProvider.GetRequiredService<IOptions<MarketModeOptions>>().Value.BudgetScope;
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        return await db.Database.ExecuteSqlAsync($"""
            UPDATE market.provider_states SET status = 'ok', reason = NULL, blocked_until = NULL, updated_at = {now}
            WHERE provider = {provider} AND scope = {budgetScope}
            """, cancellationToken) == 1;
    }
}
