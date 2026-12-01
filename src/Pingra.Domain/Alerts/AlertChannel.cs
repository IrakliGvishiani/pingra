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
/// that fits. The URL of a webhook and the secret that signs it exist here only in their encrypted form.
/// </summary>
public sealed class AlertChannel : ITenantEntity
{
    public const int NameMaxLength = 100;

    public static readonly TimeSpan TestInterval = TimeSpan.FromSeconds(10);

    private AlertChannel()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public ChannelType Type { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>The address of an email channel. Of a webhook only the part that may be shown.</summary>
    public string Target { get; private set; } = string.Empty;

    /// <summary>The complete URL of a webhook. Null for email.</summary>
    public ProtectedValue? TargetCiphertext { get; private set; }

    public ProtectedValue? SigningSecret { get; private set; }

    public bool IsEnabled { get; private set; }

    public ChannelScope Scope { get; private set; }

    /// <summary>When somebody last asked for a test message.</summary>
    public DateTimeOffset? TestRequestedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static AlertChannel Email(string name, EmailAddress address, ChannelScope scope, DateTimeOffset now) =>
        Create(ChannelType.Email, name, address.Value, null, null, scope, now);

    public static AlertChannel Webhook(string name, ProtectedWebhookUrl url, ProtectedValue signingSecret, ChannelScope scope, DateTimeOffset now) =>
        Create(ChannelType.Webhook, name, url.Masked, url.Ciphertext, signingSecret, scope, now);

    /// <summary>Empty when it is not valid; the reason is added to <paramref name="errors"/>.</summary>
    public static string ParseName(string? value, string field, List<FieldError> errors) =>
        FieldRules.Text(value, field, NameMaxLength, errors);

    public void Rename(string name, DateTimeOffset now)
    {
        Name = name;
        UpdatedAt = now;
    }

    public void ChangeTarget(EmailAddress address, DateTimeOffset now) => ChangeTarget(ChannelType.Email, address.Value, null, now);

    public void ChangeTarget(ProtectedWebhookUrl url, DateTimeOffset now) =>
        ChangeTarget(ChannelType.Webhook, url.Masked, url.Ciphertext, now);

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

    public void RequestTest(DateTimeOffset now)
    {
        if (!IsEnabled)
        {
            throw DomainException.Conflict(ErrorCodes.ChannelDisabled, "The channel is disabled.");
        }

        if (TestRequestedAt is { } last && now - last < TestInterval)
        {
            throw DomainException.Conflict(ErrorCodes.TestTooSoon, "Wait ten seconds between two tests of a channel.");
        }

        TestRequestedAt = now;
    }

    /// <summary>Enough to recognize it, too little to use it: b***@example.com, or scheme and host of a URL.</summary>
    public string MaskedTarget() => Type is ChannelType.Email
        ? EmailAddress.FromStorage(Target).Mask()
        : Target;

    /// <summary>The target can be somebody's address, or a URL with a token.</summary>
    public override string ToString() => $"{Type} channel {Id}";

    private static AlertChannel Create(
        ChannelType type, string name, string target, ProtectedValue? ciphertext, ProtectedValue? secret, ChannelScope scope, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        Type = type,
        Name = name,
        Target = target,
        TargetCiphertext = ciphertext,
        SigningSecret = secret,
        IsEnabled = true,
        Scope = scope,
        CreatedAt = now,
        UpdatedAt = now,
    };

    private void ChangeTarget(ChannelType type, string target, ProtectedValue? ciphertext, DateTimeOffset now)
    {
        if (Type != type)
        {
            throw new InvalidOperationException($"A target for {type} does not fit a channel of type {Type}.");
        }

        Target = target;
        TargetCiphertext = ciphertext;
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
