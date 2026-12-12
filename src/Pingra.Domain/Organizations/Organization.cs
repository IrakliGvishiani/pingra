using Pingra.Domain.Common;

namespace Pingra.Domain.Organizations;

/// <summary>A tenant, together with its members (they share the last-owner invariant).</summary>
public sealed class Organization
{
    public const int NameMaxLength = 100;

    private readonly List<OrganizationMember> _members = [];

    private Organization()
    {
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public OrganizationSlug Slug { get; private set; } = null!;

    public Guid PlanId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public IReadOnlyCollection<OrganizationMember> Members => _members;

    /// <summary>The creator becomes Owner.</summary>
    public static Organization Create(string? name, string? slug, Guid planId, Guid creatorId, DateTimeOffset now)
    {
        var errors = new List<FieldError>();
        var validName = FieldRules.Text(name, "name", NameMaxLength, errors);
        var validSlug = OrganizationSlug.Parse(slug, "slug", errors);
        FieldRules.ThrowIfAny(errors);

        var organization = new Organization
        {
            Id = Guid.CreateVersion7(now),
            Name = validName,
            Slug = validSlug!,
            PlanId = planId,
            CreatedAt = now,
        };
        organization._members.Add(new OrganizationMember(organization.Id, creatorId, OrganizationRole.Owner, now));
        return organization;
    }

    /// <summary>Null means "leave unchanged".</summary>
    public void Update(string? name, string? slug)
    {
        var errors = new List<FieldError>();
        var newName = name is null ? Name : FieldRules.Text(name, "name", NameMaxLength, errors);
        var newSlug = slug is null ? Slug : OrganizationSlug.Parse(slug, "slug", errors);
        FieldRules.ThrowIfAny(errors);
        Name = newName;
        Slug = newSlug!;
    }

    /// <summary>
    /// Assigned by a platform admin (docs/plans.md). Only the plan changes: on a downgrade nothing is deleted or paused, the new
    /// limits refuse new creations above them, and retention and the request limit follow the new plan from now on.
    /// </summary>
    /// <returns>False when the organization already has this plan.</returns>
    public bool ChangePlan(Plan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Id == PlanId)
        {
            return false;
        }

        PlanId = plan.Id;
        return true;
    }

    public OrganizationMember? FindMember(Guid userId) => _members.FirstOrDefault(m => m.UserId == userId);

    public OrganizationMember GetMember(Guid userId) =>
        FindMember(userId) ?? throw DomainException.NotFound(ErrorCodes.MemberNotFound, "The user is not a member of this organization.");

    public OrganizationMember AddMember(Guid userId, OrganizationRole role, DateTimeOffset now)
    {
        if (FindMember(userId) is not null)
        {
            throw DomainException.Conflict(ErrorCodes.AlreadyMember, "The user is already a member of this organization.");
        }

        var member = new OrganizationMember(Id, userId, role, now);
        _members.Add(member);
        return member;
    }

    public void ChangeRole(Guid userId, OrganizationRole role)
    {
        var member = GetMember(userId);
        if (role is not OrganizationRole.Owner)
        {
            EnsureNotLastOwner(member);
        }

        member.SetRole(role);
    }

    public void RemoveMember(Guid userId)
    {
        var member = GetMember(userId);
        EnsureNotLastOwner(member);
        _members.Remove(member);
    }

    /// <summary>The new owner is promoted first, so an Owner exists at every point. The old owner becomes Admin.</summary>
    public void TransferOwnership(Guid fromUserId, Guid toUserId)
    {
        if (fromUserId == toUserId)
        {
            throw new DomainException(ErrorKind.Validation, ErrorCodes.InvalidTransfer, "Ownership cannot be transferred to yourself.");
        }

        var from = GetMember(fromUserId);
        var to = GetMember(toUserId);
        if (from.Role is not OrganizationRole.Owner)
        {
            throw DomainException.Forbidden();
        }

        to.SetRole(OrganizationRole.Owner);
        from.SetRole(OrganizationRole.Admin);
    }

    private void EnsureNotLastOwner(OrganizationMember member)
    {
        if (member.Role is OrganizationRole.Owner && _members.Count(m => m.Role is OrganizationRole.Owner) == 1)
        {
            throw DomainException.Conflict(ErrorCodes.LastOwner, "An organization must always have at least one Owner.");
        }
    }
}

public sealed class OrganizationMember : ITenantEntity
{
    private OrganizationMember()
    {
    }

    internal OrganizationMember(Guid organizationId, Guid userId, OrganizationRole role, DateTimeOffset now)
    {
        OrganizationId = organizationId;
        UserId = userId;
        Role = role;
        JoinedAt = now;
    }

    public Guid OrganizationId { get; private set; }

    public Guid UserId { get; private set; }

    public OrganizationRole Role { get; private set; }

    public DateTimeOffset JoinedAt { get; private set; }

    internal void SetRole(OrganizationRole role) => Role = role;
}
