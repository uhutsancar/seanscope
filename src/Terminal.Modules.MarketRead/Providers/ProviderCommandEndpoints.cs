using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Terminal.Contracts;
using Terminal.Contracts.Identity;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.Modules.MarketRead.MarketData;

namespace Terminal.Modules.MarketRead.Providers;

public sealed record AdminBackfillBody(IReadOnlyList<string>? Symbols, string? Interval, DateTimeOffset? From, DateTimeOffset? To);

public sealed record UserBackfillBody(Guid InstrumentId, string? Interval);

public sealed record CommandAccepted(Guid CommandId);

public sealed record BackfillEstimate(
    bool Available,
    string? Reason,
    string Interval,
    int? Remaining,
    int EstimatedRequests,
    int MaxRequests,
    DateTimeOffset? MissingFrom,
    DateTimeOffset? MissingTo,
    string? LastRunStatus,
    DateTimeOffset? LastRunAt);

/// <summary>
/// Provider refresh and backfill triggers. Admins refresh BIST or backfill any symbols; a signed-in user may only ask for the
/// missing history of one US instrument and one interval (the chart's button), rate limited and capped per day at a
/// share of the budget for the user and one for all users together (see UserBackfillQuota). Every trigger is a
/// command to the worker; nothing here reaches a provider, and none of it can change a budget limit.
/// </summary>
internal static class ProviderCommandEndpoints
{
    public const string RateLimitPolicy = "provider-actions";

    private const int MaxAdminSymbols = 30;
    private static readonly MarketCalendar Us = MarketCalendar.For(Markets.Us, alwaysOpen: false);

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/admin/providers").RequireAuthorization(policy => policy.RequireRole(Roles.Admin));
        admin.MapPost("/apinoktam/refresh", RefreshAsync);
        admin.MapPost("/alpaca/backfill", AdminBackfillAsync);

