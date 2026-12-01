using Pingra.Application.Organizations;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Monitors;

/// <summary>
/// Partial update: only what was sent is read and checked, everything else keeps its value. Nothing is changed unless
/// all of it is valid.
/// </summary>
public sealed class UpdateMonitor(
    OrganizationMutation mutation,
    IMonitors monitors,
    IPlans plans,
    MonitorInputReader reader,
    AuditTrail audit,
    MonitorPresenter presenter,
    TimeProvider timeProvider)
{
    public Task<MonitorDto> ExecuteAsync(Guid id, UpdateMonitorInput input, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageMonitors,
        async (organization, _) =>
        {
            var monitor = await monitors.FindAsync(id, ct) ?? throw MonitorErrors.NotFound();
            var now = timeProvider.GetUtcNow();
            var errors = new List<FieldError>();
            var changes = new List<Action>();
            var keepsSecrets = true;

            if (input.Name.IsSet)
            {
                var name = MonitorName.Parse(input.Name.Value, "name", errors);
                changes.Add(() => monitor.Rename(name!, now));
            }

            var target = null as MonitorTarget;
            var expectations = null as MonitorExpectations;
            var changesTarget = input.Url.IsSet || input.Method.IsSet || input.Body.IsSet;
            var changesExpectations = input.ExpectedStatus.IsSet || input.MaxResponseMs.IsSet || input.BodyContains.IsSet
                || input.FailureThreshold.IsSet || input.RecoveryThreshold.IsSet;
            if (changesTarget)
            {
                target = ReadTarget(monitor, input, errors);
                keepsSecrets = target is null || target.Url.HasSameOrigin(monitor.Url);
            }

            if (input.IntervalSeconds.IsSet || input.TimeoutSeconds.IsSet)
            {
                var plan = await plans.GetAsync(organization.PlanId, ct);
                var schedule = ReadSchedule(monitor, input, plan, errors);
                changes.Add(() => monitor.ChangeSchedule(schedule!, now));
            }

            if (changesExpectations)
            {
                expectations = ReadExpectations(monitor, input, errors);
            }

            if (changesTarget && changesExpectations)
            {
                MonitorInputReader.CheckMethod(target, expectations, errors);
                changes.Add(() => monitor.ChangeTargetAndExpectations(target!, expectations!, now));
            }
            else if (changesTarget)
            {
                AddIfAny(MonitorExpectations.CheckMethod(target?.Method ?? monitor.Method, monitor.BodyContains), errors);
                changes.Add(() => monitor.ChangeTarget(target!, now));
            }
            else if (changesExpectations)
            {
                AddIfAny(MonitorExpectations.CheckMethod(monitor.Method, expectations?.BodyContains), errors);
                changes.Add(() => monitor.ChangeExpectations(expectations!, now));
            }

            if (input.Headers.IsSet)
            {
                // Secrets can only be kept for the origin they were entered for.
                var headers = reader.ReadHeaders(input.Headers.Value ?? [], keepsSecrets ? monitor : null, errors);
                changes.Add(() => monitor.ReplaceHeaders(headers, now));
            }
            else if (!keepsSecrets)
            {
                MonitorInputReader.RequireSecrets(monitor, errors);
            }

            FieldRules.ThrowIfAny(errors);
            if (changes.Count > 0)
            {
                changes.ForEach(change => change());
                audit.Record("monitor.updated", "monitor", monitor.Id, string.Join(", ", ChangedFields(input)));
            }

            return await presenter.DescribeAsync(monitor, ct);
        },
        ct);

    private static void AddIfAny(FieldError? error, List<FieldError> errors)
    {
        if (error is not null)
        {
            errors.Add(error);
        }
    }

    private static MonitorTarget? ReadTarget(Monitor monitor, UpdateMonitorInput input, List<FieldError> errors)
    {
        var url = input.Url.IsSet ? MonitorUrl.Parse(input.Url.Value, "url", errors) : monitor.Url;
        var method = input.Method.IsSet ? MonitorInputReader.ReadMethod(input.Method.Value, errors) : monitor.Method;

        // A stored body disappears with the method that allowed it. A body that was sent is an error instead.
        var stored = method is MonitorMethod.POST ? monitor.Body : null;
        return MonitorTarget.Create(url, method, input.Body.IsSet ? input.Body.Value : stored, errors);
    }

    private static MonitorSchedule? ReadSchedule(Monitor monitor, UpdateMonitorInput input, Plan plan, List<FieldError> errors)
    {
        var interval = input.IntervalSeconds.IsSet
            ? CheckInterval.Parse(input.IntervalSeconds.Value, "intervalSeconds", errors)
            : monitor.Interval;

        // An unchanged interval stays allowed after a downgrade, otherwise nothing else could be edited.
        if (interval is not null && interval != monitor.Interval && plan.CheckInterval(interval, "intervalSeconds") is { } tooShort)
        {
            errors.Add(tooShort);
        }

        return MonitorSchedule.Create(
            interval, Read(input.TimeoutSeconds, monitor.TimeoutSeconds, "timeoutSeconds", errors), errors);
    }

    private static MonitorExpectations? ReadExpectations(Monitor monitor, UpdateMonitorInput input, List<FieldError> errors) =>
        MonitorExpectations.Create(
            input.ExpectedStatus.IsSet
                ? ExpectedStatus.Parse(input.ExpectedStatus.Value, "expectedStatus", errors)
                : monitor.ExpectedStatus,
            input.MaxResponseMs.IsSet ? input.MaxResponseMs.Value : monitor.MaxResponseMs,
            input.BodyContains.IsSet ? input.BodyContains.Value : monitor.BodyContains,
            Read(input.FailureThreshold, monitor.FailureThreshold, "failureThreshold", errors),
            Read(input.RecoveryThreshold, monitor.RecoveryThreshold, "recoveryThreshold", errors),
            errors);

    private static int Read(Common.Optional<int?> input, int current, string field, List<FieldError> errors) =>
        input.IsSet ? MonitorInputReader.ReadRequired(input.Value, current, field, errors) : current;

    /// <summary>Names only. Values may be secrets.</summary>
    private static IEnumerable<string> ChangedFields(UpdateMonitorInput input) =>
        new (string Name, bool IsSet)[]
        {
            ("name", input.Name.IsSet),
            ("url", input.Url.IsSet),
            ("method", input.Method.IsSet),
            ("headers", input.Headers.IsSet),
            ("body", input.Body.IsSet),
            ("expectedStatus", input.ExpectedStatus.IsSet),
            ("maxResponseMs", input.MaxResponseMs.IsSet),
            ("bodyContains", input.BodyContains.IsSet),
            ("intervalSeconds", input.IntervalSeconds.IsSet),
            ("timeoutSeconds", input.TimeoutSeconds.IsSet),
            ("failureThreshold", input.FailureThreshold.IsSet),
            ("recoveryThreshold", input.RecoveryThreshold.IsSet),
        }
        .Where(f => f.IsSet)
        .Select(f => f.Name);
}
