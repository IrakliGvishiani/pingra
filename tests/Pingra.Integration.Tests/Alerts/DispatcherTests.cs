using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pingra.Application.Alerts;
using Pingra.Application.Common;
using Pingra.Domain.Alerts;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Worker;
using Pingra.Worker.Alerts;

namespace Pingra.Integration.Tests.Alerts;

[Collection(PostgresCollection.Name)]
public sealed class DeliveryClaimTests(PostgresFixture postgres) : DeliveryTest(postgres)
{
    private static IEnumerable<Guid> Ids(IEnumerable<ClaimedDelivery> claimed) => claimed.Select(c => c.Id).Order();

    [Fact]
    public async Task Claims_what_is_due_and_takes_a_lease()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        var before = Now;
        var claimed = Assert.Single(await ClaimDeliveriesAsync(node));
        Assert.Equal((delivery.Id, OrganizationId), (claimed.Id, claimed.OrganizationId));
        Assert.InRange(claimed.LeaseUntil - before, Lease, Lease + TimeSpan.FromSeconds(5));
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((node.Id, claimed.LeaseUntil), (row.LeaseOwner, row.LeaseUntil));
        Assert.Empty(await ClaimDeliveriesAsync(NewDispatcherNode()));
    }

    [Theory]
    [InlineData("Pending", 0, true)]
    [InlineData("Failed", 0, true)]
    [InlineData("Failed", 60, false)]
    [InlineData("Pending", 60, false)]
    [InlineData("Sent", 0, false)]
    [InlineData("Dead", 0, false)]
    public async Task Only_what_waits_and_is_due(string status, int inSeconds, bool claimed)
    {
        await NewDeliveryAsync();
        await SqlAsync("UPDATE alert_deliveries SET status = @s, next_attempt_at = @t", ("s", status), ("t", Now.AddSeconds(inSeconds - 1)));
        Assert.Equal(claimed ? 1 : 0, (await ClaimDeliveriesAsync(NewDispatcherNode())).Count);
    }

    [Fact]
    public async Task The_oldest_come_first_and_not_more_than_the_limit()
    {
        var all = await NewDeliveriesAsync(5);
        for (var i = 0; i < all.Count; i++)
        {
            await SqlAsync("UPDATE alert_deliveries SET next_attempt_at = @t WHERE id = @id", ("t", Now.AddSeconds(-10 - i)), ("id", all[i].Id));
        }

        Assert.Equal(new[] { all[4].Id, all[3].Id }.Order(), Ids(await ClaimDeliveriesAsync(NewDispatcherNode(), 2)));
    }

    /// <summary>Random by nature: the proof is the next test, this one looks for what nobody thought of.</summary>
    [Fact]
    public async Task Parallel_dispatchers_claim_every_delivery_exactly_once()
    {
        const int Claimers = 8;
        await NewDeliveriesAsync(60);
        var node = NewDispatcherNode();
        for (var round = 0; round < 5; round++)
        {
            var all = new ConcurrentBag<Guid>();
            using var start = new Barrier(Claimers);
            await Task.WhenAll(Enumerable.Range(0, Claimers).Select(n => Task.Factory.StartNew(
                async () =>
                {
                    await using var scope = node.Services.CreateAsyncScope();
                    var leases = scope.ServiceProvider.GetRequiredService<IDeliveryLeases>();
                    await leases.ClaimAsync("warm-up", 0, Now, Lease, Ct); // opens the connection
                    start.SignalAndWait(Ct);
                    while (await leases.ClaimAsync($"w{n}", 4, Now, Lease, Ct) is { Count: > 0 } claimed)
                    {
                        claimed.ToList().ForEach(c => all.Add(c.Id));
                    }
                },
                Ct,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap()));
            Assert.Equal((60, 60), (all.Count, all.Distinct().Count()));
            await SqlAsync("UPDATE alert_deliveries SET lease_owner = NULL, lease_until = NULL");
        }
    }

    [Fact]
    public async Task What_another_dispatcher_is_claiming_is_skipped_without_waiting()
    {
        // Two claims that really overlap: the first one is not committed yet.
        var all = (await NewDeliveriesAsync(4)).Select(d => d.Id).ToList();
        var (a, b) = (NewDispatcherNode(), NewDispatcherNode());
        await using var scope = a.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var first = await scope.ServiceProvider.GetRequiredService<IDeliveryLeases>().ClaimAsync(a.Id, 2, Now, Lease, Ct);

        var second = await ClaimDeliveriesAsync(b).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal((2, 2), (first.Count, second.Count));
        Assert.Equal(all.Order(), Ids(first.Concat(second)));
    }

    [Fact]
    public async Task Releasing_gives_back_only_the_own_leases()
    {
        await NewDeliveriesAsync(2);
        var (a, b) = (NewDispatcherNode(), NewDispatcherNode());
        var (mine, other) = (Assert.Single(await ClaimDeliveriesAsync(a, 1)), Assert.Single(await ClaimDeliveriesAsync(b, 1)));
        await using var scope = a.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IDeliveryLeases>().ReleaseAllAsync(a.Id, Ct));
        Assert.Null((await ReadDeliveryAsync(mine.Id)).LeaseOwner);
        Assert.Equal(b.Id, (await ReadDeliveryAsync(other.Id)).LeaseOwner);
    }

    [Fact]
    public async Task A_dispatcher_that_died_is_recovered_when_its_lease_ends()
    {
        var delivery = await NewDeliveryAsync();
        var dead = NewDispatcherNode();
        Assert.Single(await ClaimDeliveriesAsync(dead)); // and nothing more happens there

        Time.Offset += Lease - TimeSpan.FromSeconds(10);
        Assert.Equal(0, await DispatchAsync(NewDispatcherNode()));
        Assert.Empty(Sender.Sent);

        // The next claim records the attempt of the dead one, and the schedule decides when it is tried again.
        Time.Offset += TimeSpan.FromSeconds(11);
        var before = Now;
        Assert.Equal(0, await DispatchAsync(NewDispatcherNode()));
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Failed, 1, "interrupted", null, null), (row.Status, row.Attempts, row.LastError, row.LeaseOwner, row.LeaseUntil));
        Assert.InRange(row.NextAttemptAt, before.AddSeconds(30), Now.AddSeconds(30));

        Time.Offset += TimeSpan.FromSeconds(29);
        Assert.Equal(0, await DispatchAsync(NewDispatcherNode()));
        Time.Offset += TimeSpan.FromSeconds(2);
        Assert.Equal(1, await DispatchAsync(NewDispatcherNode()));
        Assert.Equal(delivery.Id, Assert.Single(Sender.Sent).DeliveryId);
        row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Sent, 2, null), (row.Status, row.Attempts, row.LeaseOwner)); // the interrupted one counts
    }

    /// <summary>A delivery that kills its worker every time. Nothing is ever completed, and it takes the whole schedule.</summary>
    [Fact]
    public async Task Interrupted_attempts_follow_the_schedule_and_end()
    {
        Time.Offset = TimeSpan.FromDays(50); // the clock of the machine says something else
        var delivery = await NewDeliveryAsync();
        var started = Now;
        var pauses = new[] { 30, 120, 600, 3600, 21600 };
        for (var interrupted = 1; interrupted <= 6; interrupted++)
        {
            Assert.Single(await ClaimDeliveriesAsync(NewDispatcherNode())); // and the worker dies
            Time.Offset += Lease + TimeSpan.FromSeconds(1);
            var before = Now;
            Assert.Empty(await ClaimDeliveriesAsync(NewDispatcherNode()));
            var row = await ReadDeliveryAsync(delivery.Id);
            Assert.Equal((interrupted, "interrupted", null), (row.Attempts, row.LastError, row.LeaseOwner));
            if (interrupted == 6)
            {
                Assert.Equal(DeliveryStatus.Dead, row.Status);
                break;
            }

            Assert.Equal(DeliveryStatus.Failed, row.Status);
            var pause = pauses[interrupted - 1];
            Assert.InRange(row.NextAttemptAt, before.AddSeconds(pause), Now.AddSeconds(pause));
            Time.Offset += TimeSpan.FromSeconds(pause - 5);
            Assert.Empty(await ClaimDeliveriesAsync(NewDispatcherNode()));
            Time.Offset += TimeSpan.FromSeconds(6);
        }

        Assert.True(Now - started > TimeSpan.FromHours(7), "six crashes do not use up a delivery in minutes");
        Assert.Empty(Sender.Sent);
        Time.Offset += TimeSpan.FromDays(1);
        Assert.Empty(await ClaimDeliveriesAsync(NewDispatcherNode()));
    }

    [Fact]
    public async Task The_schedule_of_interruptions_can_be_configured()
    {
        var delivery = await NewDeliveryAsync();
        var settings = new Dictionary<string, string?> { ["Alerts:RetryDelays:0"] = "00:00:05" };
        Assert.Single(await ClaimDeliveriesAsync(NewDispatcherNode(settings)));
        Time.Offset += Lease + TimeSpan.FromSeconds(1);
        Assert.Empty(await ClaimDeliveriesAsync(NewDispatcherNode(settings)));
        Time.Offset += TimeSpan.FromSeconds(6);
        Assert.Single(await ClaimDeliveriesAsync(NewDispatcherNode(settings)));
        Time.Offset += Lease + TimeSpan.FromSeconds(1);
        Assert.Empty(await ClaimDeliveriesAsync(NewDispatcherNode(settings)));
        Assert.Equal((DeliveryStatus.Dead, 2), ((await ReadDeliveryAsync(delivery.Id)).Status, (await ReadDeliveryAsync(delivery.Id)).Attempts));
    }

    [Fact]
    public async Task A_crash_is_recorded_once_by_parallel_claims()
    {
        var delivery = await NewDeliveryAsync();
        Assert.Single(await ClaimDeliveriesAsync(NewDispatcherNode()));
        Time.Offset += Lease + TimeSpan.FromSeconds(1);
        var nodes = Enumerable.Range(0, 6).Select(_ => NewDispatcherNode()).ToList();
        await Task.WhenAll(nodes.Select(n => ClaimDeliveriesAsync(n)));
        Assert.Equal(1, (await ReadDeliveryAsync(delivery.Id)).Attempts);
    }

    [Fact]
    public async Task Failures_and_interruptions_count_together()
    {
        var delivery = await NewDeliveryAsync();
        Sender.Answer = (_, _) => Task.FromResult(SendResult.Failed("timeout"));
        await DispatchAsync(NewDispatcherNode());
        Time.Offset += TimeSpan.FromSeconds(31);
        await ClaimDeliveriesAsync(NewDispatcherNode()); // dies
        Time.Offset += Lease + TimeSpan.FromSeconds(1);
        Assert.Equal(0, await DispatchAsync(NewDispatcherNode()));
        Assert.Equal((DeliveryStatus.Failed, 2, "interrupted"), ((await ReadDeliveryAsync(delivery.Id)).Status, (await ReadDeliveryAsync(delivery.Id)).Attempts, (await ReadDeliveryAsync(delivery.Id)).LastError));
        Time.Offset += TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1); // the pause after the second
        var before = Now;
        await DispatchAsync(NewDispatcherNode());
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Failed, 3, "timeout"), (row.Status, row.Attempts, row.LastError));
        Assert.InRange(row.NextAttemptAt, before.AddMinutes(10), Now.AddMinutes(10)); // the pause after the third
    }

    [Fact]
    public async Task A_lease_that_was_released_is_not_an_interrupted_attempt()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        for (var i = 0; i < 8; i++)
        {
            Assert.Single(await ClaimDeliveriesAsync(node));
            await using var scope = node.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IDeliveryLeases>().ReleaseAllAsync(node.Id, Ct);
        }

        Assert.Equal((0, null), ((await ReadDeliveryAsync(delivery.Id)).Attempts, (await ReadDeliveryAsync(delivery.Id)).LastError));
    }

    [Fact]
    public async Task A_dispatcher_that_comes_back_late_does_not_overwrite_its_successor()
    {
        var delivery = await NewDeliveryAsync();
        var (late, successor) = (NewDispatcherNode(), NewDispatcherNode());
        var old = Assert.Single(await ClaimDeliveriesAsync(late));
        Time.Offset += Lease + TimeSpan.FromSeconds(1);
        Assert.Empty(await ClaimDeliveriesAsync(successor)); // records the crash
        Time.Offset += TimeSpan.FromSeconds(31);
        var current = Assert.Single(await ClaimDeliveriesAsync(successor));

        // Before sending: it sees that it is not its turn any more.
        await DeliverAsync(late, old);
        Assert.Empty(Sender.Sent);

        // After sending: its result does not count.
        await using (var scope = late.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<ICurrentTenant>().EnterAsSystem(OrganizationId);
            var completion = await scope.ServiceProvider.GetRequiredService<CompleteDelivery>()
                .ExecuteAsync(old, late.Id, SendResult.Failed("timeout"), Ct);
            Assert.Equal(DeliveryCompletion.LeaseLost, completion);
        }

        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((successor.Id, 1, DeliveryStatus.Failed), (row.LeaseOwner, row.Attempts, row.Status)); // failed by the crash, now held again
        await DeliverAsync(successor, current);
        Assert.Equal(DeliveryStatus.Sent, (await ReadDeliveryAsync(delivery.Id)).Status);
    }

    /// <summary>At least once: this is the case in which a receiver gets a message twice, and how it can tell.</summary>
    [Fact]
    public async Task Sent_but_not_recorded_is_sent_again_with_the_same_id_and_payload()
    {
        var delivery = await NewDeliveryAsync();
        await SqlAsync("ALTER TABLE alert_deliveries ADD CONSTRAINT refuse CHECK (status = 'Pending') NOT VALID");
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => DispatchAsync(NewDispatcherNode()));
        await SqlAsync("ALTER TABLE alert_deliveries DROP CONSTRAINT refuse");

        Assert.Equal(0, await DispatchAsync(NewDispatcherNode()));
        Time.Offset += Lease + TimeSpan.FromSeconds(1);
        Assert.Equal(0, await DispatchAsync(NewDispatcherNode()));
        Time.Offset += TimeSpan.FromSeconds(31);
        Assert.Equal(1, await DispatchAsync(NewDispatcherNode()));

        var sent = Sender.Sent.ToList();
        Assert.Equal([delivery.Id, delivery.Id], sent.Select(s => s.DeliveryId));
        Assert.Equal(sent[0].Payload, sent[1].Payload);
        Assert.Equal((DeliveryStatus.Sent, 2), ((await ReadDeliveryAsync(delivery.Id)).Status, (await ReadDeliveryAsync(delivery.Id)).Attempts));
    }

    [Fact]
    public async Task Completing_waits_for_the_row_lock()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        var claimed = Assert.Single(await ClaimDeliveriesAsync(node));
        await using var connection = new Npgsql.NpgsqlConnection(Database);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var command = new Npgsql.NpgsqlCommand("UPDATE alert_deliveries SET lease_owner = 'other'", connection, transaction))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using var scope = node.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().EnterAsSystem(OrganizationId);
        var completing = scope.ServiceProvider.GetRequiredService<CompleteDelivery>().ExecuteAsync(claimed, node.Id, SendResult.Sent, Ct);
        await Task.Delay(300, Ct);
        Assert.False(completing.IsCompleted);
        await transaction.CommitAsync(Ct);
        Assert.Equal(DeliveryCompletion.LeaseLost, await completing);
        Assert.Equal(("other", DeliveryStatus.Pending), ((await ReadDeliveryAsync(delivery.Id)).LeaseOwner, (await ReadDeliveryAsync(delivery.Id)).Status));
    }
}

