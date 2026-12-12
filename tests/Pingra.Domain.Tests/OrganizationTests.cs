using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Domain.Tests;

public sealed class OrganizationTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    private Organization Create() => Organization.Create("Acme", "acme", Plan.FreeId, _owner, _now);

    private static string Code(Action action) => Assert.Throws<DomainException>(action).Code;

    [Fact]
    public void A_plan_change_moves_only_the_plan_and_says_whether_it_changed()
    {
        var organization = Create();
        var pro = Plan.Seed.Single(p => p.Id == Plan.ProId);

        Assert.True(organization.ChangePlan(pro));
        Assert.Equal(Plan.ProId, organization.PlanId);
        Assert.False(organization.ChangePlan(pro));
        Assert.Equal((OrganizationRole.Owner, "acme"), (Assert.Single(organization.Members).Role, organization.Slug.Value));
    }

    [Fact]
    public void The_creator_becomes_owner()
    {
        var member = Assert.Single(Create().Members);
        Assert.Equal((_owner, OrganizationRole.Owner), (member.UserId, member.Role));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("a-b-c")]
    [InlineData("team42")]
    public void Valid_slugs_are_accepted(string slug) =>
        Assert.Equal(slug, Organization.Create("Acme", slug, Plan.FreeId, _owner, _now).Slug);

    [Theory]
    [InlineData(null, ErrorCodes.Required)]
    [InlineData("", ErrorCodes.Required)]
    [InlineData("ab", ErrorCodes.InvalidFormat)]
    [InlineData("Acme", ErrorCodes.InvalidFormat)]
    [InlineData("-acme", ErrorCodes.InvalidFormat)]
    [InlineData("acme-", ErrorCodes.InvalidFormat)]
    [InlineData("a--b", ErrorCodes.InvalidFormat)]
    [InlineData("a_b_c", ErrorCodes.InvalidFormat)]
    [InlineData("acmé", ErrorCodes.InvalidFormat)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", ErrorCodes.InvalidFormat)]
    [InlineData("admin", ErrorCodes.Reserved)]
    public void Invalid_slugs_are_rejected(string? slug, string code)
    {
        var ex = Assert.Throws<DomainException>(() => Organization.Create("Acme", slug, Plan.FreeId, _owner, _now));
        var error = Assert.Single(ex.Errors);
        Assert.Equal(("slug", code), (error.Field, error.Code));
    }

    [Fact]
    public void All_field_errors_are_reported_together()
    {
        var ex = Assert.Throws<DomainException>(() => Organization.Create(" ", "X", Plan.FreeId, _owner, _now));
        Assert.Equal(["name", "slug"], ex.Errors.Select(e => e.Field));
    }

    [Fact]
    public void An_invalid_update_changes_nothing()
    {
        var organization = Create();
        Assert.Throws<DomainException>(() => organization.Update("New name", "BAD SLUG"));
        Assert.Equal(("Acme", "acme"), (organization.Name, organization.Slug));
    }

    [Fact]
    public void The_last_owner_cannot_be_removed_or_demoted()
    {
        var organization = Create();
        organization.AddMember(_other, OrganizationRole.Admin, _now);

        Assert.Equal(ErrorCodes.LastOwner, Code(() => organization.RemoveMember(_owner)));
        foreach (var role in new[] { OrganizationRole.Admin, OrganizationRole.Member, OrganizationRole.Viewer })
        {
            Assert.Equal(ErrorCodes.LastOwner, Code(() => organization.ChangeRole(_owner, role)));
        }

        organization.ChangeRole(_owner, OrganizationRole.Owner); // no-op is fine
    }

    [Fact]
    public void One_of_two_owners_can_go_but_not_both()
    {
        var organization = Create();
        organization.AddMember(_other, OrganizationRole.Owner, _now);

        organization.RemoveMember(_owner);

        Assert.Equal(ErrorCodes.LastOwner, Code(() => organization.RemoveMember(_other)));
    }

    [Fact]
    public void Transfer_promotes_the_target_and_makes_the_old_owner_admin()
    {
        var organization = Create();
        organization.AddMember(_other, OrganizationRole.Viewer, _now);

        organization.TransferOwnership(_owner, _other);

        Assert.Equal(OrganizationRole.Owner, organization.GetMember(_other).Role);
        Assert.Equal(OrganizationRole.Admin, organization.GetMember(_owner).Role);
        Assert.Equal(ErrorCodes.Forbidden, Code(() => organization.TransferOwnership(_owner, _other)));
    }

    [Fact]
    public void Transfer_needs_another_member()
    {
        var organization = Create();
        Assert.Equal(ErrorCodes.InvalidTransfer, Code(() => organization.TransferOwnership(_owner, _owner)));
        Assert.Equal(ErrorCodes.MemberNotFound, Code(() => organization.TransferOwnership(_owner, _other)));
    }

    [Fact]
    public void A_member_cannot_be_added_twice()
    {
        var organization = Create();
        Assert.Equal(ErrorCodes.AlreadyMember, Code(() => organization.AddMember(_owner, OrganizationRole.Viewer, _now)));
    }

    [Theory]
    [InlineData("a@example.com", true)]
    [InlineData("o'brien+x@mail.example.co", true)]
    [InlineData("a@b", false)]
    [InlineData("a@@example.com", false)]
    [InlineData("@example.com", false)]
    [InlineData("a@example.", false)]
    [InlineData("a b@example.com", false)]
    [InlineData("x <a@example.com>", false)]
    [InlineData("a@example.com\r\nBcc: b@example.com", false)]
    public void Emails_are_checked(string email, bool valid)
    {
        var errors = new List<FieldError>();
        EmailAddress.Parse(email, "email", errors);
        Assert.Equal(valid, errors.Count == 0);
    }
}

