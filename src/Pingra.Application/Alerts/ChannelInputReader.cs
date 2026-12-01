using Pingra.Application.Checks;
using Pingra.Domain.Alerts;
using Pingra.Domain.Common;

namespace Pingra.Application.Alerts;

/// <summary>The parts of reading a request that creating and updating a channel have in common.</summary>
public sealed class ChannelInputReader(IMemberDirectory members, IChannelMonitors monitors, OutboundTargetPolicy policy)
{
    public const int MaxMonitors = 1000;

    /// <summary>By exact name only; Enum.TryParse alone would also accept numbers.</summary>
    public static T? ReadName<T>(string? value, string field, List<FieldError> errors)
        where T : struct, Enum
    {
        if (Enum.TryParse<T>(value, out var parsed) && parsed.ToString() == value)
        {
            return parsed;
        }

        errors.Add(new FieldError(field, ErrorCodes.InvalidValue, $"Must be one of {string.Join(", ", Enum.GetNames<T>())}."));
        return null;
    }

    public WebhookUrl? ReadUrl(string? value, List<FieldError> errors) =>
        WebhookUrl.Parse(value, "target", policy.IsAllowedPrivateHost, errors);

    public async Task<IReadOnlyList<Guid>> ReadMonitorsAsync(IReadOnlyList<Guid>? value, List<FieldError> errors, CancellationToken ct)
    {
        var wanted = (value ?? []).Distinct().ToList();
        if (wanted.Count > MaxMonitors)
        {
            errors.Add(new FieldError("monitorIds", ErrorCodes.TooMany, $"At most {MaxMonitors} monitors are allowed."));
        }
        else if ((await monitors.FindExistingAsync(wanted, ct)).Count != wanted.Count)
        {
            errors.Add(new FieldError("monitorIds", ErrorCodes.InvalidValue, "Only monitors of this organization can be selected."));
        }

        return wanted;
    }

    /// <summary>Only people who belong to the organization and confirmed the address, so that nobody else gets mail from us.</summary>
    public async Task<EmailAddress?> ReadMemberAsync(string? value, List<FieldError> errors, CancellationToken ct)
    {
        if (EmailAddress.Parse(value, "target", errors) is not { } address)
        {
            return null;
        }

        if (!await members.IsConfirmedMemberAsync(address.Normalized, ct))
        {
            errors.Add(new FieldError("target", ErrorCodes.TargetNotAMember, "Only confirmed members of the organization can receive alerts."));
            return null;
        }

        return address;
    }
}
