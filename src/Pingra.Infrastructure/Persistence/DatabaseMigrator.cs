using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pingra.Application.Common;
using Pingra.Application.Organizations;

namespace Pingra.Infrastructure.Persistence;

public static class DatabaseMigrator
{
    /// <summary>
    /// Applies pending EF Core migrations as the owner of the tables (Database:MigrationConnectionString, ADR 0020). Hosts call
    /// this only when Database:ApplyMigrationsOnStartup is set.
    /// </summary>
    public static async Task MigratePingraDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var options = services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        var builder = new DbContextOptionsBuilder<PingraDbContext>();
        builder.UsePingraPostgres(string.IsNullOrWhiteSpace(options.MigrationConnectionString) ? options.ConnectionString : options.MigrationConnectionString)
            .UseLoggerFactory(services.GetRequiredService<ILoggerFactory>());
        await using var db = new PingraDbContext(builder.Options, new CurrentTenant(), new AnonymousUser(), new PresentedInvitation());
        await db.Database.MigrateAsync(cancellationToken);
    }
}
