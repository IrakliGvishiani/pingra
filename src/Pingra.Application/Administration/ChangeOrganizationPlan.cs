using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Administration;

/// <summary>
/// A platform admin assigns a plan to an organization (docs/plans.md). Only the endpoint behind the PlatformAdmin policy calls this,
/// which read the flag from the database for this request. The admin is no member of the organization, so the change enters it as
/// the system does: the tenant filters and row level security then confine every statement to this one organization, exactly as
/// for its members. On a downgrade nothing is deleted or paused; every change is audited with the admin and both plans.
/// </summary>
public sealed class ChangeOrganizationPlan(
    IPlanCatalog plans,
    IOrganizations organizations,
    IPlatformOrganizations directory,
    ICurrentTenant tenant,
    AuditTrail audit,
    IUnitOfWork unitOfWork)
{
    public const string Action = "organization.plan_changed";

    /// <param name="plan">The name (case-insensitive) or the id of the plan.</param>
    public async Task<PlatformOrganizationDto> ExecuteAsync(Guid organizationId, string? plan, CancellationToken ct)
    {
        var all = await plans.ListAsync(ct);
        var target = FindPlan(all, plan);
        if (organizationId == Guid.Empty)
        {
            throw NotFound();
        }

        tenant.EnterAsSystem(organizationId);
        await unitOfWork.InTransactionAsync(
            async () =>
            {
                // Locked like every change of an organization, so a concurrent creation counts against one plan or the other.
                var organization = await organizations.LoadForUpdateAsync(organizationId, ct) ?? throw NotFound();
                var previous = all.Single(p => p.Id == organization.PlanId);
                if (organization.ChangePlan(target))
                {
                    audit.Record(Action, "organization", organization.Id, $"{previous.Name} -> {target.Name}");
                }

                await unitOfWork.SaveAsync(ct);
                return true;
            },
            ct);
        return await directory.FindAsync(organizationId, ct) ?? throw NotFound();
    }

    private static Plan FindPlan(IReadOnlyList<Plan> all, string? plan)
    {
        if (string.IsNullOrWhiteSpace(plan))
        {
            throw Invalid(ErrorCodes.Required, "Name or id of a plan.");
        }

        var key = plan.Trim();
        return all.SingleOrDefault(p => Guid.TryParse(key, out var id) ? p.Id == id : string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))
            ?? throw Invalid(ErrorCodes.UnknownPlan, "There is no such plan.");
    }

    private static DomainException Invalid(string code, string message) => DomainException.Invalid(new FieldError("plan", code, message));

    private static DomainException NotFound() => DomainException.NotFound(ErrorCodes.OrganizationNotFound, "There is no such organization.");
}
