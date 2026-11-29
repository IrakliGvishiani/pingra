using Pingra.Domain.Common;

namespace Pingra.Domain.Organizations;

public enum InvitationStatus
{
    Pending,
    Expired,
    Accepted,
    Revoked,
}

public sealed class OrganizationInvitation : ITenantEntity
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private OrganizationInvitation()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public string Email { get; private set; } = string.Empty;

    public string NormalizedEmail { get; private set; } = string.Empty;

    public OrganizationRole Role { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public Guid InvitedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? AcceptedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>OrganizationId is assigned from the current tenant on save.</summary>
    public static OrganizationInvitation Create(string? email, OrganizationRole role, string tokenHash, Guid invitedBy, DateTimeOffset now)
    {
        var errors = new List<FieldError>();
        var validEmail = FieldRules.Email(email, "email", errors);
        if (role is OrganizationRole.Owner || !Enum.IsDefined(role))
        {
            errors.Add(new FieldError("role", ErrorCodes.InvalidValue, "Invite as Admin, Member or Viewer."));
        }

        FieldRules.ThrowIfAny(errors);
        return new OrganizationInvitation
        {
            Id = Guid.CreateVersion7(now),
            Email = validEmail,
            NormalizedEmail = FieldRules.NormalizeEmail(validEmail),
            Role = role,
            TokenHash = tokenHash,
            InvitedBy = invitedBy,
            CreatedAt = now,
            ExpiresAt = now + Lifetime,
        };
    }

    public bool IsOpen => AcceptedAt is null && RevokedAt is null;

    public bool IsExpired(DateTimeOffset now) => ExpiresAt <= now;

    /// <summary>Enough to recognize the own address, too little to learn somebody else's: b***@example.com.</summary>
    public string MaskEmail() => Email[..1] + "***" + Email[Email.IndexOf('@')..];

    public InvitationStatus StatusAt(DateTimeOffset now) => this switch
    {
        { AcceptedAt: not null } => InvitationStatus.Accepted,
        { RevokedAt: not null } => InvitationStatus.Revoked,
        _ => IsExpired(now) ? InvitationStatus.Expired : InvitationStatus.Pending,
    };

    public void Accept(DateTimeOffset now)
    {
        EnsureOpen();
        if (IsExpired(now))
        {
            throw DomainException.Conflict(ErrorCodes.InvitationExpired, "The invitation has expired.");
        }

        AcceptedAt = now;
    }

    public void Revoke(DateTimeOffset now)
    {
        EnsureOpen();
        RevokedAt = now;
    }

    private void EnsureOpen()
    {
        if (RevokedAt is not null)
        {
            throw DomainException.Conflict(ErrorCodes.InvitationRevoked, "The invitation was revoked.");
        }

        if (AcceptedAt is not null)
        {
            throw DomainException.Conflict(ErrorCodes.InvitationAccepted, "The invitation was already accepted.");
        }
    }
}
