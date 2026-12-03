using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Terminal.Modules.MarketRead;

public sealed class MarketReadDb(DbContextOptions<MarketReadDb> options) : DbContext(options)
{
    public const string Schema = "market";
    private const string MigrationsHistoryTable = "__ef_migrations_history";
    private const int CodeMaxLength = 32;
    private const int SymbolMaxLength = 16;
    private const int MarketMaxLength = 8;
    private const int NameMaxLength = 128;
    private const int CurrencyLength = 3;
    private const int ProviderMaxLength = 32;
    private const int FeedMaxLength = 32;
    private const int IntervalMaxLength = 4;
    private const int SourceMaxLength = 16;
    private const int MoneyPrecision = 28;
    private const int MoneyScale = 8;

    internal DbSet<Instrument> Instruments => Set<Instrument>();
    internal DbSet<ProviderSymbol> ProviderSymbols => Set<ProviderSymbol>();
    internal DbSet<TickSizeRule> TickSizeRules => Set<TickSizeRule>();
    internal DbSet<Bar> Bars => Set<Bar>();
    internal DbSet<ProviderBudget> ProviderBudgets => Set<ProviderBudget>();
    internal DbSet<ProviderStateRow> ProviderStates => Set<ProviderStateRow>();
    internal DbSet<BarCoverage> BarCoverage => Set<BarCoverage>();
    internal DbSet<BackfillRun> BackfillRuns => Set<BackfillRun>();
    internal DbSet<UserBackfillRequest> UserBackfillRequests => Set<UserBackfillRequest>();
    internal DbSet<PriceSample> PriceSamples => Set<PriceSample>();

    internal static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Instrument>(instrument =>
        {
            instrument.ToTable("instruments");
            instrument.Property(i => i.Id).ValueGeneratedNever();
            instrument.Property(i => i.Code).HasMaxLength(CodeMaxLength);
            instrument.Property(i => i.Symbol).HasMaxLength(SymbolMaxLength);
            instrument.Property(i => i.Market).HasMaxLength(MarketMaxLength);
            instrument.Property(i => i.Name).HasMaxLength(NameMaxLength);
            instrument.Property(i => i.Currency).HasMaxLength(CurrencyLength).IsFixedLength();
            instrument.Property(i => i.ReferencePrice).HasPrecision(MoneyPrecision, MoneyScale);
            instrument.HasIndex(i => i.Code).IsUnique();
            instrument.HasIndex(i => new { i.Market, i.Symbol }).IsUnique();
        });

        modelBuilder.Entity<ProviderSymbol>(symbol =>
        {
            symbol.ToTable("provider_symbols");
            symbol.HasKey(s => new { s.InstrumentId, s.Provider });
            symbol.Property(s => s.Provider).HasMaxLength(ProviderMaxLength);
            symbol.Property(s => s.Symbol).HasMaxLength(SymbolMaxLength);
            symbol.HasIndex(s => new { s.Provider, s.Symbol }).IsUnique();
            symbol.HasOne<Instrument>().WithMany().HasForeignKey(s => s.InstrumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TickSizeRule>(rule =>
        {
            rule.ToTable("tick_size_rules");
            rule.HasKey(r => new { r.Market, r.PriceFrom });
            rule.Property(r => r.Market).HasMaxLength(MarketMaxLength);
            rule.Property(r => r.PriceFrom).HasPrecision(MoneyPrecision, MoneyScale);
            rule.Property(r => r.PriceTo).HasPrecision(MoneyPrecision, MoneyScale);
            rule.Property(r => r.Tick).HasPrecision(MoneyPrecision, MoneyScale);
        });

        ConfigureBars(modelBuilder);
        ProviderTables.Configure(modelBuilder);
    }

    // The primary key (instrument_id, feed, interval, bucket_start) is the history index: Postgres scans it backwards
    // for "newest first" pages, so no second DESC index is kept.
    private static void ConfigureBars(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Bar>(bar =>
        {
            bar.ToTable("bars");
            bar.HasKey(b => new { b.InstrumentId, b.Feed, b.Interval, b.BucketStart });
            bar.Property(b => b.Feed).HasMaxLength(FeedMaxLength);
            bar.Property(b => b.Interval).HasMaxLength(IntervalMaxLength);
            bar.Property(b => b.Source).HasMaxLength(SourceMaxLength);
            foreach (var money in new[] { nameof(Bar.Open), nameof(Bar.High), nameof(Bar.Low), nameof(Bar.Close), nameof(Bar.Volume) })
            {
                bar.Property(money).HasPrecision(MoneyPrecision, MoneyScale);
            }

            bar.HasOne<Instrument>().WithMany().HasForeignKey(b => b.InstrumentId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class MarketReadDbDesignTimeFactory : IDesignTimeDbContextFactory<MarketReadDb>
{
    // Migrations are generated offline; this connection string is never opened.
    private const string OfflineConnectionString = "Host=localhost;Database=design_time";

    public MarketReadDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<MarketReadDb>()
            .UseNpgsql(OfflineConnectionString, MarketReadDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention()
            .Options);
}
