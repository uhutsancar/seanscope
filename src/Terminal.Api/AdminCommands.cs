using System.Globalization;
using Terminal.Api.Database;
using Terminal.Modules.Identity;
using Terminal.Modules.MarketRead;
using Terminal.Modules.PaperTrading;

namespace Terminal.Api;

internal enum AdminCommand
{
    Migrate,
    Seed,
    Reconcile,
    BudgetSet,
    ProviderReset,
    GrantAdmin,
}

internal sealed record AdminInvocation(AdminCommand Command, IReadOnlyDictionary<string, string> Flags);

internal static partial class AdminCommands
{
    private const int MismatchExitCode = 2;
    private const int UsageExitCode = 64;

    public static AdminInvocation? Parse(string[] args) => args switch
    {
        ["migrate", ..] => new(AdminCommand.Migrate, Flags(args)),
        ["seed", ..] => new(AdminCommand.Seed, Flags(args)),
        ["reconcile", ..] => new(AdminCommand.Reconcile, Flags(args)),
        ["budget", "set", ..] => new(AdminCommand.BudgetSet, Flags(args)),
        ["provider", "reset", ..] => new(AdminCommand.ProviderReset, Flags(args)),
        ["grant-admin", ..] => new(AdminCommand.GrantAdmin, Flags(args)),
        _ => null,
    };

    public static async Task<int> RunAsync(AdminInvocation invocation, IServiceProvider services, CancellationToken cancellationToken)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Terminal.Admin");
        switch (invocation.Command)
        {
            case AdminCommand.Migrate:
                var applied = await ModuleMigrator.MigrateAsync(services, logger, cancellationToken);
                LogMigrateFinished(logger, applied);
                break;
            case AdminCommand.Seed:
                var seeded = await MarketReadModule.SeedAsync(services, cancellationToken);
                LogSeedFinished(logger, seeded);
                break;
            case AdminCommand.Reconcile:
                // Each mismatch is already logged with its ids; the exit code lets a script notice.
                var mismatches = await PaperTradingModule.ReconcileAsync(services, cancellationToken);
                LogReconcileFinished(logger, mismatches);
                return mismatches == 0 ? 0 : MismatchExitCode;
            case AdminCommand.BudgetSet:
                return await SetBudgetAsync(invocation.Flags, services, logger, cancellationToken);
            case AdminCommand.ProviderReset:
                return await ResetProviderAsync(invocation.Flags, services, logger, cancellationToken);
            case AdminCommand.GrantAdmin:
                return await GrantAdminAsync(invocation.Flags, services, logger, cancellationToken);
        }

        return 0;
    }

    /// <summary>plan-05 §1: the only way to raise a provider limit. Who, when, old and new value go to the log.</summary>
    private static async Task<int> SetBudgetAsync(IReadOnlyDictionary<string, string> flags, IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        if (!flags.TryGetValue("provider", out var provider)
            || !int.TryParse(flags.GetValueOrDefault("limit"), NumberStyles.None, CultureInfo.InvariantCulture, out var limit))
        {
            LogUsage(logger, "budget set --provider <alpaca|apinoktam> --limit <N>");
            return UsageExitCode;
        }

        var change = await MarketReadModule.SetBudgetLimitAsync(services, provider, limit, cancellationToken);
        if (change is null)
        {
            LogBudgetRefused(logger, provider, limit);
            return UsageExitCode;
        }

        var at = services.GetRequiredService<TimeProvider>().GetUtcNow();
        LogBudgetChanged(logger, Environment.UserName, at, change.Provider, change.Scope, change.OldLimit, change.NewLimit, change.Used);
        return 0;
    }

    private static async Task<int> ResetProviderAsync(IReadOnlyDictionary<string, string> flags, IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        if (!flags.TryGetValue("provider", out var provider))
        {
            LogUsage(logger, "provider reset --provider <alpaca|apinoktam>");
            return UsageExitCode;
        }

        var reset = await MarketReadModule.ResetProviderStateAsync(services, provider, cancellationToken);
        LogProviderReset(logger, Environment.UserName, provider, reset);
        return 0;
    }

    private static async Task<int> GrantAdminAsync(IReadOnlyDictionary<string, string> flags, IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        if (!flags.TryGetValue("email", out var email))
        {
            LogUsage(logger, "grant-admin --email <address>");
            return UsageExitCode;
        }

        var granted = await IdentityModule.GrantAdminAsync(services, email, cancellationToken);
        LogAdminGranted(logger, Environment.UserName, granted);
        return granted ? 0 : UsageExitCode;
    }

    private static Dictionary<string, string> Flags(string[] args)
    {
        var flags = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                flags[args[i][2..]] = args[i + 1];
            }
        }

        return flags;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "migrate finished: {Applied} migration(s) applied in total")]
    private static partial void LogMigrateFinished(ILogger logger, int applied);

    [LoggerMessage(Level = LogLevel.Information, Message = "seed finished: {Changed} catalogue row(s) inserted or updated")]
    private static partial void LogSeedFinished(ILogger logger, int changed);

    [LoggerMessage(Level = LogLevel.Information, Message = "reconcile finished: {Mismatches} mismatch(es) found")]
    private static partial void LogReconcileFinished(ILogger logger, int mismatches);

    [LoggerMessage(Level = LogLevel.Warning, Message = "budget limit changed by {Operator} at {At}: {Provider}/{Scope} {OldLimit} -> {NewLimit} ({Used} used)")]
    private static partial void LogBudgetChanged(ILogger logger, string @operator, DateTimeOffset at, string provider, string scope, int oldLimit, int newLimit, int used);

    [LoggerMessage(Level = LogLevel.Error, Message = "budget set refused for {Provider}: no budget row, or limit {Limit} is below the requests already used")]
    private static partial void LogBudgetRefused(ILogger logger, string provider, int limit);

    [LoggerMessage(Level = LogLevel.Warning, Message = "provider state reset by {Operator}: {Provider} (row found: {Found})")]
    private static partial void LogProviderReset(ILogger logger, string @operator, string provider, bool found);

    [LoggerMessage(Level = LogLevel.Warning, Message = "admin role granted by {Operator}: user found {Found}")]
    private static partial void LogAdminGranted(ILogger logger, string @operator, bool found);

    [LoggerMessage(Level = LogLevel.Error, Message = "usage: {Usage}")]
    private static partial void LogUsage(ILogger logger, string usage);
}