public sealed class InvitationTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static OrganizationInvitation Create(OrganizationRole role = OrganizationRole.Member) =>
        OrganizationInvitation.Create(" Bob@Example.com ", role, "hash", Guid.NewGuid(), _now);

    private static string Code(Action action) => Assert.Throws<DomainException>(action).Code;

    [Fact]
    public void Email_is_trimmed_and_normalized_and_expiry_is_seven_days()
    {
        var invitation = Create();
        Assert.Equal(("Bob@Example.com", "BOB@EXAMPLE.COM"), (invitation.Email, invitation.NormalizedEmail));
        Assert.Equal(_now.AddDays(7), invitation.ExpiresAt);
    }

    [Theory]
    [InlineData("bob@example.com", "b***@example.com")]
    [InlineData("a@example.com", "a***@example.com")]
    public void The_masked_email_shows_the_first_letter_and_the_domain(string email, string masked) =>
        Assert.Equal(masked, OrganizationInvitation.Create(email, OrganizationRole.Viewer, "h", Guid.NewGuid(), _now).MaskEmail());

    [Fact]
    public void Status_follows_acceptance_revocation_and_expiry()
    {
        var accepted = Create();
        accepted.Accept(_now);
        var revoked = Create();
        revoked.Revoke(_now);

        Assert.Equal(InvitationStatus.Pending, Create().StatusAt(_now));
        Assert.Equal(InvitationStatus.Expired, Create().StatusAt(_now.AddDays(7)));
        Assert.Equal(InvitationStatus.Accepted, accepted.StatusAt(_now.AddDays(8)));
        Assert.Equal(InvitationStatus.Revoked, revoked.StatusAt(_now.AddDays(8)));
    }

    [Fact]
    public void Ownership_cannot_be_given_by_invitation() =>
        Assert.Equal(ErrorCodes.ValidationFailed, Code(() => Create(OrganizationRole.Owner)));

    [Fact]
    public void It_can_be_accepted_once()
    {
        var invitation = Create();
        invitation.Accept(_now);
        Assert.Equal(ErrorCodes.InvitationAccepted, Code(() => invitation.Accept(_now)));
        Assert.Equal(ErrorCodes.InvitationAccepted, Code(() => invitation.Revoke(_now)));
    }

    [Fact]
    public void A_revoked_or_expired_invitation_cannot_be_accepted()
    {
        var revoked = Create();
        revoked.Revoke(_now);
        Assert.Equal(ErrorCodes.InvitationRevoked, Code(() => revoked.Accept(_now)));

        Assert.Equal(ErrorCodes.InvitationExpired, Code(() => Create().Accept(_now.AddDays(7))));
        Create().Accept(_now.AddDays(7).AddTicks(-1));
    }
}
