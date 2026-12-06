using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.ApiKeys;
using Pingra.Domain.Auditing;

namespace Pingra.Application.ApiKeys;

/// <summary>
/// Verifies a presented key and selects its organization as the tenant. Null means refused; the caller answers the same for
/// every reason, so a client learns nothing about keys it does not hold.
/// </summary>
public sealed class AuthenticateApiKey(
    IApiKeyDirectory directory,
    IApiRequestLimit requestLimit,
    ICurrentTenant tenant,
    IAuditLog auditLog,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task<ApiKeyCaller?> ExecuteAsync(string presented, CancellationToken ct)
    {
        if (!ApiKeyToken.TryParse(presented, out var token) || await directory.FindByPrefixAsync(token!.Prefix, ct) is not { } key)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        var verdict = key.Verify(token, now);
        if (verdict == ApiKeyVerdict.WrongSecret)
        {
            return null;
        }

        // From here on the caller holds the real key: it acts in the key's organization, and only there.
        tenant.EnterAsSystem(key.OrganizationId);
        if (verdict != ApiKeyVerdict.Valid)
        {
            if (key.NoteRejectedUse(now))
            {
                var reason = verdict == ApiKeyVerdict.Revoked ? "revoked" : "expired";
                auditLog.Add(AuditLogEntry.Create(AuditActor.ApiKey(key.Id), "api_key.rejected", "api_key", key.Id, reason, now));
                await unitOfWork.SaveAsync(ct);
            }

            return null;
        }

        if (key.RecordUse(now))
        {
            await unitOfWork.SaveAsync(ct);
        }

        return new ApiKeyCaller(key.Id, key.OrganizationId, key.Scopes, await requestLimit.PerMinuteAsync(ct));
    }
}
