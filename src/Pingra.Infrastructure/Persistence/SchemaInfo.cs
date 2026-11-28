namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// Bootstrap table that makes the initial schema valid and non-empty. Holds technical
/// key/value facts about the schema itself (for example which phase created it).
/// </summary>
public sealed class SchemaInfo
{
    public Guid Id { get; set; }

    public required string Key { get; set; }

    public required string Value { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
