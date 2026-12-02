using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Terminal.Modules.Identity;

public sealed class IdentityDb(DbContextOptions<IdentityDb> options)
    : IdentityUserContext<TerminalUser, Guid>(options)
{
    public const string Schema = "identity";
    private const string MigrationsHistoryTable = "__ef_migrations_history";

    internal static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(Schema);
        builder.Entity<TerminalUser>().ToTable("users");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens");
    }
}

internal sealed class IdentityDbDesignTimeFactory : IDesignTimeDbContextFactory<IdentityDb>
{
    // Migrations are generated offline; this connection string is never opened.
    private const string OfflineConnectionString = "Host=localhost;Database=design_time";

    public IdentityDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<IdentityDb>()
            .UseNpgsql(OfflineConnectionString, IdentityDb.ConfigureNpgsql)
            .UseSnakeCaseNamingConvention()
            .Options);
}