[Collection(PostgresCollection.Name)]
public sealed class DeliveryAttemptFlowTests(PostgresFixture postgres) : DeliveryTest(postgres)
{
    [Fact]
    public async Task A_message_is_sent_once()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        Assert.Equal((1, 0), (await DispatchAsync(node), await DispatchAsync(node)));
        var sent = Assert.Single(Sender.Sent);
        Assert.Equal((delivery.Id, AlertEvent.Opened, delivery.Payload), (sent.DeliveryId, sent.Event, sent.Payload));
        Assert.Equal((ChannelType.Webhook, null, "cipher"), (sent.Recipient.Channel, sent.Recipient.Address, sent.Recipient.SigningSecret!.Ciphertext));
        Assert.Equal("https://example.com/hook", new FakeSecretProtector().Unprotect(sent.Recipient.Url!)); // still encrypted until here
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Sent, 1, null, null), (row.Status, row.Attempts, row.LastError, row.LeaseOwner));
        Assert.InRange(row.SentAt!.Value, Now.AddSeconds(-10), Now.AddSeconds(1));
    }

    [Fact]
    public async Task Failures_are_repeated_with_growing_pauses_until_the_message_is_dead()
    {
        Time.Offset = TimeSpan.FromDays(100); // the clock of the machine says something else
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        Sender.Answer = (_, _) => Task.FromResult(SendResult.Failed("status_503"));
        foreach (var (pause, attempt) in new[] { (30, 1), (120, 2), (600, 3), (3600, 4), (21600, 5) })
        {
            var before = Now;
            Assert.Equal(1, await DispatchAsync(node));
            var row = await ReadDeliveryAsync(delivery.Id);
            Assert.Equal((DeliveryStatus.Failed, attempt, "status_503"), (row.Status, row.Attempts, row.LastError));
            Assert.InRange(row.NextAttemptAt, before.AddSeconds(pause), Now.AddSeconds(pause));

            Time.Offset += TimeSpan.FromSeconds(pause - 10);
            Assert.Equal(0, await DispatchAsync(node));
            Time.Offset += TimeSpan.FromSeconds(11);
        }

        Assert.Equal(1, await DispatchAsync(node));
        var dead = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Dead, 6, "status_503", null), (dead.Status, dead.Attempts, dead.LastError, dead.SentAt));

        Time.Offset += TimeSpan.FromDays(30);
        Assert.Equal(0, await DispatchAsync(node));
        Assert.Equal(6, Sender.Sent.Count);
        Assert.Single(Sender.Sent.Select(s => (s.DeliveryId, s.Payload)).Distinct());
    }

    [Fact]
    public async Task The_schedule_can_be_configured()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode(new() { ["Alerts:RetryDelays:0"] = "00:00:05" });
        Sender.Answer = (_, _) => Task.FromResult(SendResult.Failed("timeout"));
        await DispatchAsync(node);
        Time.Offset += TimeSpan.FromSeconds(6);
        await DispatchAsync(node);
        Assert.Equal((DeliveryStatus.Dead, 2), ((await ReadDeliveryAsync(delivery.Id)).Status, (await ReadDeliveryAsync(delivery.Id)).Attempts));
    }

    [Fact]
    public async Task One_failing_message_does_not_hold_up_the_others()
    {
        var all = await NewDeliveriesAsync(3);
        var node = NewDispatcherNode();
        Sender.Answer = (alert, _) => Task.FromResult(alert.DeliveryId == all[0].Id ? SendResult.Failed("timeout") : SendResult.Sent);
        await DispatchAsync(node);
        Assert.Equal(
            [DeliveryStatus.Failed, DeliveryStatus.Sent, DeliveryStatus.Sent], (await DeliveriesAsync()).Select(d => d.Status));
    }

    [Fact]
    public async Task A_disabled_channel_gets_nothing_and_the_message_is_dead()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        await SqlAsync("UPDATE alert_channels SET is_enabled = false");
        await DispatchAsync(node);
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Dead, 0, "channel_disabled", null), (row.Status, row.Attempts, row.LastError, row.LeaseOwner));

        await SqlAsync("UPDATE alert_channels SET is_enabled = true");
        Time.Offset += TimeSpan.FromDays(1);
        Assert.Equal(0, await DispatchAsync(node));
        Assert.Empty(Sender.Sent);
    }

    [Fact]
    public async Task A_deleted_channel_gets_nothing_and_the_message_stays_as_dead()
    {
        var delivery = await NewDeliveryAsync();
        await InTenantAsync(OrganizationId, db => db.AlertChannels.ExecuteDeleteAsync(Ct));
        await DispatchAsync(NewDispatcherNode());
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Dead, 0, "channel_deleted", null), (row.Status, row.Attempts, row.LastError, row.ChannelId));
        Assert.Empty(Sender.Sent);
    }

    [Fact]
    public async Task A_channel_that_is_disabled_between_two_attempts_ends_the_retries()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        Sender.Answer = (_, _) => Task.FromResult(SendResult.Failed("timeout"));
        await DispatchAsync(node);
        await SqlAsync("UPDATE alert_channels SET is_enabled = false");
        Time.Offset += TimeSpan.FromSeconds(31);
        await DispatchAsync(node);
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Dead, 1, "channel_disabled"), (row.Status, row.Attempts, row.LastError));
        Assert.Single(Sender.Sent);
    }

    [Fact]
    public async Task A_retry_goes_to_the_target_of_now()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        Sender.Answer = (_, _) => Task.FromResult(SendResult.Failed("timeout"));
        await DispatchAsync(node);
        await SqlAsync("UPDATE alert_channels SET target_ciphertext = 'new-url', signing_secret = 'new-secret'");
        Time.Offset += TimeSpan.FromSeconds(31);
        await DispatchAsync(node);
        var last = Sender.Sent.Last();
        Assert.Equal((delivery.Id, "new-url", "new-secret"), (last.DeliveryId, last.Recipient.Url!.Ciphertext, last.Recipient.SigningSecret!.Ciphertext));
    }

    [Fact]
    public async Task What_can_never_work_is_dead_after_one_attempt()
    {
        var delivery = await NewDeliveryAsync();
        Sender.Answer = (_, _) => Task.FromResult(SendResult.Rejected("status_410"));
        await DispatchAsync(NewDispatcherNode());
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Dead, 1, "status_410"), (row.Status, row.Attempts, row.LastError));
        Time.Offset += TimeSpan.FromDays(1);
        Assert.Equal(0, await DispatchAsync(NewDispatcherNode()));
    }

    [Fact]
    public async Task A_pause_that_the_other_side_asks_for_is_kept()
    {
        var delivery = await NewDeliveryAsync();
        var before = Now;
        Sender.Answer = (_, _) => Task.FromResult(SendResult.Failed("status_429", TimeSpan.FromMinutes(20)));
        await DispatchAsync(NewDispatcherNode());
        Assert.InRange((await ReadDeliveryAsync(delivery.Id)).NextAttemptAt, before.AddMinutes(20), Now.AddMinutes(20));
    }

    [Fact]
    public async Task A_delivery_that_vanishes_is_no_error()
    {
        await NewDeliveryAsync();
        var node = NewDispatcherNode();
        var claimed = Assert.Single(await ClaimDeliveriesAsync(node));
        Sender.Answer = async (_, _) =>
        {
            await InTenantAsync(OrganizationId, db => db.Monitors.ExecuteDeleteAsync(Ct));
            return SendResult.Sent;
        };
        await DeliverAsync(node, claimed); // gone after sending
        await DeliverAsync(node, claimed); // gone before sending
        Assert.Single(Sender.Sent);
        Assert.DoesNotContain(node.Logs.GetSnapshot(), l => l.Level >= Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public async Task A_sender_that_never_ends_is_a_timeout()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode(new() { ["Alerts:SendTimeout"] = "00:00:00.300", ["Alerts:WebhookTimeout"] = "00:00:00.200" });
        Sender.Answer = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return SendResult.Sent;
        };
        await DispatchAsync(node);
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Failed, 1, "timeout"), (row.Status, row.Attempts, row.LastError));
    }

    [Fact]
    public async Task A_bug_in_a_sender_is_a_failed_attempt_and_its_message_is_not_kept()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        Sender.Answer = (_, _) => throw new InvalidOperationException("leak https://hooks.example.com/secret");
        await DispatchAsync(node);
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Failed, 1, "internal_error"), (row.Status, row.Attempts, row.LastError));
        var logs = node.Logs.GetSnapshot();
        Assert.Contains(logs, l => l.Id.Id == 1410);
        Assert.DoesNotContain(logs, l => $"{l.Message}{l.Exception}".Contains("leak", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_organization_is_served_with_its_own_channels()
    {
        var other = await NewOrganizationAsync();
        var mine = await NewDeliveryAsync();
        var theirs = Assert.Single(await NewDeliveriesAsync(1, other));
        await SqlAsync("UPDATE alert_channels SET target_ciphertext = 'theirs' WHERE organization_id = @o", ("o", other));
        Assert.Equal(2, await DispatchAsync(NewDispatcherNode()));
        Assert.Equal("theirs", Sender.Sent.Single(s => s.DeliveryId == theirs.Id).Recipient.Url!.Ciphertext);
        Assert.NotEqual("theirs", Sender.Sent.Single(s => s.DeliveryId == mine.Id).Recipient.Url!.Ciphertext);
    }

    [Fact]
    public async Task A_channel_of_another_organization_is_not_found()
    {
        var other = await NewOrganizationAsync();
        var foreign = await NewChannelAsync(organization: other);
        var delivery = await NewDeliveryAsync();
        await SqlAsync("UPDATE alert_deliveries SET channel_id = @c WHERE id = @id", ("c", foreign), ("id", delivery.Id)); // cannot happen
        await DispatchAsync(NewDispatcherNode());
        Assert.Empty(Sender.Sent);
        Assert.Equal("channel_deleted", (await ReadDeliveryAsync(delivery.Id)).LastError);
    }

    [Fact]
    public async Task Logs_have_ids_and_codes_only()
    {
        await NewDeliveriesAsync(2);
        var node = NewDispatcherNode();
        var first = true;
        Sender.Answer = (_, _) => Task.FromResult(first && !(first = false) ? SendResult.Failed("status_500") : SendResult.Sent);
        await DispatchAsync(node);
        var logs = string.Join('\n', node.Logs.GetSnapshot().Where(l => l.Category!.StartsWith("Pingra", StringComparison.Ordinal)).Select(l => l.Message + l.Exception));
        Assert.Contains("status_500", logs, StringComparison.Ordinal);
        Assert.All(new[] { "example.com", "cipher", "fake:", "\"event\"", "Org" }, s => Assert.DoesNotContain(s, logs, StringComparison.Ordinal));
    }
}

[Collection(PostgresCollection.Name)]
public sealed class EmailDeliveryTests(PostgresFixture postgres) : DeliveryTest(postgres)
{
    private async Task<(Guid User, string Address)> NewMemberAsync(string role, Guid? organization = null)
    {
        var id = Guid.CreateVersion7();
        var address = $"u{id:N}@example.com";
        await SqlAsync(
            """
            INSERT INTO users (id, display_name, is_platform_admin, created_at, user_name, normalized_user_name, email, normalized_email, email_confirmed,
                               phone_number_confirmed, two_factor_enabled, lockout_enabled, access_failed_count)
            VALUES (@id, 'U', false, now(), @e, upper(@e), @e, upper(@e), true, false, false, true, 0)
            """,
            ("id", id),
            ("e", address));
        await SqlAsync(
            "INSERT INTO organization_members (organization_id, user_id, role, joined_at) VALUES (@o, @u, @r, now())",
            ("o", organization ?? OrganizationId),
            ("u", id),
            ("r", role));
        return (id, address);
    }

    private Task<int> NewEmailChannelAsync(string address) => InTenantAsync(OrganizationId, db =>
    {
        db.AlertChannels.Add(AlertChannel.Email("Mail", EmailAddress.FromStorage(address), ChannelScope.AllMonitors, Now));
        return db.SaveChangesAsync(Ct);
    });

    private async Task<AlertDelivery> GoDownAsync()
    {
        var monitor = await NewMonitorAsync(path: "pay?token=in-the-query", failures: 1);
        await CheckAsync(monitor, Down);
        return Assert.Single(await DeliveriesAsync());
    }

    [Fact]
    public async Task A_member_gets_the_message()
    {
        var (_, address) = await NewMemberAsync("Viewer");
        await NewEmailChannelAsync(address);
        var delivery = await GoDownAsync();
        await DispatchAsync(NewDispatcherNode());
        var message = Assert.Single(Emails.To(address));
        Assert.Equal("[Pingra] M is DOWN", message.Subject);
        Assert.Contains("https://example.com/pay\n", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("in-the-query", message.TextBody + message.HtmlBody, StringComparison.Ordinal);
        Assert.Equal(DeliveryStatus.Sent, (await ReadDeliveryAsync(delivery.Id)).Status);
    }

    [Theory]
    [InlineData("DELETE FROM organization_members")]
    [InlineData("UPDATE users SET email_confirmed = false")]
    [InlineData("UPDATE users SET email = 'x@example.com', normalized_email = 'X@EXAMPLE.COM'")]
    public async Task Somebody_who_is_no_member_any_more_gets_nothing(string change)
    {
        var (_, address) = await NewMemberAsync("Admin");
        await NewEmailChannelAsync(address);
        var delivery = await GoDownAsync();
        await SqlAsync(change);
        await DispatchAsync(NewDispatcherNode());
        Assert.Empty(Emails.To(address));
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Dead, 0, "recipient_not_a_member"), (row.Status, row.Attempts, row.LastError));
    }

    [Fact]
    public async Task Membership_of_another_organization_does_not_count()
    {
        var (user, address) = await NewMemberAsync("Admin");
        await NewEmailChannelAsync(address);
        var delivery = await GoDownAsync();
        await SqlAsync("UPDATE organization_members SET organization_id = @o WHERE user_id = @u", ("o", await NewOrganizationAsync()), ("u", user));
        await DispatchAsync(NewDispatcherNode());
        Assert.Empty(Emails.To(address));
        Assert.Equal("recipient_not_a_member", (await ReadDeliveryAsync(delivery.Id)).LastError);
    }

    [Theory]
    [InlineData("Owner", "", true)]
    [InlineData("Admin", "", true)]
    [InlineData("Admin", "UPDATE organization_members SET role = 'Member'", false)]
    [InlineData("Admin", "DELETE FROM organization_members", false)]
    [InlineData("Admin", "UPDATE users SET email_confirmed = false", false)]
    public async Task Unreadable_secrets_are_for_those_who_are_still_owner_or_admin(string role, string change, bool sent)
    {
        var (_, address) = await NewMemberAsync(role);
        var monitor = await NewMonitorAsync(path: "pay?token=in-the-query");
        await CheckAsync(monitor, Domain.Checks.CheckOutcome.Failed(new Domain.Checks.CheckFailure(Domain.Checks.CheckErrorType.ConfigurationError, "x")));
        var delivery = Assert.Single(await DeliveriesAsync());
        if (change.Length > 0)
        {
            await SqlAsync(change);
        }

        await DispatchAsync(NewDispatcherNode());
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal(sent ? (DeliveryStatus.Sent, 1, null) : (DeliveryStatus.Dead, 0, "recipient_not_a_member"), (row.Status, row.Attempts, row.LastError));
        Assert.Equal(sent ? ["[Pingra] M cannot be checked"] : [], Emails.To(address).Select(m => m.Subject));
        Assert.All(Emails.To(address), m => Assert.DoesNotContain("in-the-query", m.TextBody + m.HtmlBody, StringComparison.Ordinal));
    }
}

