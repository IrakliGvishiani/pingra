using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Alerts;
using Pingra.Domain.Alerts;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Alerts;

/// <summary>
/// The rule for a crashed attempt exists twice: in SQL, inside the claim, and in <see cref="AlertDelivery.Complete"/>. Both get the
/// same deliveries and must come to the same result.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class CrashRuleParityTests(PostgresFixture postgres) : DeliveryTest(postgres)
{
    // Whole seconds, so that what PostgreSQL stores (microseconds) is exactly what the domain computes.
    private static readonly DateTimeOffset _start = new(2027, 1, 4, 10, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Schedules() => ["", "00:00:05", "00:00:01,00:00:02,00:00:03", "00:00:30,00:02:00,00:10:00,01:00:00,06:00:00"];

    [Theory]
    [MemberData(nameof(Schedules))]
    public async Task Sql_and_domain_agree_on_every_attempt_of_a_schedule(string delays)
    {
        var settings = delays.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select((d, i) => (Key: $"Alerts:RetryDelays:{i}", Value: d))
            .ToDictionary(p => p.Key, p => (string?)p.Value);
        var node = NewDispatcherNode(settings);
        var schedule = settings.Count == 0 ? RetrySchedule.Default : node.Services.GetRequiredService<RetrySchedule>();
        var delivery = await NewDeliveryAsync();
        var compared = 0;

        foreach (var status in new[] { "Pending", "Failed" })
        {
            for (var attempts = 0; attempts < schedule.MaxAttempts; attempts++)
            {
                await SqlAsync(
                    "UPDATE alert_deliveries SET status = @s, attempts = @a, last_error = NULL, next_attempt_at = @t, lease_owner = NULL, lease_until = NULL",
                    ("s", status),
                    ("a", attempts),
                    ("t", _start));

                // Claimed, and the worker dies.
                await using var scope = node.Services.CreateAsyncScope();
                var leases = scope.ServiceProvider.GetRequiredService<IDeliveryLeases>();
                var claimed = Assert.Single(await leases.ClaimAsync("dead", 10, _start, Lease, Ct));
                var before = await ReadDeliveryAsync(claimed.Id);

                // The next claim records the crash in SQL. The domain gets the same row and the same moment.
                var now = claimed.LeaseUntil.AddSeconds(1);
                Assert.Empty(await leases.ClaimAsync("next", 10, now, Lease, Ct));
                var sql = await ReadDeliveryAsync(delivery.Id);
                before.Complete("dead", claimed.LeaseUntil, SendResult.Failed(SendReasons.Interrupted), schedule, now);

                var context = $"{status}, {attempts} attempts before, schedule [{delays}]";
                Assert.Equal(Describe(before), Describe(sql));
                Assert.True(sql.Attempts == attempts + 1, context);
                compared++;
            }
        }

        Assert.Equal(2 * schedule.MaxAttempts, compared);
    }

    private static string Describe(AlertDelivery d) =>
        $"{d.Status} attempts={d.Attempts} error={d.LastError} next={d.NextAttemptAt:O} lease={d.LeaseOwner}/{d.LeaseUntil:O} sent={d.SentAt:O}";
}
