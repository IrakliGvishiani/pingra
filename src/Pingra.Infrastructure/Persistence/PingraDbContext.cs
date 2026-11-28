using Microsoft.EntityFrameworkCore;

namespace Pingra.Infrastructure.Persistence;

public sealed class PingraDbContext(DbContextOptions<PingraDbContext> options) : DbContext(options)
{
    public DbSet<SchemaInfo> SchemaInfo => Set<SchemaInfo>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // All instants are stored as timestamptz (UTC). DateTimeOffset is the preferred CLR type.
        configurationBuilder.Properties<DateTimeOffset>().HaveColumnType("timestamp with time zone");
        configurationBuilder.Properties<DateTime>().HaveColumnType("timestamp with time zone");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PingraDbContext).Assembly);

        // Every single-column Guid primary key gets a client-side UUIDv7.
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var key = entityType.FindPrimaryKey();
            if (key is { Properties: [var property] } && property.ClrType == typeof(Guid))
            {
                modelBuilder.Entity(entityType.ClrType)
                    .Property(property.Name)
                    .ValueGeneratedOnAdd()
                    .HasValueGenerator<UuidV7ValueGenerator>();
            }
        }
    }
}
