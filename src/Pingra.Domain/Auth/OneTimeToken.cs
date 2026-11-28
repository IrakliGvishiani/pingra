namespace Pingra.Domain.Auth;

public enum OneTimeTokenPurpose
{
    ConfirmEmail,
    ResetPassword,
}

/// <summary>A single-use token sent by email. Only its hash is stored.</summary>
public sealed class OneTimeToken
{
    private OneTimeToken()
    {
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public OneTimeTokenPurpose Purpose { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public static OneTimeToken Create(Guid userId, OneTimeTokenPurpose purpose, string tokenHash, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        UserId = userId,
        Purpose = purpose,
        TokenHash = tokenHash,
        CreatedAt = now,
        ExpiresAt = now + LifetimeOf(purpose),
    };

    public static TimeSpan LifetimeOf(OneTimeTokenPurpose purpose) =>
        purpose == OneTimeTokenPurpose.ConfirmEmail ? TimeSpan.FromHours(24) : TimeSpan.FromHours(1);
}
