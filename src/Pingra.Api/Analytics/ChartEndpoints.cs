using Pingra.Api.Auth;
using Pingra.Domain.ApiKeys;
using Pingra.Api.Diagnostics;
using Pingra.Api.Organizations;
using Pingra.Application.Analytics;
using Pingra.Domain.Organizations;

namespace Pingra.Api.Analytics;

public static class ChartEndpoints
{
    public static void MapChartEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet(OrganizationEndpoints.TenantPrefix + "/monitors/{monitorId:guid}/chart", async (
                Guid orgId,
                Guid monitorId,
                string? range,
                DateTimeOffset? from,
                DateTimeOffset? to,
                GetMonitorChart useCase,
                CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(monitorId, range, from, to, ct)))
            .RequireOrganization(OrganizationAction.Read)
            .AcceptApiKey(ApiKeyScope.ResultsRead)
            .WithTags("Charts")
            .WithSummary("Uptime and response times of a monitor: range 24h (default), 7d, 30d or 90d, or from and to (at most 299 days). "
                + "Raw results for up to 2 days, hourly rollups up to 12 days, daily rollups beyond, at most 300 points.")
            .Produces<MonitorChartDto>()
            .WithProblems(400, 401, 404);

        api.MapGet(OrganizationEndpoints.TenantPrefix + "/chart-summary", async (
                Guid orgId, string? range, DateTimeOffset? from, DateTimeOffset? to, GetOrganizationChart useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(range, from, to, ct)))
            .RequireOrganization(OrganizationAction.Read)
            .AcceptApiKey(ApiKeyScope.ResultsRead)
            .WithTags("Charts")
            .WithSummary("Uptime of all monitors of the organization, together and each, from rollups. Same ranges as the chart of a monitor.")
            .Produces<OrganizationChartDto>()
            .WithProblems(400, 401, 404);
    }
}
