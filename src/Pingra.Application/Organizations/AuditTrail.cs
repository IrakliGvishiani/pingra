using Pingra.Application.Common;
using Pingra.Domain.Auditing;

namespace Pingra.Application.Organizations;

public interface IAuditLog
{
    void Add(AuditLogEntry entry);
}

/// <summary>Records what the caller did. Saved together with the change itself.</summary>
public sealed class AuditTrail(IAuditLog log, ICurrentUser currentUser, TimeProvider timeProvider)
{
    public void Record(string action, string entity, Guid entityId, string? details = null) =>
        log.Add(AuditLogEntry.Create(currentUser.RequireId(), action, entity, entityId, details, timeProvider.GetUtcNow()));
}
