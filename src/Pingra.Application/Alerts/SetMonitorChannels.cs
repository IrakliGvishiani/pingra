using Pingra.Application.Monitors;
using Pingra.Application.Organizations;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Alerts;

/// <summary>
/// Replaces the channels a monitor selected. They count for channels with the scope Selected; the others are told about
/// every monitor anyway.
/// </summary>
public sealed class SetMonitorChannels(OrganizationMutation mutation, IMonitors monitors, IMonitorChannels selection, AuditTrail audit)
{
    public const int MaxChannels = 100;

    public Task<IReadOnlyList<Guid>> ExecuteAsync(Guid monitorId, IReadOnlyList<Guid>? channelIds, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageMonitors,
        async (_, _) =>
        {
            var monitor = await monitors.FindAsync(monitorId, ct) ?? throw MonitorErrors.NotFound();
            if (channelIds is null)
            {
                throw Invalid(ErrorCodes.Required, "This field is required.");
            }

            var wanted = channelIds.Distinct().ToList();
            if (wanted.Count > MaxChannels)
            {
                throw Invalid(ErrorCodes.TooMany, $"At most {MaxChannels} channels are allowed.");
            }

            var existing = await selection.FindExistingAsync(wanted, ct);
            if (existing.Count != wanted.Count)
            {
                throw Invalid(ErrorCodes.InvalidValue, "Only channels of this organization can be selected.");
            }

            await selection.ReplaceAsync(monitor.Id, wanted, ct);
            audit.Record("monitor.channels_changed", "monitor", monitor.Id);
            return (IReadOnlyList<Guid>)wanted;
        },
        ct);

    private static DomainException Invalid(string code, string message) => DomainException.Invalid(new FieldError("channelIds", code, message));
}
