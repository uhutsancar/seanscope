using Microsoft.EntityFrameworkCore;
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
            }

            LogMigrated(logger, contextType.Name, pending);
            total += pending;
        }

        return total;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Context}: {Count} migration(s) applied")]
    private static partial void LogMigrated(ILogger logger, string context, int count);
}
