using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Terminal.Modules.Workspace;

public sealed class WorkspaceDb(DbContextOptions<WorkspaceDb> options) : DbContext(options)
{
    public const string Schema = "workspace";
    private const string MigrationsHistoryTable = "__ef_migrations_history";

    internal DbSet<UserWorkspace> Workspaces => Set<UserWorkspace>();
    internal DbSet<Watchlist> Watchlists => Set<Watchlist>();
    internal DbSet<WatchlistItem> WatchlistItems => Set<WatchlistItem>();

    internal static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<UserWorkspace>(workspace =>
        {
            workspace.ToTable("workspaces");
            workspace.Property(w => w.Id).ValueGeneratedNever();
            workspace.Property(w => w.Name).HasMaxLength(Limits.NameMaxLength);
            workspace.Property(w => w.Layout).HasColumnType("jsonb");
            workspace.HasIndex(w => w.UserId);
        });

        modelBuilder.Entity<Watchlist>(watchlist =>
        {
            watchlist.ToTable("watchlists");
            watchlist.Property(w => w.Id).ValueGeneratedNever();
            watchlist.Property(w => w.Name).HasMaxLength(Limits.NameMaxLength);
            watchlist.HasIndex(w => w.UserId);
            watchlist.HasMany(w => w.Items).WithOne().HasForeignKey(i => i.WatchlistId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WatchlistItem>(item =>
        {
            item.ToTable("watchlist_items");
            item.HasKey(i => new { i.WatchlistId, i.InstrumentId });
        });
    }
}

internal sealed class WorkspaceDbDesignTimeFactory : IDesignTimeDbContextFactory<WorkspaceDb>
{
    // Migrations are generated offline; this connection string is never opened.
    private const string OfflineConnectionString = "Host=localhost;Database=design_time";

    public WorkspaceDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<WorkspaceDb>()
            .UseNpgsql(OfflineConnectionString, WorkspaceDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention()
            .Options);
}
