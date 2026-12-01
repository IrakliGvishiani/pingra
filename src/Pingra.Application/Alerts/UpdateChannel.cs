using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Security;
using Pingra.Domain.Alerts;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Alerts;

/// <summary>Partial update: only what was sent is read and checked. Nothing is changed unless all of it is valid.</summary>
public sealed class UpdateChannel(
    OrganizationMutation mutation,
    IAlertChannels channels,
    ChannelInputReader reader,
    ISecretProtector protector,
    IChannelMonitors monitors,
    ChannelPresenter presenter,
    IUnitOfWork unitOfWork,
    AuditTrail audit,
    TimeProvider timeProvider)
{
    public Task<ChannelDto> ExecuteAsync(Guid id, UpdateChannelInput input, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageChannels,
        async (_, actor) =>
        {
            var channel = await channels.FindAsync(id, ct) ?? throw ChannelErrors.NotFound();
            var now = timeProvider.GetUtcNow();
            var errors = new List<FieldError>();
            var changes = new List<(string Field, Action Apply)>();

            if (input.Name.IsSet)
            {
                var name = AlertChannel.ParseName(input.Name.Value, "name", errors);
                changes.Add(("name", () => channel.Rename(name, now)));
            }

            if (input.Target.IsSet && !string.IsNullOrWhiteSpace(input.Target.Value))
            {
                changes.Add(("target", await ReadTargetAsync(channel, input.Target.Value, errors, now, ct)));
            }

            if (input.Scope.IsSet)
            {
                var scope = ChannelInputReader.ReadName<ChannelScope>(input.Scope.Value, "scope", errors);
                changes.Add(("scope", () => channel.ChangeScope(scope!.Value, now)));
            }

            if (input.IsEnabled.IsSet)
            {
                if (input.IsEnabled.Value is null)
                {
                    errors.Add(new FieldError("isEnabled", ErrorCodes.Required, "This field is required."));
                }

                changes.Add(("isEnabled", () => channel.SetEnabled(input.IsEnabled.Value!.Value, now)));
            }

            var selected = input.MonitorIds.IsSet ? await reader.ReadMonitorsAsync(input.MonitorIds.Value, errors, ct) : null;
            FieldRules.ThrowIfAny(errors);
            if (selected is not null)
            {
                await monitors.ReplaceAsync(channel.Id, selected, ct);
                changes.Add(("monitorIds", () => { }));
            }

            if (changes.Count > 0)
            {
                changes.ForEach(change => change.Apply());
                audit.Record("channel.updated", "channel", channel.Id, string.Join(", ", changes.Select(c => c.Field)));
            }

            await unitOfWork.SaveAsync(ct);
            return await presenter.DescribeAsync(channel, actor.Role, ct);
        },
        ct);

    private async Task<Action> ReadTargetAsync(
        AlertChannel channel, string? value, List<FieldError> errors, DateTimeOffset now, CancellationToken ct)
    {
        if (channel.Type is ChannelType.Webhook)
        {
            var url = reader.ReadUrl(value, errors);
            return () => channel.ChangeTarget(url!.Protect(protector.Protect), now);
        }

        var address = await reader.ReadMemberAsync(value, errors, ct);
        return () => channel.ChangeTarget(address!, now);
    }
}
