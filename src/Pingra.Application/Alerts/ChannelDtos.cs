using Pingra.Application.Common;
using Pingra.Domain.Alerts;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Alerts;

/// <summary>
/// The URL of a webhook is masked for everybody, the address of an email channel for those who do not manage channels. The
/// signing secret is never part of it.
/// </summary>
public sealed record ChannelDto(
    Guid Id,
    string Type,
    string Name,
    string Target,
    bool IsTargetMasked,
    bool HasSecret,
    bool IsEnabled,
    string Scope,
    IReadOnlyList<Guid> MonitorIds,
    ChannelTestDto? LastTest,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static ChannelDto From(AlertChannel channel, OrganizationRole? role, IReadOnlyList<Guid> monitorIds, ChannelTestDto? lastTest)
    {
        var complete = channel.Type is ChannelType.Email && role is { } known && OrganizationPermissions.Can(known, OrganizationAction.ManageChannels);
        return new ChannelDto(
            channel.Id,
            channel.Type.ToString(),
            channel.Name,
            complete ? channel.Target : channel.MaskedTarget(),
            !complete,
            channel.SigningSecret is not null,
            channel.IsEnabled,
            channel.Scope.ToString(),
            monitorIds,
            lastTest,
            channel.CreatedAt,
            channel.UpdatedAt);
    }

    public override string ToString() => $"{nameof(ChannelDto)} {Id}";
}

/// <summary>How a test message is doing. LastError is a code, NextAttemptAt is null when there is no next attempt.</summary>
public sealed record ChannelTestDto(
    Guid Id, string Status, int Attempts, DateTimeOffset RequestedAt, DateTimeOffset? NextAttemptAt, DateTimeOffset? SentAt, string? LastError)
{
    public static ChannelTestDto From(AlertDelivery delivery) => new(
        delivery.Id,
        delivery.Status.ToString(),
        delivery.Attempts,
        delivery.CreatedAt,
        delivery.Status is DeliveryStatus.Pending or DeliveryStatus.Failed ? delivery.NextAttemptAt : null,
        delivery.SentAt,
        delivery.LastError);
}

/// <summary>The only answer that contains the signing secret: after creating a webhook and after rotating. Null for email.</summary>
public sealed record ChannelSecretDto(ChannelDto Channel, string? SigningSecret)
{
    public override string ToString() => nameof(ChannelSecretDto);
}

public sealed record CreateChannelInput(string? Type = null, string? Name = null, string? Target = null, string? Scope = null, IReadOnlyList<Guid>? MonitorIds = null)
{
    public override string ToString() => nameof(CreateChannelInput);
}

/// <summary>
/// A property that is not sent stays unchanged, and so does the target when it is empty: nobody can send back what is only
/// shown masked. The type cannot change.
/// </summary>
public sealed record UpdateChannelInput
{
    public Optional<string> Name { get; init; }

    public Optional<string> Target { get; init; }

    public Optional<string> Scope { get; init; }

    public Optional<bool?> IsEnabled { get; init; }

    /// <summary>The monitors that select the channel. They count while its scope is Selected.</summary>
    public Optional<IReadOnlyList<Guid>> MonitorIds { get; init; }

    public override string ToString() => nameof(UpdateChannelInput);
}
