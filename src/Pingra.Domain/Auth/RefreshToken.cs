namespace Pingra.Domain.Auth;

public enum RefreshDecision
{
    /// <summary>Unknown, expired or revoked. Nothing to do.</summary>
    Reject,

    /// <summary>Normal use: mark as used and issue the next token.</summary>
    Rotate,

    /// <summary>Two tabs raced: issue another token of the family, leave the used one untouched.</summary>
    RotateWithinGrace,

    /// <summary>A token was replayed: revoke the whole family.</summary>
    RevokeFamily,
}

/// <summary>One link in a chain (family) of rotating refresh tokens. Only the hash of the token is stored.</summary>
public sealed class RefreshToken
{
    public const int UserAgentMaxLength = 256;

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(14);
    public static readonly TimeSpan GraceWindow = TimeSpan.FromSeconds(10);

    private RefreshToken()
    {
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid FamilyId { get; private set; }

    /// <summary>The token this one was issued for; null for the first token of a family.</summary>
    public Guid? PreviousId { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the family started (the login). Limits the life of the whole family.</summary>
    public DateTimeOffset FamilyCreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    public Guid? ReplacedBy { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public string? Ip { get; private set; }

    public string? UserAgent { get; private set; }

    public static RefreshToken StartFamily(
        Guid userId, string tokenHash, DateTimeOffset now, TimeSpan absoluteLifetime, string? ip, string? userAgent) =>
        Create(userId, Guid.CreateVersion7(now), now, null, tokenHash, now, absoluteLifetime, ip, userAgent);

    /// <summary>Issues the next token of the family. The first successor is recorded in <see cref="ReplacedBy"/>.</summary>
    public RefreshToken IssueNext(string tokenHash, DateTimeOffset now, TimeSpan absoluteLifetime, string? ip, string? userAgent)
    {
        var next = Create(UserId, FamilyId, FamilyCreatedAt, Id, tokenHash, now, absoluteLifetime, ip, userAgent);
        UsedAt ??= now;
        ReplacedBy ??= next.Id;
        return next;
    }

    /// <summary>
    /// Decides what presenting this token means. <paramref name="successors"/> were issued for this token,
    /// <paramref name="siblings"/> for the same predecessor (there is more than one only after a tab race).
    /// </summary>
    public RefreshDecision Evaluate(
        IReadOnlyCollection<RefreshToken> successors, IReadOnlyCollection<RefreshToken> siblings, DateTimeOffset now, TimeSpan absoluteLifetime)
    {
        if (RevokedAt is not null || ExpiresAt <= now || FamilyCreatedAt + absoluteLifetime <= now)
        {
            return RefreshDecision.Reject;
        }

        if (UsedAt is { } usedAt)
        {
            // Grace is only for the immediately previous token: none of its successors has been used yet.
            return now - usedAt <= GraceWindow && successors.All(s => s.UsedAt is null)
                ? RefreshDecision.RotateWithinGrace
                : RefreshDecision.RevokeFamily;
        }

        // After a race the browser keeps one cookie. If two branches of the family both stay in use,
        // two parties hold tokens, so one of them was stolen during the grace window.
        return siblings.Any(s => s.UsedAt is { } used && now - used > GraceWindow)
            ? RefreshDecision.RevokeFamily
            : RefreshDecision.Rotate;
    }

    private static RefreshToken Create(
        Guid userId,
        Guid familyId,
        DateTimeOffset familyCreatedAt,
        Guid? previousId,
        string tokenHash,
        DateTimeOffset now,
        TimeSpan absoluteLifetime,
        string? ip,
        string? userAgent) => new()
        {
            Id = Guid.CreateVersion7(now),
            UserId = userId,
            FamilyId = familyId,
            FamilyCreatedAt = familyCreatedAt,
            PreviousId = previousId,
            TokenHash = tokenHash,
            CreatedAt = now,
            ExpiresAt = Earlier(now + Lifetime, familyCreatedAt + absoluteLifetime),
            Ip = ip,
            UserAgent = userAgent is { Length: > UserAgentMaxLength } ? userAgent[..UserAgentMaxLength] : userAgent,
        };

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
