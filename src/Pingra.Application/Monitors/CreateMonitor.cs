using Pingra.Application.Organizations;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Monitors;

public sealed class CreateMonitor(MonitorCreation creation)
{
    public Task<MonitorDto> ExecuteAsync(CreateMonitorInput input, CancellationToken ct) => creation.CreateAsync(input, ct);
}

/// <summary>
/// Every rule of a new monitor: input, role, plan limit and interval, headers and the encryption of secret values. Shared by
/// <see cref="CreateMonitor"/> and the request runner's conversion, which must not call another use case.
/// </summary>
public sealed class MonitorCreation(
    OrganizationMutation mutation,
    IMonitors monitors,
    IPlans plans,
    MonitorInputReader reader,
    AuditTrail audit,
    TimeProvider timeProvider)
{
    public Task<MonitorDto> CreateAsync(CreateMonitorInput input, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        var name = MonitorName.Parse(input.Name, "name", errors);
        var url = MonitorUrl.Parse(input.Url, "url", errors);
        var method = MonitorInputReader.ReadMethod(input.Method ?? nameof(MonitorMethod.GET), errors);
        var target = MonitorTarget.Create(url, method, input.Body, errors);
        var interval = CheckInterval.Parse(input.IntervalSeconds, "intervalSeconds", errors);
        var schedule = MonitorSchedule.Create(interval, input.TimeoutSeconds ?? MonitorSchedule.DefaultTimeoutSeconds, errors);
        var expectations = MonitorExpectations.Create(
            ExpectedStatus.Parse(input.ExpectedStatus ?? ExpectedStatus.Default.Value, "expectedStatus", errors),
            input.MaxResponseMs,
            input.BodyContains,
            input.FailureThreshold ?? MonitorExpectations.DefaultFailureThreshold,
            input.RecoveryThreshold ?? MonitorExpectations.DefaultRecoveryThreshold,
            errors);
        MonitorInputReader.CheckMethod(target, expectations, errors);
        var headers = reader.ReadHeaders(input.Headers ?? [], null, errors);

        return mutation.RunAsync(
            OrganizationAction.ManageMonitors,
            async organization =>
            {
                // The row lock of the mutation makes "count, then insert" safe against parallel creations.
                var plan = await plans.GetAsync(organization.PlanId, ct);
                if (interval is not null && plan.CheckInterval(interval, "intervalSeconds") is { } tooShort)
                {
                    errors.Add(tooShort);
                }

                FieldRules.ThrowIfAny(errors);
                plan.EnsureRoomForMonitor(await monitors.CountAsync(ct));

                var monitor = Monitor.Create(name!, target!, schedule!, expectations!, headers, timeProvider.GetUtcNow());
                monitors.Add(monitor);
                audit.Record("monitor.created", "monitor", monitor.Id);
                return MonitorDto.From(monitor, null);
            },
            ct);
    }
}
