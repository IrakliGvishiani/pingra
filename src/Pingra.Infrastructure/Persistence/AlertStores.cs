using Microsoft.EntityFrameworkCore;
using Pingra.Application.Alerts;
using Pingra.Application.Common;
using Pingra.Domain.Alerts;
using Pingra.Domain.Organizations;

namespace Pingra.Infrastructure.Persistence;

internal sealed class AlertOutboxStore(PingraDbContext db) : IAlertOutbox, IAlertAudience
{
    public void Add(AlertDelivery delivery) => db.AlertDeliveries.Add(delivery);

    public async Task RetireChannelAsync(Guid channelId, DateTimeOffset now, CancellationToken ct)
    {
        var deliveries = db.AlertDeliveries.Where(d => d.ChannelId == channelId);
        await deliveries.Where(d => d.IncidentId == null).ExecuteDeleteAsync(ct);

        // One statement, so that a dispatcher cannot claim a row in between.
        await deliveries
            .Where(d => d.Status == DeliveryStatus.Pending || d.Status == DeliveryStatus.Failed)
            .Where(d => d.LeaseUntil == null || d.LeaseUntil <= now)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(d => d.Status, DeliveryStatus.Dead)
                    .SetProperty(d => d.LastError, SendReasons.ChannelDeleted)
                    .SetProperty(d => d.LeaseOwner, (string?)null)
                    .SetProperty(d => d.LeaseUntil, (DateTimeOffset?)null),
                ct);
    }

    public Task DeleteAllAsync(CancellationToken ct) => db.AlertDeliveries.ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<Guid>> FindChannelsAsync(Guid monitorId, Guid incidentId, AlertEvent alertEvent, CancellationToken ct) =>
        await db.AlertChannels
            .Where(c => c.IsEnabled)
            .Where(c => c.Scope == ChannelScope.AllMonitors
                || db.MonitorAlertChannels.Any(s => s.MonitorId == monitorId && s.ChannelId == c.Id))
            .Where(c => !db.AlertDeliveries.Any(d => d.IncidentId == incidentId && d.ChannelId == c.Id && d.Event == alertEvent))
            .OrderBy(c => c.Id)
            .Select(c => c.Id)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> FindManagersAsync(CancellationToken ct) =>
        await db.OrganizationMembers
            .Where(m => m.Role == OrganizationRole.Owner || m.Role == OrganizationRole.Admin)
            .OrderBy(m => m.UserId)
            .Select(m => m.UserId)
            .ToListAsync(ct);

    public Task<OrganizationLabel> DescribeOrganizationAsync(CancellationToken ct) =>
        db.Organizations.Select(o => new OrganizationLabel(o.Id, o.Name, o.Slug.Value)).SingleAsync(ct);
}

internal sealed class AlertChannelStore(PingraDbContext db) : IAlertChannels, IMemberDirectory
{
    public void Add(AlertChannel channel) => db.AlertChannels.Add(channel);

    public void Remove(AlertChannel channel) => db.AlertChannels.Remove(channel);

    public Task<AlertChannel?> FindAsync(Guid id, CancellationToken ct) => db.AlertChannels.FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<int> CountAsync(CancellationToken ct) => db.AlertChannels.CountAsync(ct);

    public Task<PagedResult<AlertChannel>> ListAsync(PageRequest page, CancellationToken ct) =>
        db.AlertChannels.AsNoTracking().OrderBy(c => c.Name).ThenBy(c => c.Id).ToPageAsync(page, ct);

    public Task<bool> IsConfirmedMemberAsync(string normalizedEmail, CancellationToken ct) =>
        db.OrganizationMembers.AnyAsync(
            m => db.Users.Any(u => u.Id == m.UserId && u.NormalizedEmail == normalizedEmail && u.EmailConfirmed), ct);

    public Task<string?> FindManagerAddressAsync(Guid userId, CancellationToken ct) =>
        (from m in db.OrganizationMembers
         join u in db.Users on m.UserId equals u.Id
         where m.UserId == userId && u.EmailConfirmed && (m.Role == OrganizationRole.Owner || m.Role == OrganizationRole.Admin)
         select u.Email).FirstOrDefaultAsync(ct);
}

/// <summary>Which monitors selected which channels, from both sides.</summary>
internal sealed class ChannelSelectionStore(PingraDbContext db) : IMonitorChannels, IChannelMonitors
{
    async Task<IReadOnlyList<Guid>> IMonitorChannels.FindExistingAsync(IReadOnlyCollection<Guid> channelIds, CancellationToken ct) =>
        await db.AlertChannels.Where(c => channelIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> FindSelectedAsync(Guid monitorId, CancellationToken ct) =>
        await db.MonitorAlertChannels.Where(s => s.MonitorId == monitorId).OrderBy(s => s.ChannelId).Select(s => s.ChannelId).ToListAsync(ct);

    async Task IMonitorChannels.ReplaceAsync(Guid monitorId, IReadOnlyCollection<Guid> channelIds, CancellationToken ct)
    {
        var current = await db.MonitorAlertChannels.Where(s => s.MonitorId == monitorId).ToListAsync(ct);
        db.MonitorAlertChannels.RemoveRange(current.Where(s => !channelIds.Contains(s.ChannelId)));
        db.MonitorAlertChannels.AddRange(
            channelIds.Except(current.Select(s => s.ChannelId)).Select(channelId => new MonitorAlertChannel(monitorId, channelId)));
    }

    async Task<IReadOnlyList<Guid>> IChannelMonitors.FindExistingAsync(IReadOnlyCollection<Guid> monitorIds, CancellationToken ct) =>
        await db.Monitors.Where(m => monitorIds.Contains(m.Id)).Select(m => m.Id).ToListAsync(ct);

    public async Task<ILookup<Guid, Guid>> FindSelectedAsync(IReadOnlyCollection<Guid> channelIds, CancellationToken ct) =>
        (await db.MonitorAlertChannels.AsNoTracking().Where(s => channelIds.Contains(s.ChannelId)).ToListAsync(ct))
        .ToLookup(s => s.ChannelId, s => s.MonitorId);

    async Task IChannelMonitors.ReplaceAsync(Guid channelId, IReadOnlyCollection<Guid> monitorIds, CancellationToken ct)
    {
        var current = await db.MonitorAlertChannels.Where(s => s.ChannelId == channelId).ToListAsync(ct);
        db.MonitorAlertChannels.RemoveRange(current.Where(s => !monitorIds.Contains(s.MonitorId)));
        db.MonitorAlertChannels.AddRange(
            monitorIds.Except(current.Select(s => s.MonitorId)).Select(monitorId => new MonitorAlertChannel(monitorId, channelId)));
    }
}

internal sealed class TestDeliveryStore(PingraDbContext db) : ITestDeliveries
{
    public async Task<IReadOnlyDictionary<Guid, AlertDelivery>> FindNewestAsync(IReadOnlyCollection<Guid> channelIds, CancellationToken ct)
    {
        var tests = db.AlertDeliveries.AsNoTracking()
            .Where(d => d.Event == AlertEvent.Test && d.ChannelId != null && channelIds.Contains(d.ChannelId.Value));
        return await tests
            .Where(d => !tests.Any(newer => newer.ChannelId == d.ChannelId && newer.Id > d.Id)) // ids follow the time
            .ToDictionaryAsync(d => d.ChannelId!.Value, ct);
    }
}
