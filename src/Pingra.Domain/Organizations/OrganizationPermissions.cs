namespace Pingra.Domain.Organizations;

/// <summary>Stored and serialized by name.</summary>
public enum OrganizationRole
{
    Viewer,
    Member,
    Admin,
    Owner,
}

public enum OrganizationAction
{
    Read,
    Leave,
    ViewInvitations,
    Invite,
    RevokeInvitation,
    RemoveMember,
    UpdateOrganization,
    ChangeRole,
    TransferOwnership,
    DeleteOrganization,
    ManageMonitors,
    ManageChannels,
    ManageStatusPages,
    ManageApiKeys,
    RunRequests,

    /// <summary>Delete any run of the request history and clear it; Members delete only their own runs.</summary>
    ManageRequestHistory,
}

/// <summary>
/// The role matrix (docs/role-matrix.md). Both the authorization handlers and the use cases ask here,
/// so there is exactly one definition.
/// </summary>
public static class OrganizationPermissions
{
    public static bool Can(OrganizationRole role, OrganizationAction action) => action switch
    {
        OrganizationAction.Read or OrganizationAction.Leave => Enum.IsDefined(role),
        OrganizationAction.ViewInvitations
            or OrganizationAction.Invite
            or OrganizationAction.RevokeInvitation
            or OrganizationAction.RemoveMember
            or OrganizationAction.ManageChannels
            or OrganizationAction.ManageStatusPages
            or OrganizationAction.ManageApiKeys
            or OrganizationAction.ManageRequestHistory => role is OrganizationRole.Owner or OrganizationRole.Admin,
        OrganizationAction.UpdateOrganization
            or OrganizationAction.ChangeRole
            or OrganizationAction.TransferOwnership
            or OrganizationAction.DeleteOrganization => role is OrganizationRole.Owner,
        OrganizationAction.ManageMonitors or OrganizationAction.RunRequests =>
            role is OrganizationRole.Owner or OrganizationRole.Admin or OrganizationRole.Member,
        _ => false,
    };

    /// <summary>Admins may only invite roles below their own; ownership is never given by invitation.</summary>
    public static bool CanInvite(OrganizationRole actor, OrganizationRole invited) => actor switch
    {
        OrganizationRole.Owner => invited is not OrganizationRole.Owner,
        OrganizationRole.Admin => invited is OrganizationRole.Member or OrganizationRole.Viewer,
        _ => false,
    };

    /// <summary>Owners remove anyone (the last-owner rule still applies), Admins remove Members and Viewers.</summary>
    public static bool CanRemove(OrganizationRole actor, OrganizationRole target) => actor switch
    {
        OrganizationRole.Owner => true,
        OrganizationRole.Admin => target is OrganizationRole.Member or OrganizationRole.Viewer,
        _ => false,
    };
}