[Collection(PostgresCollection.Name)]
public sealed class AlertDispatcherServiceTests(PostgresFixture postgres) : DeliveryTest(postgres)
{
    [Fact]
    public async Task Two_dispatchers_send_every_delivery_exactly_once()
    {
        await NewDeliveriesAsync(60);
        Sender.Answer = async (_, ct) =>
        {
            await Task.Delay(5, ct);
            return SendResult.Sent;
        };
        var (a, b) = (NewDispatcherNode(), NewDispatcherNode());
        await Task.WhenAll(a.Dispatcher.StartAsync(Ct), b.Dispatcher.StartAsync(Ct));
        await WaitForAsync(DeliveryStatus.Sent, 60);
        await Task.WhenAll(a.Dispatcher.StopAsync(Ct), b.Dispatcher.StopAsync(Ct));
        Assert.Equal((60, 60), (Sender.Sent.Count, Sender.Sent.Select(s => s.DeliveryId).Distinct().Count()));
        Assert.All(await DeliveriesAsync(), d => Assert.Equal((1, null), (d.Attempts, d.LeaseOwner)));
    }

    [Fact]
    public async Task Not_more_than_the_limit_is_sent_at_the_same_time()
    {
        await NewDeliveriesAsync(12);
        Sender.Answer = async (_, ct) =>
        {
            await Task.Delay(30, ct);
            return SendResult.Sent;
        };
        var node = NewDispatcherNode(new() { ["Alerts:MaxConcurrency"] = "3" });
        await node.Dispatcher.StartAsync(Ct);
        await WaitForAsync(DeliveryStatus.Sent, 12);
        await node.Dispatcher.StopAsync(Ct);
        Assert.InRange(Sender.MaxParallel, 2, 3);
    }

