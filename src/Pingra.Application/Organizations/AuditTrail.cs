using Pingra.Application.Common;
using Pingra.Domain.Auditing;

namespace Pingra.Application.Organizations;

public interface IAuditLog
{
    void Add(AuditLogEntry entry);
}

/// <summary>Records what the caller (a member or an API key) did. Saved together with the change itself.</summary>
public sealed class AuditTrail(IAuditLog log, ICurrentUser currentUser, ICurrentApiKey apiKey, TimeProvider timeProvider)
{
    public void Record(string action, string entity, Guid entityId, string? details = null) =>
        log.Add(AuditLogEntry.Create(Actor(), action, entity, entityId, details, timeProvider.GetUtcNow()));

    private AuditActor Actor() => apiKey.Caller is { } key ? AuditActor.ApiKey(key.Id) : AuditActor.User(currentUser.RequireId());
}
