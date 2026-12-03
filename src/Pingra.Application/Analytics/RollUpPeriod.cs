using Pingra.Application.Common;
using Pingra.Domain.Analytics;

namespace Pingra.Application.Analytics;

/// <summary>
/// Computes the hours of a period and the days that they belong to, for the current tenant, in one transaction. Computing
/// again gives the same rows: every rollup is replaced, never added to.
/// </summary>
public sealed class RollUpPeriod(
    IRollupSource source, IRollups rollups, IUnitOfWork unitOfWork, ICurrentTenant tenant, TimeProvider timeProvider)
{
    public Task<int> ExecuteAsync(RollupBatch batch, CancellationToken ct) => unitOfWork.InTransactionAsync(
        async () =>
        {
            var organization = tenant.RequireId();
            var now = timeProvider.GetUtcNow();
            var samples = await source.ReadAsync(batch.From, batch.To, ct);
            if (samples.Count == 0)
            {
                return 0;
            }

            var hours = samples
                .GroupBy(s => (s.MonitorId, Hour: RollupSchedule.HourOf(s.CheckedAt)))
                .Select(g => CheckRollup.ForHour(organization, g.Key.MonitorId, g.Key.Hour, g, now))
                .ToList();
            await UpsertAsync(RollupGranularity.Hour, batch.From, batch.To, hours, ct);
            await unitOfWork.SaveAsync(ct);

            var from = RollupSchedule.DayOf(batch.From);
            var to = RollupSchedule.DayOf(batch.To.AddTicks(-1)).AddDays(1);
            var days = (await rollups.FindAsync(RollupGranularity.Hour, from, to, ct))
                .GroupBy(h => (h.MonitorId, Day: RollupSchedule.DayOf(h.BucketStart)))
                .Select(g => CheckRollup.ForDay(organization, g.Key.MonitorId, g.Key.Day, g, now))
                .ToList();
            await UpsertAsync(RollupGranularity.Day, from, to, days, ct);
            return hours.Count;
        },
        ct);

    private async Task UpsertAsync(
        RollupGranularity granularity, DateTimeOffset from, DateTimeOffset to, List<CheckRollup> computed, CancellationToken ct)
    {
        var stored = (await rollups.FindAsync(granularity, from, to, ct)).ToDictionary(r => (r.MonitorId, r.BucketStart));
        foreach (var rollup in computed)
        {
            if (stored.TryGetValue((rollup.MonitorId, rollup.BucketStart), out var existing))
            {
                existing.ReplaceWith(rollup);
            }
            else
            {
                rollups.Add(rollup);
            }
        }
    }
}
