using Pingra.Domain.ApiKeys;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Common;

/// <summary>The API key that authenticated this request, or null when a person (or nobody) did.</summary>
public interface ICurrentApiKey
{
    ApiKeyCaller? Caller { get; }
}

/// <summary>A verified key: it acts in exactly one organization and only with its scopes.</summary>
public sealed record ApiKeyCaller(Guid Id, Guid OrganizationId, IReadOnlyList<ApiKeyScope> Scopes)
{
    public bool Allows(ApiKeyScope scope) => Scopes.Contains(scope);

    public bool CanPerform(OrganizationAction action) => ApiKeyPermissions.CanPerform([.. Scopes], action);
}
