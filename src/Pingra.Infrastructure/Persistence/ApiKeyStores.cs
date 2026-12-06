using Microsoft.EntityFrameworkCore;
using Pingra.Infrastructure.Persistence.RowSecurity;
using Pingra.Application.ApiKeys;
using Pingra.Domain.ApiKeys;

namespace Pingra.Infrastructure.Persistence;

internal sealed class ApiKeyStore(PingraDbContext db) : IApiKeys
{
    public void Add(ApiKey key) => db.ApiKeys.Add(key);

    public Task<ApiKey?> FindAsync(Guid id, CancellationToken ct) => db.ApiKeys.SingleOrDefaultAsync(k => k.Id == id, ct);

    public Task<int> CountActiveAsync(CancellationToken ct) => db.ApiKeys.CountAsync(k => k.RevokedAt == null, ct);

    public async Task<IReadOnlyList<ApiKey>> ListAsync(CancellationToken ct) =>
        await db.ApiKeys.AsNoTracking().OrderByDescending(k => k.CreatedAt).ThenByDescending(k => k.Id).ToListAsync(ct);
}

/// <summary>
/// The one lookup of a key before its organization is known: by the unique, non-secret prefix and nothing else (ADR 0018).
/// An architecture test checks that this is the only filter bypass in this file.
/// </summary>
internal sealed class ApiKeyDirectory(PingraDbContext db, SystemAccess system) : IApiKeyDirectory
{
    public async Task<ApiKey?> FindByPrefixAsync(string prefix, CancellationToken ct)
    {
        using (system.Open())
        {
            return await db.ApiKeys.IgnoreQueryFilters().SingleOrDefaultAsync(k => k.Prefix == prefix, ct);
        }
    }
}

/// <summary>Inside the tenant of a verified key: the organization filter applies.</summary>
internal sealed class ApiRequestLimit(PingraDbContext db) : IApiRequestLimit
{
    public Task<int> PerMinuteAsync(CancellationToken ct) =>
        db.Organizations.Join(db.Plans, o => o.PlanId, p => p.Id, (_, p) => p.ApiRequestsPerMinute).SingleAsync(ct);
}
