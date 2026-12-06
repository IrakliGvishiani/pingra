using System.Security.Cryptography;
using System.Text;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Domain.ApiKeys;

/// <summary>What a key may do. Stored by enum name; the API uses <see cref="ApiKeyScopes.Name"/>.</summary>
public enum ApiKeyScope
{
    MonitorsRead,
    MonitorsWrite,
    ResultsRead,
    IncidentsRead,
}

public static class ApiKeyScopes
{
    private static readonly Dictionary<string, ApiKeyScope> _byName = Enum.GetValues<ApiKeyScope>().ToDictionary(Name, StringComparer.Ordinal);

    public static IReadOnlyList<string> All { get; } = Enum.GetValues<ApiKeyScope>().Select(Name).ToArray();

    public static string Name(ApiKeyScope scope) => scope switch
    {
        ApiKeyScope.MonitorsRead => "monitors:read",
        ApiKeyScope.MonitorsWrite => "monitors:write",
        ApiKeyScope.ResultsRead => "results:read",
        ApiKeyScope.IncidentsRead => "incidents:read",
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };

    /// <summary>At least one known name; duplicates collapse, the result is in enum order.</summary>
    public static IReadOnlyList<ApiKeyScope> Parse(IReadOnlyList<string>? values, string field, List<FieldError> errors)
    {
        if (values is null || values.Count == 0)
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "Choose at least one scope."));
            return [];
        }

        if (values.Any(v => v is null || !_byName.ContainsKey(v)))
        {
            errors.Add(new FieldError(field, ErrorCodes.InvalidValue, $"Known scopes: {string.Join(", ", All)}."));
            return [];
        }

        return values.Select(v => _byName[v]).Distinct().Order().ToArray();
    }
}

public enum ApiKeyVerdict
{
    Valid,
    WrongSecret,
    Revoked,
    Expired,
}

/// <summary>
/// A key as the client sends it: <c>pgr_&lt;id&gt;_&lt;secret&gt;</c>, both lower-case hex. The id (8 random bytes) is not secret and
/// finds the row; the secret (32 random bytes) is only ever compared through its hash. <see cref="ToString"/> never shows the
/// secret, so a key that ends up in a log or an exception message is harmless.
/// </summary>
public sealed class ApiKeyToken
{
    public const string Scheme = "pgr_";
    public const int IdBytes = 8;
    public const int SecretBytes = 32;
    public const int Length = 4 + (IdBytes * 2) + 1 + (SecretBytes * 2);

    private readonly string _secret;

    private ApiKeyToken(string id, string secret)
    {
        Prefix = Scheme + id;
        _secret = secret;
    }

    /// <summary>The non-secret part that identifies the key, for example <c>pgr_1a2b3c4d5e6f7a8b</c>.</summary>
    public string Prefix { get; }

    public static ApiKeyToken FromRandom(ReadOnlySpan<byte> id, ReadOnlySpan<byte> secret)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(id.Length, IdBytes, nameof(id));
        ArgumentOutOfRangeException.ThrowIfNotEqual(secret.Length, SecretBytes, nameof(secret));
        return new ApiKeyToken(Convert.ToHexStringLower(id), Convert.ToHexStringLower(secret));
    }

    /// <summary>Strict: exactly the format that <see cref="FromRandom"/> produces.</summary>
    public static bool TryParse(string? value, out ApiKeyToken? token)
    {
        token = null;
        if (value is null || value.Length != Length || !value.StartsWith(Scheme, StringComparison.Ordinal)
            || value[Scheme.Length + (IdBytes * 2)] != '_')
        {
            return false;
        }

        var id = value.Substring(Scheme.Length, IdBytes * 2);
        var secret = value[^(SecretBytes * 2)..];
        if (!IsLowerHex(id) || !IsLowerHex(secret))
        {
            return false;
        }

        token = new ApiKeyToken(id, secret);
        return true;
    }

    /// <summary>The whole key. Only for the one answer that creates it, and for hashing.</summary>
    public string Reveal() => $"{Prefix}_{_secret}";

    /// <summary>
    /// SHA-256 of the whole key. The key carries 256 random bits, so nobody can guess it from the hash; a slow password hash
    /// would only add cost to every request (ADR 0018).
    /// </summary>
    public byte[] Hash() => SHA256.HashData(Encoding.ASCII.GetBytes(Reveal()));

    /// <summary>Constant-time comparison with the stored hash.</summary>
    public bool Matches(byte[] storedHash) => CryptographicOperations.FixedTimeEquals(Hash(), storedHash);

    public override string ToString() => $"{Prefix}_***";

    private static bool IsLowerHex(string value) => value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}

