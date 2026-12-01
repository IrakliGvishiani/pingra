using Pingra.Application.Common;
using Pingra.Application.Monitors;
using Pingra.Application.Organizations;
using Pingra.Application.Security;
using Pingra.Domain.Alerts;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Alerts;

public sealed class CreateChannel(
    OrganizationMutation mutation,
    IAlertChannels channels,
    IPlans plans,
    ChannelInputReader reader,
    ITokenGenerator tokens,
    ISecretProtector protector,
    AuditTrail audit,
    TimeProvider timeProvider)
{
    public Task<ChannelSecretDto> ExecuteAsync(CreateChannelInput input, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageChannels,
        async (organization, actor) =>
        {
            var errors = new List<FieldError>();
            var type = ChannelInputReader.ReadName<ChannelType>(input.Type, "type", errors);
            var name = AlertChannel.ParseName(input.Name, "name", errors);
            var scope = ChannelInputReader.ReadName<ChannelScope>(input.Scope ?? nameof(ChannelScope.AllMonitors), "scope", errors);
            var url = type is ChannelType.Webhook ? reader.ReadUrl(input.Target, errors) : null;
            var address = type is ChannelType.Email ? await reader.ReadMemberAsync(input.Target, errors, ct) : null;
            FieldRules.ThrowIfAny(errors);

            // The row lock of the mutation makes "count, then insert" safe against parallel creations.
            var plan = await plans.GetAsync(organization.PlanId, ct);
            plan.EnsureRoomForChannel(await channels.CountAsync(ct));

            var now = timeProvider.GetUtcNow();
            var secret = url is null ? null : tokens.Create();
            var channel = url is null
                ? AlertChannel.Email(name, address!, scope!.Value, now)
                : AlertChannel.Webhook(name, url.Protect(protector.Protect), protector.Protect(secret!), scope!.Value, now);
            channels.Add(channel);
            audit.Record("channel.created", "channel", channel.Id, channel.Type.ToString());
            return new ChannelSecretDto(ChannelDto.From(channel, actor.Role), secret);
        },
        ct);
}
