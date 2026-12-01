using Pingra.Application.Common;
using Pingra.Domain.Alerts;

namespace Pingra.Application.Alerts;

// Subject to the tenant query filters.

public interface IAlertOutbox
{
    void Add(AlertDelivery delivery);

    /// <summary>
    /// Before a channel is deleted: what waits for it becomes Dead at once, instead of when it would be due. An attempt that is
    /// running ends on its own. Messages that belong to nothing but the channel (tests) are deleted.
    /// </summary>
    Task RetireChannelAsync(Guid channelId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Of the organization, at once. Deliveries without an incident and a channel do not go with anything else.</summary>
    Task DeleteAllAsync(CancellationToken ct);
}

public sealed record OrganizationLabel(Guid Id, string Name, string Slug);

/// <summary>Who is told.</summary>
public interface IAlertAudience
{
    /// <summary>Enabled channels of the monitor that were not told about this event of the incident yet.</summary>
    Task<IReadOnlyList<Guid>> FindChannelsAsync(Guid monitorId, Guid incidentId, AlertEvent alertEvent, CancellationToken ct);

    /// <summary>The user ids of Owners and Admins.</summary>
    Task<IReadOnlyList<Guid>> FindManagersAsync(CancellationToken ct);

    Task<OrganizationLabel> DescribeOrganizationAsync(CancellationToken ct);
}

public interface IAlertChannels
{
    void Add(AlertChannel channel);

    void Remove(AlertChannel channel);

    Task<AlertChannel?> FindAsync(Guid id, CancellationToken ct);

    Task<int> CountAsync(CancellationToken ct);

    Task<PagedResult<AlertChannel>> ListAsync(PageRequest page, CancellationToken ct);
}

public interface IMonitorChannels
{
    /// <summary>Those of the ids that are channels of this organization.</summary>
    Task<IReadOnlyList<Guid>> FindExistingAsync(IReadOnlyCollection<Guid> channelIds, CancellationToken ct);

    Task<IReadOnlyList<Guid>> FindSelectedAsync(Guid monitorId, CancellationToken ct);

    Task ReplaceAsync(Guid monitorId, IReadOnlyCollection<Guid> channelIds, CancellationToken ct);
}

/// <summary>The same selection, seen from the channel.</summary>
public interface IChannelMonitors
{
    /// <summary>Those of the ids that are monitors of this organization.</summary>
    Task<IReadOnlyList<Guid>> FindExistingAsync(IReadOnlyCollection<Guid> monitorIds, CancellationToken ct);

    /// <summary>The monitors that selected each of the channels.</summary>
    Task<ILookup<Guid, Guid>> FindSelectedAsync(IReadOnlyCollection<Guid> channelIds, CancellationToken ct);

    Task ReplaceAsync(Guid channelId, IReadOnlyCollection<Guid> monitorIds, CancellationToken ct);
}

public interface ITestDeliveries
{
    /// <summary>The newest test of each of the channels that has one.</summary>
    Task<IReadOnlyDictionary<Guid, AlertDelivery>> FindNewestAsync(IReadOnlyCollection<Guid> channelIds, CancellationToken ct);
}

public interface IMemberDirectory
{
    /// <summary>Whether somebody with this confirmed address belongs to the organization.</summary>
    Task<bool> IsConfirmedMemberAsync(string normalizedEmail, CancellationToken ct);

    /// <summary>The confirmed address of somebody who is (still) Owner or Admin, otherwise null.</summary>
    Task<string?> FindManagerAddressAsync(Guid userId, CancellationToken ct);
}
