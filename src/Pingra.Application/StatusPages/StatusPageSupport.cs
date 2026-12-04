using Pingra.Domain.Common;
using Pingra.Domain.StatusPages;

namespace Pingra.Application.StatusPages;

internal static class StatusPageErrors
{
    public static DomainException NotFound() =>
        DomainException.NotFound(ErrorCodes.StatusPageNotFound, "The status page does not exist.");
}

/// <summary>Reads the input of a create or change. Monitors must belong to the organization.</summary>
public sealed class StatusPageInputReader(IMonitorNames names)
{
    public async Task<(StatusPageSlug Slug, StatusPageDetails Details, IReadOnlyList<StatusPageMonitorChoice> Monitors)> ReadAsync(
        StatusPageInput input, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        var slug = StatusPageSlug.Parse(input.Slug, "slug", errors);
        var details = StatusPageDetails.Parse(input.Title, input.Description, input.NoIndex, errors);
        var monitors = input.Monitors ?? [];
        if (monitors.Count <= StatusPage.MaxMonitors)
        {
            var known = await names.FindAsync([.. monitors.Select(m => m.MonitorId).Distinct()], ct);
            for (var i = 0; i < monitors.Count; i++)
            {
                if (!known.ContainsKey(monitors[i].MonitorId))
                {
                    errors.Add(new FieldError($"monitors[{i}].monitorId", ErrorCodes.InvalidValue, "Only monitors of this organization can be shown."));
                }
            }
        }

        FieldRules.ThrowIfAny(errors);
        return (slug!, details, [.. monitors.Select(m => new StatusPageMonitorChoice(m.MonitorId, m.DisplayName))]);
    }
}

public sealed class StatusPagePresenter(IMonitorNames names)
{
    public async Task<StatusPageDto> DescribeAsync(StatusPage page, CancellationToken ct)
    {
        var known = await names.FindAsync([.. page.Monitors.Select(m => m.MonitorId)], ct);
        return new StatusPageDto(
            page.Id,
            page.Slug.Value,
            page.Title,
            page.Description,
            page.NoIndex,
            page.IsPublished,
            page.PublishedAt,
            page.UpdatedAt,
            [.. page.Monitors.Where(m => known.ContainsKey(m.MonitorId)).Select(m => new ShownMonitorDto(m.MonitorId, m.DisplayName, known[m.MonitorId]))]);
    }
}