    [Fact]
    public async Task It_waits_for_the_migrations()
    {
        await NewDeliveryAsync();
        var node = new WorkerNode(Database, Time, Executor, openGate: false, configure: services =>
        {
            foreach (var old in services.Where(s => s.ServiceType == typeof(IAlertSender)).ToList())
            {
                services.Remove(old);
            }

            services.AddSingleton<IAlertSender>(Sender);
        });
        await using (node)
        {
            await node.Dispatcher.StartAsync(Ct);
            await Task.Delay(300, Ct);
            Assert.Empty(Sender.Sent);
            await node.Dispatcher.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task On_shutdown_a_running_attempt_may_finish()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode();
        var started = new TaskCompletionSource();
        Sender.Answer = async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(300, ct);
            return SendResult.Sent;
        };
        await node.Dispatcher.StartAsync(Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await node.Dispatcher.StopAsync(Ct);
        Assert.Equal(DeliveryStatus.Sent, (await ReadDeliveryAsync(delivery.Id)).Status);
    }

    [Fact]
    public async Task After_the_grace_period_it_is_aborted_and_the_lease_is_released()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode(new() { ["Alerts:ShutdownGracePeriod"] = "00:00:00.200" });
        var started = new TaskCompletionSource();
        Sender.Answer = async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return SendResult.Sent;
        };
        await node.Dispatcher.StartAsync(Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await node.Dispatcher.StopAsync(Ct);
        var row = await ReadDeliveryAsync(delivery.Id);
        Assert.Equal((DeliveryStatus.Pending, 0, null, null), (row.Status, row.Attempts, row.LeaseOwner, row.LeaseUntil));

        Sender.Answer = (_, _) => Task.FromResult(SendResult.Sent);
        Assert.Equal(1, await DispatchAsync(NewDispatcherNode())); // at once, without waiting for the lease
        Assert.Equal(DeliveryStatus.Sent, (await ReadDeliveryAsync(delivery.Id)).Status);
    }

