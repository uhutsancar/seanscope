using Microsoft.EntityFrameworkCore;
using Terminal.Hosting;
using Terminal.Modules.Alerts.Data;
using Terminal.Modules.Identity;
using Terminal.Modules.MarketRead;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.Workspace;

namespace Terminal.Api.Database;

public static partial class ModuleMigrator
{
    // Applied in this order; later modules may reference earlier schemas.
    private static readonly Type[] ContextsInOrder = [typeof(IdentityDb), typeof(MarketReadDb), typeof(WorkspaceDb), typeof(PaperDb), typeof(AlertsDb)];

    public static async Task<int> MigrateAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var total = 0;
        foreach (var contextType in ContextsInOrder)
        {
            var db = (DbContext)scope.ServiceProvider.GetRequiredService(contextType);
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).Count();
            if (pending > 0)
            {
                await db.Database.MigrateAsync(cancellationToken);
                LogMigrated(logger, contextType.Name, pending);
            }

            total += pending;
        }

        return total;
    }

    /// <summary>
    /// Development only. A pull that brings a new migration otherwise leaves the API answering 503 on every request
    /// that touches the new table until <c>migrate</c> is run by hand. Other environments keep <c>migrate</c> as its
    /// own step, run once per deploy rather than once per instance. An unreachable database does not stop the start:
    /// requests answer 503 as before, and <c>migrate</c> can be run once it is back.
    /// </summary>
    public static async Task MigrateOnStartAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await MigrateAsync(services, logger, cancellationToken);
        }
        catch (Exception exception) when (TransientRetry.IsTransient(exception))
        {
            LogStartMigrationSkipped(logger, exception.GetBaseException().Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Context}: {Count} migration(s) applied")]
    private static partial void LogMigrated(ILogger logger, string context, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pending migrations were not checked at start ({Reason}); run `migrate` once the database is reachable")]
    private static partial void LogStartMigrationSkipped(ILogger logger, string reason);
}
