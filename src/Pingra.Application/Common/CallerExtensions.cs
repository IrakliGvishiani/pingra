namespace Pingra.Application.Common;

/// <summary>For use cases that run behind authorization, where a missing caller or tenant is a programming error.</summary>
internal static class CallerExtensions
{
    public static Guid RequireId(this ICurrentUser user) =>
        user.Id ?? throw new InvalidOperationException("No authenticated user.");

    public static Guid RequireId(this ICurrentTenant tenant) =>
        tenant.OrganizationId ?? throw new InvalidOperationException("No tenant selected.");
}
