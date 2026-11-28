using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// Generates time-ordered UUIDv7 keys on the client (RFC 9562) for better B-tree index
/// locality than random UUIDv4.
/// </summary>
public sealed class UuidV7ValueGenerator : ValueGenerator<Guid>
{
    public override bool GeneratesTemporaryValues => false;

    public override Guid Next(EntityEntry entry) => NewId();

    /// <summary>Creates a new UUIDv7 using the current UTC time.</summary>
    public static Guid NewId() => Guid.CreateVersion7();

    /// <summary>Creates a new UUIDv7 for the given timestamp (useful for deterministic tests and seeding).</summary>
    public static Guid NewId(DateTimeOffset timestamp) => Guid.CreateVersion7(timestamp);
}
