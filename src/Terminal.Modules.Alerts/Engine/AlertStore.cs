using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Modules.Alerts.Data;

namespace Terminal.Modules.Alerts.Engine;

/// <summary>Reads the engine's in-memory state from PostgreSQL: everything on (re)assignment, then what changed.</summary>
internal sealed class AlertStore(IServiceScopeFactory scopes)
{
    public Task<List<AlertState>> LoadActiveAsync(CancellationToken cancellationToken) =>
        QueryAsync(alerts => alerts.Where(a => a.State != AlertStates.Disabled), cancellationToken);

    /// <summary>Includes disabled alerts, so the book can drop them.</summary>
    public Task<List<AlertState>> LoadChangedSinceAsync(DateTimeOffset since, CancellationToken cancellationToken) =>
        QueryAsync(alerts => alerts.Where(a => a.UpdatedAt > since), cancellationToken);

    public static AlertState ToState(PriceAlert a) =>
        new(a.Id, a.UserId, a.InstrumentId, a.Feed, a.Condition, a.Threshold, a.State, a.CooldownSeconds, a.Rearm, a.LastSide, a.LastTriggeredAt);

    private async Task<List<AlertState>> QueryAsync(Func<IQueryable<PriceAlert>, IQueryable<PriceAlert>> filter, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var alerts = scope.ServiceProvider.GetRequiredService<AlertsDb>().Alerts.AsNoTracking();
        return await filter(alerts)
            .Select(a => new AlertState(a.Id, a.UserId, a.InstrumentId, a.Feed, a.Condition, a.Threshold, a.State, a.CooldownSeconds, a.Rearm, a.LastSide, a.LastTriggeredAt))
            .ToListAsync(cancellationToken);
    }
}
