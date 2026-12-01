using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Alerts;

public enum ChannelType
{
    Email,
    Webhook,
}

public enum ChannelScope
{
    AllMonitors,
    Selected,
}

/// <summary>
/// Where an organization is told about incidents. A target belongs to its type: it can only be made from a value object
/// that fits. The secret that signs webhooks exists here only in its encrypted form.
/// </summary>
public sealed class AlertChannel : ITenantEntity
{
    public const int NameMaxLength = 100;

    private AlertChannel()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public ChannelType Type { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Target { get; private set; } = string.Empty;

    public ProtectedValue? SigningSecret { get; private set; }

    public bool IsEnabled { get; private set; }

    public ChannelScope Scope { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static AlertChannel Email(string name, EmailAddress address, ChannelScope scope, DateTimeOffset now) =>
        Create(ChannelType.Email, name, address.Value, null, scope, now);

    public static AlertChannel Webhook(string name, WebhookUrl url, ProtectedValue signingSecret, ChannelScope scope, DateTimeOffset now) =>
        Create(ChannelType.Webhook, name, url.Value, signingSecret, scope, now);

    /// <summary>Empty when it is not valid; the reason is added to <paramref name="errors"/>.</summary>
    public static string ParseName(string? value, string field, List<FieldError> errors) =>
        FieldRules.Text(value, field, NameMaxLength, errors);

    public void Rename(string name, DateTimeOffset now)
    {
        Name = name;
        UpdatedAt = now;
    }

    public void ChangeTarget(EmailAddress address, DateTimeOffset now) => ChangeTarget(ChannelType.Email, address.Value, now);

    public void ChangeTarget(WebhookUrl url, DateTimeOffset now) => ChangeTarget(ChannelType.Webhook, url.Value, now);

    public void ChangeScope(ChannelScope scope, DateTimeOffset now)
    {
        Scope = scope;
        UpdatedAt = now;
    }

    public void SetEnabled(bool enabled, DateTimeOffset now)
    {
        IsEnabled = enabled;
        UpdatedAt = now;
    }

    public void RotateSecret(ProtectedValue signingSecret, DateTimeOffset now)
    {
        if (Type is not ChannelType.Webhook)
        {
            throw DomainException.Conflict(ErrorCodes.ChannelHasNoSecret, "Only webhook channels have a signing secret.");
        }

        SigningSecret = signingSecret;
        UpdatedAt = now;
    }

    /// <summary>Enough to recognize it, too little to use it: b***@example.com, or scheme and host of a URL.</summary>
    public string MaskedTarget() => Type is ChannelType.Email
        ? EmailAddress.FromStorage(Target).Mask()
        : WebhookUrl.FromStorage(Target).Mask();

    /// <summary>The target can be somebody's address, or a URL with a token.</summary>
    public override string ToString() => $"{Type} channel {Id}";

    private static AlertChannel Create(
        ChannelType type, string name, string target, ProtectedValue? secret, ChannelScope scope, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        Type = type,
        Name = name,
        Target = target,
        SigningSecret = secret,
        IsEnabled = true,
        Scope = scope,
        CreatedAt = now,
        UpdatedAt = now,
    };

    private void ChangeTarget(ChannelType type, string target, DateTimeOffset now)
    {
        if (Type != type)
        {
            throw new InvalidOperationException($"A target for {type} does not fit a channel of type {Type}.");
        }

        Target = target;
        UpdatedAt = now;
    }
}

/// <summary>A channel that a monitor selected. Only counts while the scope of the channel is Selected.</summary>
public sealed class MonitorAlertChannel : ITenantEntity
{
    private MonitorAlertChannel()
    {
    }

    public MonitorAlertChannel(Guid monitorId, Guid channelId)
    {
        MonitorId = monitorId;
        ChannelId = channelId;
    }

    public Guid MonitorId { get; private set; }

    public Guid ChannelId { get; private set; }

    public Guid OrganizationId { get; private set; }
}
