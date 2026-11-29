using Pingra.Domain.Common;

namespace Pingra.Application.Organizations;

/// <summary>Failures that several use cases have in common.</summary>
internal static class OrganizationErrors
{
    public static DomainException OrganizationNotFound() => DomainException.NotFound(ErrorCodes.NotFound, "Not found.");

    public static DomainException MemberNotFound() =>
        DomainException.NotFound(ErrorCodes.MemberNotFound, "The user is not a member of this organization.");

    public static DomainException InvitationNotFound() =>
        DomainException.NotFound(ErrorCodes.InvitationNotFound, "The invitation does not exist.");
}
