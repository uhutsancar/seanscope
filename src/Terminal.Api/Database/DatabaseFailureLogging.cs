using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Terminal.Modules.Alerts.Data;
using Terminal.Modules.Identity;
using Terminal.Modules.MarketRead;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.Workspace;

namespace Terminal.Api.Database;

/// <summary>
/// EF Core logs a failed connection, command, query or save at Error with the whole exception, then throws it to the
/// caller, which logs it again where it is handled (the 503 and 409 handlers, a consumer's retry or dead-letter, the
/// unhandled-exception log). One missing table printed three stack traces per request. These events go to Debug,
/// so one failure is one entry.
/// </summary>
internal static class DatabaseFailureLogging
{
    public static IServiceCollection LogDatabaseFailuresOnce(this IServiceCollection services) => services
        .ConfigureDbContext<IdentityDb>(LogFailuresAtDebug)
        .ConfigureDbContext<MarketReadDb>(LogFailuresAtDebug)
        .ConfigureDbContext<WorkspaceDb>(LogFailuresAtDebug)
        .ConfigureDbContext<PaperDb>(LogFailuresAtDebug)
        .ConfigureDbContext<AlertsDb>(LogFailuresAtDebug);

    private static void LogFailuresAtDebug(IServiceProvider _, DbContextOptionsBuilder options) =>
        options.ConfigureWarnings(warnings => warnings.Log(
            (RelationalEventId.ConnectionError, LogLevel.Debug),
            (RelationalEventId.CommandError, LogLevel.Debug),
            (CoreEventId.QueryIterationFailed, LogLevel.Debug),
            (CoreEventId.SaveChangesFailed, LogLevel.Debug)));
}
