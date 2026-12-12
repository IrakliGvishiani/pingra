namespace Pingra.Application.Administration;

/// <summary>The plans a platform admin can assign, with their limits.</summary>
public sealed class ListPlans(IPlanCatalog plans)
{
    public async Task<IReadOnlyList<PlanLimitsDto>> ExecuteAsync(CancellationToken ct) =>
        [.. (await plans.ListAsync(ct)).Select(PlanLimitsDto.From)];
}
