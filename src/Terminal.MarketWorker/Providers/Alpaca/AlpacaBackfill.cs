using System.Text.Json;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using Terminal.Contracts.Market;
using Terminal.MarketWorker.Bars;
using Terminal.MarketWorker.Catalog;

namespace Terminal.MarketWorker.Providers.Alpaca;

internal static class BackfillStatuses
{
    public const string Completed = "completed";
    public const string Partial = "partial";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
}

internal sealed record BackfillTarget(string Symbol, AdapterInstrument Instrument);

internal sealed record BackfillOutcome(string Status, int Pages, int Bars, string? Detail);

/// <summary>
/// Loads missing 1m or 1d history for several symbols, one budget right per page, at most MaxPagesPerBackfill pages
/// over the whole run, or fewer when the request carries a lower cap. Only the gaps market.bar_coverage leaves open
/// are asked for, each symbol for its own: symbols sharing a gap share a request, and gaps are joined only where one
/// request costs fewer pages than two (see BackfillRanges.Plan). Only what was really loaded is recorded as covered,
/// so a range is never requested twice. A user's run also records its pages against the user's quota.
/// </summary>
internal sealed partial class AlpacaBackfill(
    AlpacaBarsClient client,
    WorkerCatalog catalog,
    CoverageStore coverage,
    BarRepository repository,
    IOptions<AlpacaOptions> options,
    TimeProvider time,
    ILogger<AlpacaBackfill> logger)
{
    private static readonly MarketCalendar Us = MarketCalendar.For(Markets.Us, alwaysOpen: false);

    public async Task<BackfillOutcome> RunAsync(BackfillRequest request, Guid? requestedBy, Guid? commandId, CancellationToken cancellationToken)
    {
        var startedAt = time.GetUtcNow();
        var outcome = await LoadAsync(request, cancellationToken);
        await coverage.RecordRunAsync(request, outcome, requestedBy, startedAt, cancellationToken);
        if (commandId is { } id)
        {
            await coverage.SettleUserRequestAsync(id, outcome.Pages, cancellationToken);
        }

        LogFinished(logger, request.Symbols.Count, request.Interval, outcome.Status, outcome.Pages, outcome.Bars);
        return outcome;
    }

    private async Task<BackfillOutcome> LoadAsync(BackfillRequest request, CancellationToken cancellationToken)
    {
        if (request.Interval is not (BarIntervals.OneMinute or BarIntervals.OneDay) || request.From >= request.To)
        {
            return new BackfillOutcome(BackfillStatuses.Failed, 0, 0, "interval must be 1m or 1d with from < to");
        }

        var known = await catalog.ProviderSymbolsAsync(ProviderNames.Alpaca, cancellationToken);
        var needs = new List<(string Symbol, IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> Gaps)>();
        foreach (var symbol in request.Symbols.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!known.TryGetValue(symbol, out var instrument))
            {
                continue;
            }

            var covered = await coverage.RangesAsync(instrument.InstrumentId, request.Interval, request.From, request.To, cancellationToken);
            if (BackfillRanges.Uncovered(covered, request.From, request.To) is { Count: > 0 } gaps)
            {
                needs.Add((symbol, gaps));
            }
        }

        if (needs.Count == 0)
        {
            return new BackfillOutcome(BackfillStatuses.Skipped, 0, 0, "already covered");
        }

        var parts = BackfillRanges.Plan(request.Interval, needs);
        var maxPages = request.MaxPages is > 0 and var cap ? Math.Min(cap, options.Value.MaxPagesPerBackfill) : options.Value.MaxPagesPerBackfill;
        return await FetchAsync(parts, known, request.Interval, maxPages, cancellationToken);
    }

    private async Task<BackfillOutcome> FetchAsync(
        IReadOnlyList<BackfillPart> parts,
        IReadOnlyDictionary<string, AdapterInstrument> known,
        string interval,
        int maxPages,
        CancellationToken cancellationToken)
    {
        var pages = 0;
        var bars = 0;
        string? stopped = null;
        foreach (var part in parts)
        {
            var progress = new BackfillProgress(part.Symbols.Select(symbol => new BackfillTarget(symbol, known[symbol])).ToList());
            string? token = null;
            do
            {
                if (pages >= maxPages)
                {
                    stopped = $"page limit {maxPages} reached";
                    break;
                }

                AlpacaBarsPage page;
                try
                {
                    page = await client.GetPageAsync(part.Symbols, interval, part.From, part.To, token, cancellationToken);
                }
                catch (Exception exception) when (exception is ProviderBudgetExhaustedException or ProviderBudgetUnavailableException
                    or AlpacaHttpException or TimeoutRejectedException or HttpRequestException or JsonException)
                {
                    stopped = exception is ProviderBudgetExhaustedException ? ProviderReasons.BudgetExhausted : exception.GetType().Name;
                    break;
                }

                pages++;
                await StoreAsync(page, interval, progress, cancellationToken);
                token = page.NextPageToken;
            }
            while (token is not null);

            // A part the run stopped in is recorded as far as it got; the parts after it were not asked for at all.
            await RecordCoverageAsync(progress, interval, part.From, part.To, complete: stopped is null, cancellationToken);
            bars += progress.Bars;
            if (stopped is not null)
            {
                break;
            }
        }

        if (stopped is null)
        {
            return new BackfillOutcome(BackfillStatuses.Completed, pages, bars, null);
        }

        return new BackfillOutcome(bars > 0 ? BackfillStatuses.Partial : BackfillStatuses.Failed, pages, bars, stopped);
    }

    private async Task StoreAsync(AlpacaBarsPage page, string interval, BackfillProgress progress, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var seq = now.ToUnixTimeMilliseconds() * 1000;
        foreach (var (symbol, bars) in page.Bars ?? [])
        {
            if (!progress.TryGet(symbol, out var target) || bars.Count == 0)
            {
                continue;
            }

            var rows = bars.ConvertAll(bar => ToRow(bar, interval, now));
            await repository.UpsertProviderBarsAsync(target.Instrument.InstrumentId, Feeds.AlpacaIex, interval, rows, seq, now, cancellationToken);
            progress.Saw(symbol, bars[^1].Time, rows.Count);
        }
    }

    private async Task RecordCoverageAsync(BackfillProgress progress, string interval, DateTimeOffset from, DateTimeOffset to, bool complete, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var step = interval == BarIntervals.OneDay ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(1);
        foreach (var target in progress.Targets)
        {
            // Pages run symbol by symbol (A to Z); when the run stopped early, symbols before the one being read are
            // complete, that one is loaded up to its last bar, and later ones are not loaded at all.
            DateTimeOffset? until = complete || progress.IsBeforeCurrent(target.Symbol) ? to
                : progress.LastTime(target.Symbol) is { } last && target.Symbol == progress.Current ? last + step : null;
            if (until is not { } end || end <= from)
            {
                continue;
            }

            await coverage.AddAsync(target.Instrument.InstrumentId, interval, from, end, cancellationToken);
            if (interval == BarIntervals.OneMinute)
            {
                foreach (var derived in BarBuckets.DerivedFor(Feeds.AlpacaIex))
                {
                    await repository.RecomputeDerivedRangeAsync(target.Instrument.InstrumentId, Feeds.AlpacaIex, derived, from, end, now, cancellationToken);
                }
            }
        }
    }

    private static ProviderBarRow ToRow(AlpacaBar bar, string interval, DateTimeOffset now)
    {
        if (interval == BarIntervals.OneDay)
        {
            // Daily bars are stamped at midnight New York; the bucket is that session's opening time.
            var session = Us.SessionDate(bar.Time);
            return new ProviderBarRow(Us.SessionOpen(session), session, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume, bar.TradeCount, Us.SessionEnd(session) <= now);
        }

        var start = bar.Time.ToUniversalTime();
        return new ProviderBarRow(start, Us.SessionDate(start), bar.Open, bar.High, bar.Low, bar.Close, bar.Volume, bar.TradeCount, start.AddMinutes(1) <= now);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "alpaca backfill of {Symbols} symbol(s) {Interval}: {Status}, {Pages} page(s), {Bars} bar(s)")]
    private static partial void LogFinished(ILogger logger, int symbols, string interval, string status, int pages, int bars);
}

/// <summary>What one backfill has seen so far, for deciding which symbols it completed.</summary>
internal sealed class BackfillProgress(List<BackfillTarget> targets)
{
    private readonly Dictionary<string, BackfillTarget> bySymbol = targets.ToDictionary(t => t.Symbol, StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> lastTimes = new(StringComparer.Ordinal);

    public IReadOnlyList<BackfillTarget> Targets => targets;
    public int Bars { get; private set; }
    public string? Current { get; private set; }

    public bool TryGet(string symbol, out BackfillTarget target) => bySymbol.TryGetValue(symbol, out target!);

    public void Saw(string symbol, DateTimeOffset last, int bars)
    {
        lastTimes[symbol] = last;
        Bars += bars;
        if (Current is null || string.CompareOrdinal(symbol, Current) > 0)
        {
            Current = symbol;
        }
    }

    public DateTimeOffset? LastTime(string symbol) => lastTimes.TryGetValue(symbol, out var last) ? last : null;

    public bool IsBeforeCurrent(string symbol) => Current is not null && string.CompareOrdinal(symbol, Current) < 0;
}