/// <summary>
/// A key of an organization for programs. It stores only its prefix and the hash of the whole key. It acts with its scopes and
/// never as a member: it cannot do anything that the role matrix gives to people only (docs/role-matrix.md, ADR 0018).
/// </summary>
public sealed class ApiKey : ITenantEntity
{
    public const int NameMaxLength = 60;

    /// <summary>Last use is written at most this often, so that a busy key does not write on every request.</summary>
    public static readonly TimeSpan LastUseResolution = TimeSpan.FromMinutes(5);

    private ApiKeyScope[] _scopes = [];

    private ApiKey()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Prefix { get; private set; } = string.Empty;

    public byte[] KeyHash { get; private set; } = [];

    public IReadOnlyList<ApiKeyScope> Scopes => _scopes;

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    public DateTimeOffset? LastUsedAt { get; private set; }

    public DateTimeOffset? LastRejectedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public static ApiKey Issue(
        string? name, IReadOnlyList<string>? scopes, DateTimeOffset? expiresAt, Guid createdBy, ApiKeyToken token, DateTimeOffset now)
    {
        var errors = new List<FieldError>();
        var parsedName = FieldRules.Text(name, "name", NameMaxLength, errors);
        var parsedScopes = ApiKeyScopes.Parse(scopes, "scopes", errors);
        if (expiresAt is { } expiry && expiry <= now)
        {
            errors.Add(new FieldError("expiresAt", ErrorCodes.OutOfRange, "The expiry must be in the future."));
        }

        FieldRules.ThrowIfAny(errors);
        return new ApiKey
        {
            Id = Guid.CreateVersion7(now),
            Name = parsedName,
            Prefix = token.Prefix,
            KeyHash = token.Hash(),
            _scopes = [.. parsedScopes],
            CreatedBy = createdBy,
            CreatedAt = now,
            ExpiresAt = expiresAt,
        };
    }

    /// <summary>Revoking twice keeps the first time.</summary>
    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;

    /// <summary>The secret is checked first, so somebody without it learns nothing about the state of the key.</summary>
    public ApiKeyVerdict Verify(ApiKeyToken token, DateTimeOffset now) =>
        !token.Matches(KeyHash) ? ApiKeyVerdict.WrongSecret
        : RevokedAt is not null ? ApiKeyVerdict.Revoked
        : ExpiresAt <= now ? ApiKeyVerdict.Expired
        : ApiKeyVerdict.Valid;

    /// <summary>True when the time was written and has to be saved.</summary>
    public bool RecordUse(DateTimeOffset now)
    {
        if (LastUsedAt is { } last && now - last < LastUseResolution)
        {
            return false;
        }

        LastUsedAt = now;
        return true;
    }

    /// <summary>True when a rejected use is worth an audit entry (at most once per resolution, so a loop cannot flood the log).</summary>
    public bool NoteRejectedUse(DateTimeOffset now)
    {
        if (LastRejectedAt is { } last && now - last < LastUseResolution)
        {
            return false;
        }

        LastRejectedAt = now;
        return true;
    }

    public bool Allows(ApiKeyScope scope) => _scopes.Contains(scope);

    public bool CanPerform(OrganizationAction action) => ApiKeyPermissions.CanPerform(_scopes, action);
}

/// <summary>What a key may change. Which endpoints it may call at all is an allow-list in the API (docs/role-matrix.md).</summary>
public static class ApiKeyPermissions
{
    /// <summary>The only change a key may make is to monitors, and only with the write scope.</summary>
    public static bool CanPerform(IReadOnlyCollection<ApiKeyScope> scopes, OrganizationAction action) =>
        action == OrganizationAction.ManageMonitors && scopes.Contains(ApiKeyScope.MonitorsWrite);
}
