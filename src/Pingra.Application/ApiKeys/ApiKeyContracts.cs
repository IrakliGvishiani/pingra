using Pingra.Domain.ApiKeys;
using Pingra.Domain.Common;

namespace Pingra.Application.ApiKeys;

/// <summary>Keys of the current organization (tenant filters apply).</summary>
public interface IApiKeys
{
    void Add(ApiKey key);

    Task<ApiKey?> FindAsync(Guid id, CancellationToken ct);

    /// <summary>Keys that are not revoked. They count against the plan.</summary>
    Task<int> CountActiveAsync(CancellationToken ct);

    /// <summary>Newest first, revoked ones included.</summary>
    Task<IReadOnlyList<ApiKey>> ListAsync(CancellationToken ct);
}

/// <summary>
/// Finds a key by its prefix across organizations. Only authentication uses it: before the key is verified there is no tenant.
/// </summary>
public interface IApiKeyDirectory
{
    Task<ApiKey?> FindByPrefixAsync(string prefix, CancellationToken ct);
}

/// <summary>The API request limit of the current organization's plan.</summary>
public interface IApiRequestLimit
{
    Task<int> PerMinuteAsync(CancellationToken ct);
}

/// <summary>Cryptographically strong random bytes.</summary>
public interface IRandomBytes
{
    void Fill(byte[] buffer);
}

public sealed record CreateApiKeyInput(string? Name, IReadOnlyList<string>? Scopes, DateTimeOffset? ExpiresAt);

public sealed record ApiKeyDto(
    Guid Id,
    string Name,
    string Prefix,
    IReadOnlyList<string> Scopes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt)
{
    public static ApiKeyDto From(ApiKey key) => new(
        key.Id, key.Name, key.Prefix, [.. key.Scopes.Select(ApiKeyScopes.Name)], key.CreatedAt, key.ExpiresAt, key.LastUsedAt, key.RevokedAt);
}

/// <summary>The only answer that contains the whole key.</summary>
public sealed record CreatedApiKeyDto(ApiKeyDto ApiKey, string Key);

internal static class ApiKeyErrors
{
    public static DomainException NotFound() => DomainException.NotFound(ErrorCodes.ApiKeyNotFound, "The API key does not exist.");
}
