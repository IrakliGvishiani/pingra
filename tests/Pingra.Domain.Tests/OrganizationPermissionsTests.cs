using Pingra.Domain.Organizations;
using static Pingra.Domain.Organizations.OrganizationAction;
using static Pingra.Domain.Organizations.OrganizationRole;

namespace Pingra.Domain.Tests;

/// <summary>Spells out docs/role-matrix.md completely, so every cell is pinned.</summary>
public sealed class OrganizationPermissionsTests
{
    private static readonly OrganizationAction[] _adminActions = [Read, Leave, ViewInvitations, Invite, RevokeInvitation, RemoveMember, ManageMonitors, ManageChannels, ManageStatusPages, ManageApiKeys, RunRequests, ManageRequestHistory];

    [Fact]
    public void Owner_can_do_everything() =>
        Assert.All(Enum.GetValues<OrganizationAction>(), action => Assert.True(OrganizationPermissions.Can(Owner, action)));

    [Fact]
    public void Admin_can_only_read_leave_and_manage_invitations_removals_monitors_channels_and_status_pages() =>
        Assert.All(
            Enum.GetValues<OrganizationAction>(),
            action => Assert.Equal(_adminActions.Contains(action), OrganizationPermissions.Can(Admin, action)));

    [Fact]
    public void Member_can_only_read_leave_manage_monitors_and_run_requests() =>
        Assert.All(
            Enum.GetValues<OrganizationAction>(),
            action => Assert.Equal(action is Read or Leave or ManageMonitors or RunRequests, OrganizationPermissions.Can(Member, action)));

    [Fact]
    public void Viewer_can_only_read_and_leave() =>
        Assert.All(
            Enum.GetValues<OrganizationAction>(),
            action => Assert.Equal(action is Read or Leave, OrganizationPermissions.Can(Viewer, action)));

    [Fact]
    public void An_undefined_role_can_do_nothing() =>
        Assert.All(Enum.GetValues<OrganizationAction>(), action => Assert.False(OrganizationPermissions.Can((OrganizationRole)99, action)));

    [Theory]
    [InlineData(Owner, "Admin,Member,Viewer")]
    [InlineData(Admin, "Member,Viewer")]
    [InlineData(Member, "")]
    [InlineData(Viewer, "")]
    public void Invitable_roles(OrganizationRole actor, string expected) =>
        Assert.Equal(expected, Names(role => OrganizationPermissions.CanInvite(actor, role)));

    [Theory]
    [InlineData(Owner, "Owner,Admin,Member,Viewer")]
    [InlineData(Admin, "Member,Viewer")]
    [InlineData(Member, "")]
    [InlineData(Viewer, "")]
    public void Removable_roles(OrganizationRole actor, string expected) =>
        Assert.Equal(expected, Names(role => OrganizationPermissions.CanRemove(actor, role)));

    private static string Names(Func<OrganizationRole, bool> allowed) =>
        string.Join(',', new[] { Owner, Admin, Member, Viewer }.Where(allowed));
}
