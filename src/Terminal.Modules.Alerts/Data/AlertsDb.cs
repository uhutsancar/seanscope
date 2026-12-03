using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Terminal.Modules.Alerts.Data;

public sealed class AlertsDb(DbContextOptions<AlertsDb> options) : DbContext(options)
{
    public const string Schema = "alerts";
    private const string MigrationsHistoryTable = "__ef_migrations_history";
    private const int PricePrecision = 28;
    private const int PriceScale = 8;
    private const int CodeLength = 32;
    private const int ConsumerLength = 64;

    internal DbSet<PriceAlert> Alerts => Set<PriceAlert>();
    internal DbSet<AlertEvent> Events => Set<AlertEvent>();
    internal DbSet<AlertOutboxMessage> Outbox => Set<AlertOutboxMessage>();
    internal DbSet<AlertInboxEntry> Inbox => Set<AlertInboxEntry>();

    internal static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(PricePrecision, PriceScale);
        configurationBuilder.Properties<string>().HaveMaxLength(CodeLength);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<PriceAlert>(alert =>
        {
            alert.ToTable("price_alerts", table =>
            {
                table.HasCheckConstraint("ck_price_alerts_threshold", "threshold > 0");
                table.HasCheckConstraint("ck_price_alerts_cooldown", "cooldown_seconds >= 0");
            });
            alert.Property(a => a.Id).ValueGeneratedNever();
            alert.Property(a => a.Version).IsConcurrencyToken();
            alert.HasIndex(a => new { a.UserId, a.CreatedAt });
            alert.HasIndex(a => a.UpdatedAt);
        });
        modelBuilder.Entity<AlertEvent>(alertEvent =>
        {
            alertEvent.ToTable("alert_events");
            alertEvent.Property(e => e.Id).ValueGeneratedNever();
            alertEvent.HasIndex(e => new { e.AlertId, e.TriggerEventId }).IsUnique();
            // The retention job deletes by these timestamps; without the indexes every run would scan the table.
            alertEvent.HasIndex(e => e.TriggeredAt);
            alertEvent.HasOne<PriceAlert>().WithMany().HasForeignKey(e => e.AlertId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AlertOutboxMessage>(outbox =>
        {
            outbox.ToTable("outbox");
            outbox.Property(o => o.Id).ValueGeneratedNever();
            outbox.Property(o => o.Payload).HasColumnType("jsonb").Metadata.SetMaxLength(null);
            outbox.HasIndex(o => o.CreatedAt).HasFilter("published_at IS NULL");
            outbox.HasIndex(o => o.PublishedAt).HasFilter("published_at IS NOT NULL");
        });
        modelBuilder.Entity<AlertInboxEntry>(inbox =>
        {
            inbox.ToTable("inbox");
            inbox.HasKey(i => new { i.Consumer, i.EventId });
            inbox.Property(i => i.Consumer).HasMaxLength(ConsumerLength);
            inbox.HasIndex(i => i.ProcessedAt);
        });
    }
}

internal sealed class AlertsDbDesignTimeFactory : IDesignTimeDbContextFactory<AlertsDb>
{
    // Migrations are generated offline; this connection string is never opened.
    private const string OfflineConnectionString = "Host=localhost;Database=design_time";

    public AlertsDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AlertsDb>()
            .UseNpgsql(OfflineConnectionString, AlertsDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention()
            .Options);
}
