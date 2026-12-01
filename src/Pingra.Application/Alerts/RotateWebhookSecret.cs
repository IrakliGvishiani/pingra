using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Security;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Alerts;

/// <summary>The old secret stops at once. Deliveries that are still waiting are signed with the new one.</summary>
public sealed class RotateWebhookSecret(
    OrganizationMutation mutation,
    IAlertChannels channels,
    ITokenGenerator tokens,
    ISecretProtector protector,
    ChannelPresenter presenter,
    AuditTrail audit,
    TimeProvider timeProvider)
{
    public Task<ChannelSecretDto> ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageChannels,
        async (_, actor) =>
        {
            var channel = await channels.FindAsync(id, ct) ?? throw ChannelErrors.NotFound();
            var secret = tokens.Create();
            channel.RotateSecret(protector.Protect(secret), timeProvider.GetUtcNow());
            audit.Record("channel.secret_rotated", "channel", channel.Id);
            return new ChannelSecretDto(await presenter.DescribeAsync(channel, actor.Role, ct), secret);
        },
        ct);
}
