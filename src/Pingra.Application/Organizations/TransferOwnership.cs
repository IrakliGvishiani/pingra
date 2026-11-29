using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

public sealed class TransferOwnership(OrganizationMutation mutation, AuditTrail audit)
{
    public Task ExecuteAsync(Guid? userId, CancellationToken ct)
    {
        if (userId is null)
        {
            throw DomainException.Invalid(new FieldError("userId", ErrorCodes.Required, "This field is required."));
        }

        return mutation.RunAsync(
            OrganizationAction.TransferOwnership,
            (organization, actor) =>
            {
                organization.TransferOwnership(actor.UserId, userId.Value);
                audit.Record("organization.ownership_transferred", "member", userId.Value);
            },
            ct);
    }
}
