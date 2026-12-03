using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Terminal.Modules.Identity;

/// <summary>The open hub connections on this instance, with the user, security stamp and session each was opened with.</summary>
internal sealed class HubSessions
{
    private readonly ConcurrentDictionary<string, HubSession> open = new(StringComparer.Ordinal);

    public void Add(HubCallerContext context, Guid userId, string? stamp, Guid? sessionId) =>
        open[context.ConnectionId] = new HubSession(userId, stamp, sessionId, context);

    public void Remove(string connectionId) => open.TryRemove(connectionId, out _);

    public IReadOnlyList<HubSession> Snapshot() => [.. open.Values];
}

internal sealed record HubSession(Guid UserId, string? Stamp, Guid? SessionId, HubCallerContext Context);

/// <summary>Registers every connection of every hub, whatever module owns the hub.</summary>
internal sealed class HubSessionFilter(HubSessions sessions, IOptions<IdentityOptions> identity) : IHubFilter
{
    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        var principal = context.Context.User;
        if (Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            sessions.Add(context.Context, userId, principal!.FindFirstValue(identity.Value.ClaimsIdentity.SecurityStampClaimType), SessionIds.Of(principal));
        }

        try
        {
            await next(context);
        }
        catch
        {
            // A connection refused while connecting never reaches OnDisconnectedAsync.
            sessions.Remove(context.Context.ConnectionId);
            throw;
        }
    }

    public async Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next)
    {
        sessions.Remove(context.Context.ConnectionId);
        await next(context, exception);
    }
}

/// <summary>
/// A hub connection authenticates once, when it opens; the cookie checks that follow happen only on HTTP requests.
/// Every minute this checks each open connection's session and closes the ones whose session was signed out, whose
/// account signed out everywhere (the stamp was renewed) or whose user no longer exists, so a stolen cookie cannot
/// keep a live feed of someone's orders and alerts open after its owner signed out. The web app, told by the
/// dropped connection, asks /api/me and leaves for the sign-in page.
/// </summary>
internal sealed partial class HubSessionValidator(
    HubSessions sessions,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<HubSessionValidator> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await CheckAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested
                && exception is NpgsqlException or TimeoutException or InvalidOperationException { InnerException: NpgsqlException or TimeoutException })
            {
                // The database is unreachable: nothing can be checked, so nothing is closed; the next tick tries again.
                LogCheckFailed(logger, exception.GetType().Name);
            }
        }
    }

    internal async Task<int> CheckAsync(CancellationToken cancellationToken)
    {
        var open = sessions.Snapshot();
        if (open.Count == 0)
        {
            return 0;
        }

        var userIds = open.Select(session => session.UserId).Distinct().ToList();
        var sessionIds = open.Select(session => session.SessionId).OfType<Guid>().Distinct().ToList();
        Dictionary<Guid, string?> stamps;
        HashSet<Guid> ended;
        await using (var scope = scopes.CreateAsyncScope())
        {
            stamps = await scope.ServiceProvider.GetRequiredService<IdentityDb>().Users.AsNoTracking()
                .Where(user => userIds.Contains(user.Id))
                .ToDictionaryAsync(user => user.Id, user => user.SecurityStamp, cancellationToken);
            ended = await scope.ServiceProvider.GetRequiredService<SessionStore>().EndedAmongAsync(sessionIds, cancellationToken);
        }

        var closed = 0;
        foreach (var session in open)
        {
            if (!stamps.TryGetValue(session.UserId, out var stamp) || !string.Equals(stamp, session.Stamp, StringComparison.Ordinal)
                || session.SessionId is not { } sessionId || ended.Contains(sessionId))
            {
                session.Context.Abort();
                sessions.Remove(session.Context.ConnectionId);
                closed++;
            }
        }

        if (closed > 0)
        {
            LogClosed(logger, closed);
        }

        return closed;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "closed {Count} hub connection(s) whose session has ended")]
    private static partial void LogClosed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "hub sessions not checked: {Error}")]
    private static partial void LogCheckFailed(ILogger logger, string error);
}
