using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Pingra.Application.Common;
using Pingra.Application.Organizations;

namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// Used only by the dotnet-ef tool. "migrations add" needs no database; "database update"
/// reads the connection string from the Database__ConnectionString environment variable
/// (or pass --connection on the command line).
/// </summary>
public sealed class PingraDbContextFactory : IDesignTimeDbContextFactory<PingraDbContext>
{
    private const string DefaultDesignTimeConnection = "Host=127.0.0.1;Port=5433;Database=pingra;Username=pingra";

    public PingraDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("Database__ConnectionString");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = DefaultDesignTimeConnection;
        }

        var builder = new DbContextOptionsBuilder<PingraDbContext>();
        builder.UsePingraPostgres(connectionString);
        return new PingraDbContext(builder.Options, new CurrentTenant(), new AnonymousUser(), new PresentedInvitation());
    }
}
