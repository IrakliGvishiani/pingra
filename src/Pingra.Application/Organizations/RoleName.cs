using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

/// <summary>Roles in requests, by exact name only. Enum.TryParse alone would also accept numbers.</summary>
internal static class RoleName
{
    public static FieldError Error { get; } = new("role", ErrorCodes.InvalidValue, "Must be one of Owner, Admin, Member, Viewer.");

    public static bool TryParse(string? value, out OrganizationRole role) =>
        Enum.TryParse(value, out role) && string.Equals(role.ToString(), value, StringComparison.Ordinal) && Enum.IsDefined(role);

    public static OrganizationRole Require(string? value) =>
        TryParse(value, out var role) ? role : throw DomainException.Invalid(Error);
}
