using Pingra.Domain.Common;

namespace Pingra.Domain.Auditing;

/// <summary>
/// Who did what in an organization. No foreign keys: entries outlive the rows they describe.
/// OrganizationId is assigned from the current tenant on save.
/// </summary>
public sealed class AuditLogEntry : ITenantEntity
{
    private AuditLogEntry()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public Guid? UserId { get; private set; }

    public Guid? ApiKeyId { get; private set; }

    public string Action { get; private set; } = string.Empty;

    public string Entity { get; private set; } = string.Empty;

    public string EntityId { get; private set; } = string.Empty;

    /// <summary>Optional short text. Never secrets or tokens.</summary>
    public string? Details { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static AuditLogEntry Create(AuditActor actor, string action, string entity, Guid entityId, string? details, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        UserId = actor.UserId,
        ApiKeyId = actor.ApiKeyId,
        Action = action,
        Entity = entity,
        EntityId = entityId.ToString(),
        Details = details,
        CreatedAt = now,
    };
}

/// <summary>Who acted: a member, or an API key of the organization.</summary>
public readonly record struct AuditActor
{
    public Guid? UserId { get; private init; }

    public Guid? ApiKeyId { get; private init; }

    public static AuditActor User(Guid userId) => new() { UserId = NonEmpty(userId) };

    public static AuditActor ApiKey(Guid apiKeyId) => new() { ApiKeyId = NonEmpty(apiKeyId) };

    private static Guid NonEmpty(Guid id)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        return id;
    }
}