    /// <summary>The message left and the shutdown comes before that is recorded. Recording it spares the receiver a repeat.</summary>
    [Fact]
    public async Task What_was_sent_during_the_shutdown_is_recorded()
    {
        var delivery = await NewDeliveryAsync();
        var node = NewDispatcherNode(new() { ["Alerts:ShutdownGracePeriod"] = "00:00:00" });
        var started = new TaskCompletionSource();
        Sender.Answer = async (_, ct) =>
        {
            started.TrySetResult();
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(10, CancellationToken.None);
            }

            return SendResult.Sent;
        };
        await node.Dispatcher.StartAsync(Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await node.Dispatcher.StopAsync(Ct);
        Assert.Equal((DeliveryStatus.Sent, 1), ((await ReadDeliveryAsync(delivery.Id)).Status, (await ReadDeliveryAsync(delivery.Id)).Attempts));
    }

    [Fact]
    public async Task It_goes_on_after_the_database_was_away()
    {
        var node = NewDispatcherNode();
        await SqlAsync("ALTER TABLE alert_deliveries RENAME TO away");
        await node.Dispatcher.StartAsync(Ct);
        await WaitAsync(() => Task.FromResult(node.Logs.GetSnapshot().Any(l => l.Id.Id == 1402)), "The failure was not logged.");
        await SqlAsync("ALTER TABLE away RENAME TO alert_deliveries");
        await NewDeliveryAsync();
        await WaitForAsync(DeliveryStatus.Sent, 1);
        await node.Dispatcher.StopAsync(Ct);
    }