        endpoints.MapGet("/api/providers/alpaca/backfill-estimate", EstimateAsync).RequireAuthorization();
        endpoints.MapPost("/api/providers/alpaca/backfill", UserBackfillAsync).RequireAuthorization().RequireRateLimiting(RateLimitPolicy);
    }

    private static async Task<IResult> RefreshAsync(
        ClaimsPrincipal user,
        MarketReadDb db,
        OpsCommandPublisher publisher,
        IOptions<MarketModeOptions> mode,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!mode.Value.Uses(ProviderNames.Apinoktam))
        {
            return Unavailable("BIST verisi apinoktam modunda değil.");
        }

        if (await RefusalAsync(db, ProviderNames.Apinoktam, mode.Value.BudgetScope, time, cancellationToken) is { } refused)
        {
            return refused;
        }

        return await SendAsync(publisher, NewCommandId(time), OpsCommandKind.ApinoktamRefresh, mode.Value.BudgetScope, user.GetUserId(), null, time, cancellationToken);
    }

    private static async Task<IResult> AdminBackfillAsync(
        AdminBackfillBody body,
        ClaimsPrincipal user,
        MarketReadDb db,
        OpsCommandPublisher publisher,
        IOptions<MarketModeOptions> mode,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (body.Symbols is not { Count: > 0 and <= MaxAdminSymbols } symbols || body.Interval is not (BarIntervals.OneMinute or BarIntervals.OneDay)
            || body.From is not { } from || body.To is not { } to || from >= to)
        {
            return Invalid($"1–{MaxAdminSymbols} sembol, 1m ya da 1d periyot ve from < to olmalı.");
        }

        if (!mode.Value.Uses(ProviderNames.Alpaca))
        {
            return Unavailable("ABD verisi Alpaca modunda değil.");
        }

        return await RefusalAsync(db, ProviderNames.Alpaca, mode.Value.BudgetScope, time, cancellationToken)
            ?? await SendAsync(publisher, NewCommandId(time), OpsCommandKind.AlpacaBackfill, mode.Value.BudgetScope, user.GetUserId(), new BackfillRequest(symbols, body.Interval, from, to), time, cancellationToken);
    }

    private static async Task<IResult> EstimateAsync(
        Guid? instrumentId,
        string? interval,
        ClaimsPrincipal user,
        MarketReadDb db,
        IOptions<MarketModeOptions> mode,
        IOptions<UserBackfillOptions> limits,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (instrumentId is not { } id || !BarIntervals.IsValid(interval))
        {
            return Invalid("instrumentId ve geçerli bir periyot gerekli.");
        }

        var plan = await PlanAsync(db, mode.Value, limits.Value, user.GetUserId(), id, interval!, time, cancellationToken);
        return plan is null ? Invalid("Bilinmeyen ABD enstrümanı.") : TypedResults.Ok(plan.Estimate);
    }

    private static async Task<IResult> UserBackfillAsync(
        UserBackfillBody body,
        ClaimsPrincipal user,
        MarketReadDb db,
        OpsCommandPublisher publisher,
        IOptions<MarketModeOptions> mode,
        IOptions<UserBackfillOptions> limits,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!BarIntervals.IsValid(body.Interval))
        {
            return Invalid("Geçerli bir periyot gerekli.");
        }

        var userId = user.GetUserId();
        var plan = await PlanAsync(db, mode.Value, limits.Value, userId, body.InstrumentId, body.Interval!, time, cancellationToken);
        if (plan is null)
        {
            return Invalid("Bilinmeyen ABD enstrümanı.");
        }

        if (!plan.Estimate.Available)
        {
            return Refused(plan.Estimate.Reason, limits.Value);
        }

        if (plan.Estimate.MissingFrom is not { } from || plan.Estimate.MissingTo is not { } to)
        {
            return TypedResults.Ok(plan.Estimate);
        }

        // The estimate above was read without a lock; the reservation checks the shares again and holds them.
        var commandId = NewCommandId(time);
        var requests = plan.Estimate.EstimatedRequests;
        if (await UserBackfillQuota.TryReserveAsync(db, limits.Value, userId, commandId, requests, time.GetUtcNow(), cancellationToken) is { } refusal)
        {
            return Refused(refusal, limits.Value);
        }

        // The estimate is the run's page cap, so the worker never spends more than the share counted for it.
        var request = new BackfillRequest([plan.Symbol], plan.Estimate.Interval, from, to, MaxPages: requests);
        try
        {
            return await SendAsync(publisher, commandId, OpsCommandKind.AlpacaBackfill, mode.Value.BudgetScope, userId, request, time, cancellationToken);
        }
        catch (Exception exception) when (OpsCommandPublisher.NeverSent(exception))
        {
            // It never runs, so its reservation would only hold the user's share for a day. A failure that may hide
            // a sent command keeps the reservation, and so does one to release it: too much is counted, never too little.
            await ReleaseQuietlyAsync(db, commandId);
            throw;
        }
    }

    private static async Task ReleaseQuietlyAsync(MarketReadDb db, Guid commandId)
    {
        try
        {
            await UserBackfillQuota.ReleaseAsync(db, commandId, CancellationToken.None);
        }
        catch (Exception exception) when (TransientRetry.IsTransient(exception))
        {
            // The request's own failure is the one to report.
        }
    }

    private static ProblemHttpResult Refused(string? reason, UserBackfillOptions limits) => reason switch
    {
        ProviderReasonCodes.BudgetExhausted => BudgetExhausted(),
        ProviderReasonCodes.UserQuota => UserQuotaSpent(limits),
        ProviderReasonCodes.SharedQuota => SharedQuotaSpent(),
        var other => Unavailable(other ?? ""),
    };

    private sealed record BackfillPlan(string Symbol, BackfillEstimate Estimate);

    /// <summary>The default range for the interval, minus what market.bar_coverage already holds.</summary>
    private static async Task<BackfillPlan?> PlanAsync(
        MarketReadDb db,
        MarketModeOptions mode,
        UserBackfillOptions limits,
        Guid userId,
        Guid instrumentId,
        string interval,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var symbol = await db.ProviderSymbols.AsNoTracking()
            .Where(s => s.InstrumentId == instrumentId && s.Provider == ProviderNames.Alpaca)
            .Select(s => s.Symbol)
            .FirstOrDefaultAsync(cancellationToken);
        if (symbol is null)
        {
            return null;
        }

        var source = BackfillRanges.SourceInterval(interval);
        var (from, to) = BackfillRanges.Default(source, time.GetUtcNow(), Us);
        var covered = await db.BarCoverage.AsNoTracking()
            .Where(c => c.InstrumentId == instrumentId && c.Feed == Feeds.AlpacaIex && c.Interval == source && c.CoveredTo > from && c.CoveredFrom < to)
            .Select(c => new { c.CoveredFrom, c.CoveredTo })
            .ToListAsync(cancellationToken);
        var missing = BackfillRanges.UncoveredHull(covered.Select(c => (c.CoveredFrom, c.CoveredTo)), from, to);
        var estimated = missing is { } gap ? BackfillRanges.EstimateRequests(source, gap.From, gap.To) : 0;
        var (budget, lastRun) = await BudgetAndLastRunAsync(db, mode.BudgetScope, symbol, source, cancellationToken);
        var use = await UserBackfillQuota.UseAsync(db, userId, time.GetUtcNow(), cancellationToken);
        string? reason = !mode.Uses(ProviderNames.Alpaca) ? "not_live"
            : budget is not > 0 ? ProviderReasonCodes.BudgetExhausted
            : estimated > 0 ? UserBackfillQuota.Refusal(limits, use, estimated)
            : null;
        return new BackfillPlan(symbol, new BackfillEstimate(
            reason is null,
            reason,
            source,
            budget,
            estimated,
            BackfillRanges.DefaultMaxPages,
            missing?.From,
            missing?.To,
            lastRun?.Status,
            lastRun?.FinishedAt));
    }

    private sealed record LastRun(string Status, DateTimeOffset? FinishedAt);

    private static async Task<(int? Remaining, LastRun? LastRun)> BudgetAndLastRunAsync(
        MarketReadDb db,
        string scope,
        string symbol,
        string interval,
        CancellationToken cancellationToken)
    {
        var remaining = await db.ProviderBudgets.AsNoTracking()
            .Where(b => b.Provider == ProviderNames.Alpaca && b.Scope == scope)
            .Select(b => (int?)(b.RequestLimit - b.UsedRequests))
            .FirstOrDefaultAsync(cancellationToken);
        var lastRun = await db.BackfillRuns.AsNoTracking()
            .Where(r => r.Provider == ProviderNames.Alpaca && r.Symbols == symbol && r.Interval == interval)
            .OrderByDescending(r => r.StartedAt)
            .Select(r => new LastRun(r.Status, r.FinishedAt))
            .FirstOrDefaultAsync(cancellationToken);
        return (remaining, lastRun);
    }

    private static async Task<IResult?> RefusalAsync(MarketReadDb db, string provider, string scope, TimeProvider time, CancellationToken cancellationToken)
    {
        var remaining = await db.ProviderBudgets.AsNoTracking()
            .Where(b => b.Provider == provider && b.Scope == scope)
            .Select(b => (int?)(b.RequestLimit - b.UsedRequests))
            .FirstOrDefaultAsync(cancellationToken);
        if (remaining is not > 0)
        {
            return BudgetExhausted();
        }

        var state = await db.ProviderStates.AsNoTracking().FirstOrDefaultAsync(s => s.Provider == provider && s.Scope == scope, cancellationToken);
        return state is { Status: "disabled" } || state?.BlockedUntil > time.GetUtcNow()
            ? Unavailable($"Sağlayıcı şu an kullanılamıyor: {state!.Reason}.")
            : null;
    }

    private static Guid NewCommandId(TimeProvider time) => Guid.CreateVersion7(time.GetUtcNow());

    private static async Task<IResult> SendAsync(
        OpsCommandPublisher publisher,
        Guid commandId,
        OpsCommandKind kind,
        string scope,
        Guid requestedBy,
        BackfillRequest? backfill,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var command = new OpsCommand { CommandId = commandId, Kind = kind, Scope = scope, RequestedAt = now, RequestedBy = requestedBy, Backfill = backfill };
        await publisher.PublishAsync(command, cancellationToken);
        return TypedResults.Accepted((string?)null, new CommandAccepted(command.CommandId));
    }

    private static ProblemHttpResult BudgetExhausted() => TypedResults.Problem(
        statusCode: StatusCodes.Status422UnprocessableEntity,
        title: "Bütçe tükendi: bu sağlayıcıya yeni istek gönderilmez.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ProviderBudgetExhausted });

    private static ProblemHttpResult UserQuotaSpent(UserBackfillOptions limits) => TypedResults.Problem(
        statusCode: StatusCodes.Status429TooManyRequests,
        title: $"Son 24 saatte en çok {limits.PerUserPerDay} sağlayıcı isteği kullanılabilir; biraz sonra tekrar dene.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.RateLimited, ["reason"] = ProviderReasonCodes.UserQuota });

    private static ProblemHttpResult SharedQuotaSpent() => TypedResults.Problem(
        statusCode: StatusCodes.Status429TooManyRequests,
        title: "Son 24 saatte tüm kullanıcılara ayrılan geçmiş yükleme payı doldu; daha sonra tekrar dene.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.RateLimited, ["reason"] = ProviderReasonCodes.SharedQuota });

    private static ProblemHttpResult Unavailable(string title) => TypedResults.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        title: title,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ProviderUnavailable });

    private static ValidationProblem Invalid(string message) => TypedResults.ValidationProblem(
        new Dictionary<string, string[]>(StringComparer.Ordinal) { ["body"] = [message] },
        title: message,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ErrorCodes.ValidationFailed });
}
