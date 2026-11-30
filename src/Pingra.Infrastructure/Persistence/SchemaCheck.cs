using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pingra.Application.Common;
using Pingra.Application.Organizations;

namespace Pingra.Infrastructure.Persistence;

/// <summary>For hosts that use the schema and do not create it.</summary>
public interface ISchemaCheck
{
    /// <summary>False as long as a migration of this version is missing. Throws when the database cannot be reached.</summary>
    Task<bool> IsUpToDateAsync(CancellationToken ct);
}

/// <summary>
/// A context of its own: a missing history table and an unreachable database are expected here, and EF would log an
/// error for every look.
/// </summary>
internal sealed class SchemaCheck(IOptions<DatabaseOptions> options, ILoggerFactory loggers) : ISchemaCheck
{
    public async Task<bool> IsUpToDateAsync(CancellationToken ct)
    {
        var builder = new DbContextOptionsBuilder<PingraDbContext>();
        builder
            .UsePingraPostgres(options.Value.ConnectionString)
            .UseLoggerFactory(loggers)
            .ConfigureWarnings(events => events.Ignore(RelationalEventId.CommandError, RelationalEventId.ConnectionError));
        await using var db = new PingraDbContext(builder.Options, new CurrentTenant(), new AnonymousUser(), new PresentedInvitation());
        return !(await db.Database.GetPendingMigrationsAsync(ct)).Any();
    }
}
