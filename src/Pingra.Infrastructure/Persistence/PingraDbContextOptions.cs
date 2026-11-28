using Microsoft.EntityFrameworkCore;

namespace Pingra.Infrastructure.Persistence;

public static class PingraDbContextOptions
{
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    /// <summary>Shared provider configuration used at runtime, design time and in tests.</summary>
    public static DbContextOptionsBuilder UsePingraPostgres(this DbContextOptionsBuilder builder, string connectionString) =>
        builder
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsAssembly(typeof(PingraDbContext).Assembly.FullName)
                .MigrationsHistoryTable(MigrationsHistoryTable))
            .UseSnakeCaseNamingConvention();
}
