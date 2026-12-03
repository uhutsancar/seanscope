using Microsoft.EntityFrameworkCore;

namespace Terminal.Modules.MarketRead;

/// <summary>The request budget of one provider in one scope. Written only by the worker's atomic UPDATE.</summary>
internal sealed class ProviderBudget
{
    public required string Provider { get; init; }
    public required string Scope { get; init; }
    public int RequestLimit { get; init; }
    public int UsedRequests { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>One row per request sent to a provider. No key, header or URL query is stored.</summary>
internal sealed class ProviderRequestLogEntry
{
    public long Id { get; init; }
    public DateTimeOffset At { get; init; }
    public required string Provider { get; init; }
    public required string Scope { get; init; }
    public required string Endpoint { get; init; }
    public int? StatusCode { get; init; }
    public required string Outcome { get; init; }
    public int DurationMs { get; init; }
    public int Remaining { get; init; }
}

/// <summary>Why a provider is not being asked (circuit, invalid key) and when data last arrived.</summary>
internal sealed class ProviderStateRow
{
    public required string Provider { get; init; }
    public required string Scope { get; init; }
    public required string Status { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? BlockedUntil { get; init; }
    public DateTimeOffset? LastSuccessAt { get; init; }
    public DateTimeOffset? LastDataAt { get; init; }
    public DateTimeOffset? LastErrorAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A range of provider history already loaded, so it is never requested twice.</summary>
internal sealed class BarCoverage
{
    public Guid InstrumentId { get; init; }
    public required string Feed { get; init; }
    public required string Interval { get; init; }
    public DateTimeOffset CoveredFrom { get; init; }
    public DateTimeOffset CoveredTo { get; init; }
}

internal sealed class BackfillRun
{
    public Guid Id { get; init; }
    public required string Provider { get; init; }
    public required string Symbols { get; init; }
    public required string Interval { get; init; }
    public DateTimeOffset RangeFrom { get; init; }
    public DateTimeOffset RangeTo { get; init; }
    public required string Status { get; init; }
    public int Pages { get; init; }
    public Guid? RequestedBy { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public string? Detail { get; init; }
}

/// <summary>
/// One accepted "load missing history" request of a user. The API reserves the request's estimate when it accepts
/// it, so quota checks count work still queued or running; the worker that runs it records what it really spent.
/// </summary>
internal sealed class UserBackfillRequest
{
    public Guid CommandId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset RequestedAt { get; init; }
    public int ReservedRequests { get; init; }

    /// <summary>Provider requests the run spent; null until a worker has run it.</summary>
    public int? UsedRequests { get; init; }
}

/// <summary>Apinoktam snapshots kept as a sampled price line, never as candles.</summary>
internal sealed class PriceSample
{
    public Guid InstrumentId { get; init; }
    public required string Feed { get; init; }
    public DateTimeOffset SampledAt { get; init; }
    public decimal Price { get; init; }
    public DateTimeOffset? ExchangeTime { get; init; }
}

internal static class ProviderTables
{
    private const int ProviderMaxLength = 32;
    private const int ScopeMaxLength = 32;
    private const int EndpointMaxLength = 32;
    private const int OutcomeMaxLength = 32;
    private const int StatusMaxLength = 24;
    private const int ReasonMaxLength = 64;
    private const int FeedMaxLength = 32;
    private const int IntervalMaxLength = 4;
    private const int SymbolsMaxLength = 1024;
    private const int DetailMaxLength = 512;
    private const int MoneyPrecision = 28;
    private const int MoneyScale = 8;

    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProviderBudget>(budget =>
        {
            budget.ToTable("provider_budgets", table => table.HasCheckConstraint("ck_provider_budgets_used", "used_requests >= 0 AND used_requests <= request_limit"));
            budget.HasKey(b => new { b.Provider, b.Scope });
            budget.Property(b => b.Provider).HasMaxLength(ProviderMaxLength);
            budget.Property(b => b.Scope).HasMaxLength(ScopeMaxLength);
        });

        modelBuilder.Entity<ProviderRequestLogEntry>(log =>
        {
            log.ToTable("provider_request_log");
            log.Property(l => l.Id).UseIdentityAlwaysColumn();
            log.Property(l => l.Provider).HasMaxLength(ProviderMaxLength);
            log.Property(l => l.Scope).HasMaxLength(ScopeMaxLength);
            log.Property(l => l.Endpoint).HasMaxLength(EndpointMaxLength);
            log.Property(l => l.Outcome).HasMaxLength(OutcomeMaxLength);
            log.HasIndex(l => new { l.Provider, l.Scope, l.At });
        });

        modelBuilder.Entity<ProviderStateRow>(state =>
        {
            state.ToTable("provider_states");
            state.HasKey(s => new { s.Provider, s.Scope });
            state.Property(s => s.Provider).HasMaxLength(ProviderMaxLength);
            state.Property(s => s.Scope).HasMaxLength(ScopeMaxLength);
            state.Property(s => s.Status).HasMaxLength(StatusMaxLength);
            state.Property(s => s.Reason).HasMaxLength(ReasonMaxLength);
        });

        modelBuilder.Entity<BarCoverage>(coverage =>
        {
            coverage.ToTable("bar_coverage", table => table.HasCheckConstraint("ck_bar_coverage_range", "covered_from < covered_to"));
            coverage.HasKey(c => new { c.InstrumentId, c.Feed, c.Interval, c.CoveredFrom });
            coverage.Property(c => c.Feed).HasMaxLength(FeedMaxLength);
            coverage.Property(c => c.Interval).HasMaxLength(IntervalMaxLength);
            coverage.HasOne<Instrument>().WithMany().HasForeignKey(c => c.InstrumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BackfillRun>(run =>
        {
            run.ToTable("backfill_runs");
            run.Property(r => r.Id).ValueGeneratedNever();
            run.Property(r => r.Provider).HasMaxLength(ProviderMaxLength);
            run.Property(r => r.Symbols).HasMaxLength(SymbolsMaxLength);
            run.Property(r => r.Interval).HasMaxLength(IntervalMaxLength);
            run.Property(r => r.Status).HasMaxLength(StatusMaxLength);
            run.Property(r => r.Detail).HasMaxLength(DetailMaxLength);
            run.HasIndex(r => r.StartedAt);
        });

        modelBuilder.Entity<UserBackfillRequest>(request =>
        {
            request.ToTable("user_backfill_requests", table =>
            {
                table.HasCheckConstraint("ck_user_backfill_requests_reserved", "reserved_requests > 0");
                table.HasCheckConstraint("ck_user_backfill_requests_used", "used_requests IS NULL OR used_requests >= 0");
            });
            request.HasKey(r => r.CommandId);
            request.Property(r => r.CommandId).ValueGeneratedNever();
            // The window sums: one user's, and everyone's (which also finds the rows old enough to delete).
            request.HasIndex(r => new { r.UserId, r.RequestedAt });
            request.HasIndex(r => r.RequestedAt);
        });

        modelBuilder.Entity<PriceSample>(sample =>
        {
            sample.ToTable("price_samples");
            sample.HasKey(s => new { s.InstrumentId, s.Feed, s.SampledAt });
            sample.Property(s => s.Feed).HasMaxLength(FeedMaxLength);
            sample.Property(s => s.Price).HasPrecision(MoneyPrecision, MoneyScale);
            sample.HasOne<Instrument>().WithMany().HasForeignKey(s => s.InstrumentId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