    [Theory]
    [InlineData("PollInterval", "00:00:00")]
    [InlineData("MaxConcurrency", "0")]
    [InlineData("SendTimeout", "00:00:00")]
    [InlineData("SendTimeout", "00:00:05")] // shorter than WebhookTimeout
    [InlineData("LeaseMargin", "00:00:00")]
    [InlineData("ShutdownGracePeriod", "00:00:30")] // not shorter than Worker:ShutdownTimeout
    public void Wrong_settings_fail_validation(string name, string value)
    {
        var node = NewDispatcherNode(new() { [$"Alerts:{name}"] = value });
        Assert.Throws<OptionsValidationException>(() => node.Services.GetRequiredService<IOptions<AlertDispatcherOptions>>().Value);
    }

    [Theory]
    [InlineData("RetryDelays:0", "00:00:00")]
    [InlineData("RetryDelays:0", "8.00:00:00")]
    [InlineData("WebhookTimeout", "00:00:00")]
    public void Wrong_settings_of_sending_fail_validation(string name, string value)
    {
        var node = NewDispatcherNode(new() { [$"Alerts:{name}"] = value });
        Assert.Throws<OptionsValidationException>(
            () => node.Services.GetRequiredService<IOptions<Infrastructure.Alerts.AlertOptions>>().Value);
    }
}
