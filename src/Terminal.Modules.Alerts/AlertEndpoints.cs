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
using Terminal.Modules.Alerts.Data;
using Terminal.Modules.Alerts.Engine;

namespace Terminal.Modules.Alerts;

public sealed record CreateAlertRequest(Guid? InstrumentId, string? Condition, decimal? Threshold, int? CooldownSeconds, string? Rearm);

public sealed record UpdateAlertRequest(string? Condition, decimal? Threshold, int? CooldownSeconds, string? Rearm, string? State);

public sealed record AlertResponse(
    Guid Id,
    Guid InstrumentId,
    string Feed,
    string Condition,
    decimal Threshold,
    string State,
    int CooldownSeconds,
    string Rearm,
    string? LastSide,
    DateTimeOffset? LastTriggeredAt,
    int Version,
    DateTimeOffset CreatedAt);

internal static class AlertEndpoints
{
    public const int MaxAlertsPerUser = 100;
    public const int MaxCooldownSeconds = 86_400;
    private const int DefaultCooldownSeconds = 300;
    private const string CodeKey = "code";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var alerts = endpoints.MapGroup("/api/alerts").RequireAuthorization();
        alerts.MapGet("/", ListAsync);
        alerts.MapPost("/", CreateAsync);
        alerts.MapPut("/{id:guid}", UpdateAsync);
        alerts.MapDelete("/{id:guid}", DeleteAsync);
    }

    private static async Task<IResult> ListAsync(ClaimsPrincipal user, AlertsDb db, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var alerts = await db.Alerts.AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderBy(a => a.CreatedAt)
            .Take(MaxAlertsPerUser)
            .Select(a => new AlertResponse(a.Id, a.InstrumentId, a.Feed, a.Condition, a.Threshold, a.State, a.CooldownSeconds, a.Rearm, a.LastSide, a.LastTriggeredAt, a.Version, a.CreatedAt))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(alerts);
    }

    private static async Task<IResult> CreateAsync(
        CreateAlertRequest request,
        ClaimsPrincipal user,
        AlertsDb db,
        IInstrumentCatalog catalog,
        ILatestQuoteSource quotes,
        IOptions<MarketModeOptions> mode,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (Validate(request.Condition, request.Threshold, request.CooldownSeconds, request.Rearm, state: null, creating: true) is { } invalid)
        {
            return invalid;
        }

        var instrument = request.InstrumentId is { } instrumentId ? (await catalog.FindByIdsAsync([instrumentId], cancellationToken)) is [var found, ..] ? found : null : null;
        if (instrument is null)
        {
            return Invalid("instrumentId", "Enstrüman bulunamadı.");
        }

        var userId = user.GetUserId();
        var now = time.GetUtcNow();
        var feed = mode.Value.FeedFor(instrument.Market);
        var side = await SideNowAsync(quotes, instrument.Id, feed, request.Threshold!.Value, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Serialises one user's creations so two concurrent requests cannot both pass the limit.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({userId.ToString()}, 0))", cancellationToken);
        if (await db.Alerts.CountAsync(a => a.UserId == userId, cancellationToken) >= MaxAlertsPerUser)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                title: $"En fazla {MaxAlertsPerUser} alarm kurulabilir.",
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { [CodeKey] = ErrorCodes.ValidationFailed });
        }

        var alert = NewAlert(request, userId, instrument.Id, feed, side, now);
        db.Alerts.Add(alert);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Created($"/api/alerts/{alert.Id}", ToResponse(alert));
    }

    private static PriceAlert NewAlert(CreateAlertRequest request, Guid userId, Guid instrumentId, string feed, string? side, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        UserId = userId,
        InstrumentId = instrumentId,
        Feed = feed,
        Condition = request.Condition!,
        Threshold = request.Threshold!.Value,
        State = AlertStates.Armed,
        CooldownSeconds = request.CooldownSeconds ?? DefaultCooldownSeconds,
        Rearm = request.Rearm ?? RearmModes.Once,
        LastSide = side,
        Version = 1,
        CreatedAt = now,
        UpdatedAt = now,
    };

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateAlertRequest request,
        ClaimsPrincipal user,
        AlertsDb db,
        ILatestQuoteSource quotes,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (Validate(request.Condition, request.Threshold, request.CooldownSeconds, request.Rearm, request.State, creating: false) is { } invalid)
        {
            return invalid;
        }

        var userId = user.GetUserId();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The engine locks the same row while it triggers, so an edit and a trigger never interleave.
        var alert = await db.Alerts.FromSql($"SELECT * FROM alerts.price_alerts WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (alert is null || alert.UserId != userId)
        {
            return NotFound();
        }

        alert.Condition = request.Condition ?? alert.Condition;
        alert.Threshold = request.Threshold ?? alert.Threshold;
        alert.CooldownSeconds = request.CooldownSeconds ?? alert.CooldownSeconds;
        alert.Rearm = request.Rearm ?? alert.Rearm;
        alert.State = request.State ?? alert.State;
        // Any edit starts the alert over from where the price is now, so a side recorded for the old threshold never
        // fires it.
        alert.LastSide = await SideNowAsync(quotes, alert.InstrumentId, alert.Feed, alert.Threshold, cancellationToken);
        alert.Version++;
        alert.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(ToResponse(alert));
    }

    /// <summary>
    /// The side of the threshold the latest price is on, recorded as the alert is saved, so a crossing in the seconds
    /// before the engine loads the alert still fires it. Null when no price is cached: the engine's first price then
    /// only records the side.
    /// </summary>
    private static async Task<string?> SideNowAsync(ILatestQuoteSource quotes, Guid instrumentId, string feed, decimal threshold, CancellationToken cancellationToken) =>
        await quotes.GetAsync(instrumentId, cancellationToken) is { } quote && quote.Feed == feed
            && AlertEngine.PriceOf(quote.Bid, quote.Ask, last: null) is { } price
            ? CrossingRules.SideOf(price, threshold)
            : null;

    private static async Task<IResult> DeleteAsync(Guid id, ClaimsPrincipal user, AlertsDb db, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var deleted = await db.Alerts.Where(a => a.Id == id && a.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        return deleted == 0 ? NotFound() : TypedResults.NoContent();
    }

    private static ValidationProblem? Validate(string? condition, decimal? threshold, int? cooldown, string? rearm, string? state, bool creating)
    {
        if ((creating || condition is not null) && !AlertConditions.IsValid(condition))
        {
            return Invalid("condition", "Koşul crosses_above veya crosses_below olmalı.");
        }

        if ((creating || threshold is not null) && threshold is not > 0)
        {
            return Invalid("threshold", "Eşik sıfırdan büyük olmalı.");
        }

        if (cooldown is < 0 or > MaxCooldownSeconds)
        {
            return Invalid("cooldownSeconds", $"Bekleme süresi 0 ile {MaxCooldownSeconds} saniye arasında olmalı.");
        }

        if (rearm is not null && !RearmModes.IsValid(rearm))
        {
            return Invalid("rearm", "Yeniden kurma once veya auto olmalı.");
        }

        return state is null or AlertStates.Armed or AlertStates.Disabled
            ? null
            : Invalid("state", "Durum yalnızca armed veya disabled yapılabilir.");
    }

    private static AlertResponse ToResponse(PriceAlert a) =>
        new(a.Id, a.InstrumentId, a.Feed, a.Condition, a.Threshold, a.State, a.CooldownSeconds, a.Rearm, a.LastSide, a.LastTriggeredAt, a.Version, a.CreatedAt);

    private static ProblemHttpResult NotFound() => TypedResults.Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Kayıt bulunamadı.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { [CodeKey] = ErrorCodes.NotFound });

    private static ValidationProblem Invalid(string field, string message) => TypedResults.ValidationProblem(
        new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] },
        title: message,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { [CodeKey] = ErrorCodes.ValidationFailed });
}
