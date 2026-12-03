using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Terminal.Modules.PaperTrading.Data;

public sealed class PaperDb(DbContextOptions<PaperDb> options) : DbContext(options)
{
    public const string Schema = "paper";
    private const string MigrationsHistoryTable = "__ef_migrations_history";
    private const int MoneyPrecision = 28;
    private const int MoneyScale = 8;
    private const int CodeLength = 32;
    private const int CurrencyLength = 3;
    private const int HashLength = 64;
    private const int TraceParentLength = 55;

    internal DbSet<PaperAccount> Accounts => Set<PaperAccount>();
    internal DbSet<CashBalance> CashBalances => Set<CashBalance>();
    internal DbSet<Position> Positions => Set<Position>();
    internal DbSet<PaperOrder> Orders => Set<PaperOrder>();
    internal DbSet<Fill> Fills => Set<Fill>();
    internal DbSet<LedgerEntry> Ledger => Set<LedgerEntry>();
    internal DbSet<IdempotencyRequest> IdempotencyRequests => Set<IdempotencyRequest>();
    internal DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    internal DbSet<InboxEntry> Inbox => Set<InboxEntry>();
    internal DbSet<JobWatermark> JobWatermarks => Set<JobWatermark>();

    internal static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(MoneyPrecision, MoneyScale);
        configurationBuilder.Properties<string>().HaveMaxLength(CodeLength);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<PaperAccount>(account =>
        {
            account.ToTable("paper_accounts");
            account.Property(a => a.Id).ValueGeneratedNever();
            account.HasIndex(a => a.UserId).IsUnique();
        });
        modelBuilder.Entity<CashBalance>(ConfigureBalance);
        modelBuilder.Entity<Position>(ConfigurePosition);
        modelBuilder.Entity<PaperOrder>(ConfigureOrder);
        modelBuilder.Entity<Fill>(ConfigureFill);
        modelBuilder.Entity<LedgerEntry>(ConfigureLedger);
        modelBuilder.Entity<IdempotencyRequest>(ConfigureIdempotency);
        modelBuilder.Entity<OutboxMessage>(ConfigureOutbox);
        modelBuilder.Entity<InboxEntry>(inbox =>
        {
            inbox.ToTable("inbox");
            inbox.HasKey(i => new { i.Consumer, i.EventId });
            inbox.Property(i => i.Consumer).HasMaxLength(HashLength);
            // Retention deletes by processed_at every minute; without this every run would scan the table.
            inbox.HasIndex(i => i.ProcessedAt);
        });
        modelBuilder.Entity<JobWatermark>(watermark =>
        {
            watermark.ToTable("job_watermarks");
            watermark.HasKey(w => w.Name);
        });
    }

    private static void ConfigureBalance(EntityTypeBuilder<CashBalance> balance)
    {
        balance.ToTable("cash_balances", table =>
        {
            table.HasCheckConstraint("ck_cash_balances_reserved", "reserved >= 0");
            table.HasCheckConstraint("ck_cash_balances_available", "balance - reserved >= 0");
        });
        balance.HasKey(b => new { b.AccountId, b.Currency });
        balance.Property(b => b.Currency).HasMaxLength(CurrencyLength);
        balance.Property(b => b.Version).IsConcurrencyToken();
    }

    private static void ConfigurePosition(EntityTypeBuilder<Position> position)
    {
        position.ToTable("positions", table =>
        {
            table.HasCheckConstraint("ck_positions_quantity", "quantity >= 0");
            table.HasCheckConstraint("ck_positions_reserved", "reserved_quantity >= 0");
            table.HasCheckConstraint("ck_positions_available", "quantity - reserved_quantity >= 0");
        });
        position.HasKey(p => new { p.AccountId, p.InstrumentId });
        position.Property(p => p.Currency).HasMaxLength(CurrencyLength);
        position.Property(p => p.Version).IsConcurrencyToken();
    }

    private static void ConfigureOrder(EntityTypeBuilder<PaperOrder> order)
    {
        order.ToTable("orders", table =>
        {
            table.HasCheckConstraint("ck_orders_filled", "filled_quantity <= quantity");
            table.HasCheckConstraint("ck_orders_reserved", "reserved_amount >= 0");
        });
        order.Property(o => o.Id).ValueGeneratedNever();
        order.Property(o => o.Currency).HasMaxLength(CurrencyLength);
        order.Property(o => o.Version).IsConcurrencyToken();
        order.Ignore(o => o.Remaining);
        order.HasIndex(o => new { o.AccountId, o.Status });
        order.HasIndex(o => new { o.AccountId, o.CreatedAt });
        order.HasIndex(o => new { o.InstrumentId, o.Status }).HasFilter(OrderStatuses.OpenPredicate);
        order.HasIndex(o => o.ExpiresAt).HasFilter(OrderStatuses.OpenPredicate);
        // Reconciliation finds the accounts that changed since its last run by these two timestamps.
        order.HasIndex(o => o.UpdatedAt);
    }

    private static void ConfigureFill(EntityTypeBuilder<Fill> fill)
    {
        fill.ToTable("fills");
        fill.Property(f => f.Id).ValueGeneratedNever();
        fill.HasIndex(f => f.ExecutionId).IsUnique();
        fill.HasIndex(f => new { f.AccountId, f.OccurredAt });
        fill.HasIndex(f => f.OrderId);
        fill.HasIndex(f => f.QuoteEventId);
    }

    private static void ConfigureLedger(EntityTypeBuilder<LedgerEntry> ledger)
    {
        ledger.ToTable("ledger_entries");
        ledger.Property(l => l.Id).ValueGeneratedNever();
        ledger.Property(l => l.Currency).HasMaxLength(CurrencyLength);
        ledger.HasIndex(l => new { l.AccountId, l.Currency });
        ledger.HasIndex(l => l.OrderId);
        ledger.HasIndex(l => l.CreatedAt);
    }

    private static void ConfigureIdempotency(EntityTypeBuilder<IdempotencyRequest> request)
    {
        request.ToTable("idempotency_requests");
        request.HasKey(r => new { r.AccountId, r.Operation, r.IdempotencyKey });
        request.Property(r => r.RequestHash).HasMaxLength(HashLength);
        request.Property(r => r.ResponseBody).HasColumnType("jsonb").Metadata.SetMaxLength(null);
        request.HasIndex(r => r.CreatedAt);
    }

    private static void ConfigureOutbox(EntityTypeBuilder<OutboxMessage> outbox)
    {
        outbox.ToTable("outbox");
        outbox.Property(o => o.Id).ValueGeneratedNever();
        outbox.Property(o => o.Payload).HasColumnType("jsonb").Metadata.SetMaxLength(null);
        outbox.Property(o => o.TraceParent).HasMaxLength(TraceParentLength);
        outbox.HasIndex(o => o.CreatedAt).HasFilter("published_at IS NULL");
        // Retention deletes published rows by published_at; the unpublished ones never match, so they stay out of it.
        outbox.HasIndex(o => o.PublishedAt).HasFilter("published_at IS NOT NULL");
    }
}

internal sealed class PaperDbDesignTimeFactory : IDesignTimeDbContextFactory<PaperDb>
{
    // Migrations are generated offline; this connection string is never opened.
    private const string OfflineConnectionString = "Host=localhost;Database=design_time";

    public PaperDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PaperDb>()
            .UseNpgsql(OfflineConnectionString, PaperDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention()
            .Options);
}
