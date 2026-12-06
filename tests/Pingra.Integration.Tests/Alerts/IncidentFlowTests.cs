using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Application.Incidents;
using Pingra.Application.Monitors;
using Pingra.Application.Organizations;
using Pingra.Domain.Alerts;
using Pingra.Domain.Checks;
using Pingra.Domain.Common;
using Pingra.Domain.Incidents;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Worker;

namespace Pingra.Integration.Tests.Alerts;

/// <summary>Completions of checks, incidents and the outbox on real PostgreSQL. Nothing is sent here.</summary>
public abstract class IncidentTest(PostgresFixture postgres) : CheckEngineTest(postgres)
{
    protected static CheckOutcome Down { get; } =
        CheckOutcome.From(new CheckObservation(503, 12, null), new CheckFailure(CheckErrorType.UnexpectedStatus, "Status 503."));

    protected Task<Guid> NewChannelAsync(
        ChannelScope scope = ChannelScope.AllMonitors, bool enabled = true, Guid? organization = null) =>
        InTenantAsync(organization ?? OrganizationId, async db =>
        {
            var channel = AlertChannel.Webhook(
                "Hook", WebhookUrl.FromStorage("https://example.com/hook").Protect(new FakeSecretProtector().Protect), new ProtectedValue("cipher"), scope, Now);
            channel.SetEnabled(enabled, Now);
            db.AlertChannels.Add(channel);
            await db.SaveChangesAsync(Ct);
            return channel.Id;
        });

    protected Task<int> SelectAsync(Guid monitor, Guid channel) => InTenantAsync(OrganizationId, db =>
    {
        db.MonitorAlertChannels.Add(new MonitorAlertChannel(monitor, channel));
        return db.SaveChangesAsync(Ct);
    });

    /// <summary>Claims and completes one check, like a worker.</summary>
    protected async Task<CheckCompletion> CheckAsync(Guid monitor, CheckOutcome outcome, Guid? organization = null)
    {
        await SqlAsync("UPDATE monitors SET next_run_at = @t, lease_owner = NULL, lease_until = NULL WHERE id = @id", ("t", Now.AddSeconds(-1)), ("id", monitor));
        var node = NewNode();
        Assert.Contains(await ClaimAsync(node), c => c.Id == monitor);
        return await CompleteAsync(node, monitor, outcome, organization: organization);
    }

    protected Task<List<Incident>> IncidentsAsync(Guid? organization = null) => InTenantAsync(
        organization ?? OrganizationId, db => db.Incidents.AsNoTracking().OrderBy(i => i.StartedAt).ToListAsync(Ct));

    protected Task<List<AlertDelivery>> DeliveriesAsync(Guid? organization = null) => InTenantAsync(
        organization ?? OrganizationId, db => db.AlertDeliveries.AsNoTracking().OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).ToListAsync(Ct));
}

[Collection(PostgresCollection.Name)]
public sealed class IncidentFlowTests(PostgresFixture postgres) : IncidentTest(postgres)
{
    [Fact]
    public async Task Going_down_opens_an_incident_and_tells_every_channel_once()
    {
        var (a, b) = (await NewChannelAsync(), await NewChannelAsync());
        var monitor = await NewMonitorAsync(path: "pay?token=in-the-query", failures: 2);

        Assert.Equal(StateTransition.None, (await CheckAsync(monitor, Down)).Transition);
        Assert.Empty(await IncidentsAsync());
        Assert.Empty(await DeliveriesAsync());

        Assert.Equal(StateTransition.WentDown, (await CheckAsync(monitor, Down)).Transition);

        var incident = Assert.Single(await IncidentsAsync());
        Assert.Equal((monitor, IncidentStatus.Open, 1), (incident.MonitorId, incident.Status, incident.FailedChecks));
        Assert.Equal((CheckErrorType.UnexpectedStatus, 503), (incident.Cause, incident.LastStatusCode));
        var deliveries = await DeliveriesAsync();
        Assert.Equal(new[] { a, b }.Order(), deliveries.Select(d => d.ChannelId!.Value).Order());
        Assert.All(deliveries, d =>
        {
            Assert.Equal((incident.Id, AlertEvent.Opened, DeliveryStatus.Pending, 0), (d.IncidentId, d.Event, d.Status, d.Attempts));
            Assert.Equal((OrganizationId, d.CreatedAt), (d.OrganizationId, d.NextAttemptAt));
        });
    }

    [Fact]
    public async Task The_payload_is_complete_versioned_and_has_no_query_string()
    {
        await NewChannelAsync();
        var monitor = await NewMonitorAsync(
            path: "pay?token=in-the-query", failures: 1, headers: MonitorHeader.Secret("X-Token", new ProtectedValue("v1:k:secret-cipher")));
        await CheckAsync(monitor, Down);

        var delivery = Assert.Single(await DeliveriesAsync());
        var incident = Assert.Single(await IncidentsAsync());
        using var json = JsonDocument.Parse(delivery.Payload);
        var root = json.RootElement;
        Assert.Equal(
            "createdAt,deliveryId,event,incident,monitor,organization,version",
            string.Join(',', root.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));
        Assert.Equal((1, delivery.Id, "Opened"), (root.GetProperty("version").GetInt32(), root.GetProperty("deliveryId").GetGuid(), root.GetProperty("event").GetString()));
        var part = root.GetProperty("incident");
        Assert.Equal(
            "cause,failedChecks,id,lastStatusCode,resolvedAt,startedAt,status",
            string.Join(',', part.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));
        Assert.Equal((incident.Id, "Open", "UnexpectedStatus", 503, 1), (part.GetProperty("id").GetGuid(), part.GetProperty("status").GetString(), part.GetProperty("cause").GetString(), part.GetProperty("lastStatusCode").GetInt32(), part.GetProperty("failedChecks").GetInt32()));
        Assert.Equal(JsonValueKind.Null, part.GetProperty("resolvedAt").ValueKind);
        Assert.Equal($"{{\"id\": \"{monitor}\", \"url\": \"https://example.com/pay\", \"name\": \"M\"}}", root.GetProperty("monitor").GetRawText());
        Assert.Equal((OrganizationId, "Org"), (root.GetProperty("organization").GetProperty("id").GetGuid(), root.GetProperty("organization").GetProperty("name").GetString()));
        Assert.All(new[] { "in-the-query", "X-Token", "secret-cipher", "cipher" }, s => Assert.DoesNotContain(s, delivery.Payload, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_checks_are_counted_and_recovery_resolves_it()
    {
        var channel = await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        await CheckAsync(monitor, Down);
        await CheckAsync(monitor, Failure);
        await CheckAsync(monitor, Down);
        Assert.Equal(StateTransition.None, (await CheckAsync(monitor, Success)).Transition);
        Assert.True(Assert.Single(await IncidentsAsync()).IsOpen);
        Assert.Equal(StateTransition.Recovered, (await CheckAsync(monitor, Success)).Transition);

        var incident = Assert.Single(await IncidentsAsync());
        Assert.Equal((IncidentStatus.Resolved, ResolvedReason.Recovered, 3), (incident.Status, incident.ResolvedReason, incident.FailedChecks));
        Assert.NotNull(incident.ResolvedAt);
        var deliveries = await DeliveriesAsync();
        Assert.Equal([(AlertEvent.Opened, channel), (AlertEvent.Resolved, channel)], deliveries.Select(d => (d.Event, d.ChannelId!.Value)));
        using var json = JsonDocument.Parse(deliveries[1].Payload);
        Assert.Equal(("Resolved", 3), (json.RootElement.GetProperty("incident").GetProperty("status").GetString(), json.RootElement.GetProperty("incident").GetProperty("failedChecks").GetInt32()));
        Assert.Equal(JsonValueKind.String, json.RootElement.GetProperty("incident").GetProperty("resolvedAt").ValueKind);
    }

    [Fact]
    public async Task Every_outage_has_its_own_incident()
    {
        await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        for (var i = 0; i < 2; i++)
        {
            await CheckAsync(monitor, Down);
            await CheckAsync(monitor, Success);
            await CheckAsync(monitor, Success);
        }

        Assert.Equal(2, (await IncidentsAsync()).Count(i => !i.IsOpen));
        Assert.Equal(
            [AlertEvent.Opened, AlertEvent.Resolved, AlertEvent.Opened, AlertEvent.Resolved], (await DeliveriesAsync()).Select(d => d.Event));
    }

    [Fact]
    public async Task Without_channels_the_incident_still_opens()
    {
        var monitor = await NewMonitorAsync(failures: 1);
        await CheckAsync(monitor, Down);
        Assert.Single(await IncidentsAsync());
        Assert.Empty(await DeliveriesAsync());
    }

    [Fact]
    public async Task A_channel_gets_the_monitors_of_its_scope_while_it_is_enabled()
    {
        var other = await NewOrganizationAsync();
        var (chosen, ignored) = (await NewMonitorAsync(2, failures: 1), await NewMonitorAsync(1, failures: 1));
        var all = await NewChannelAsync();
        var selected = await NewChannelAsync(ChannelScope.Selected);
        var alsoSelected = await NewChannelAsync(); // a selection of a channel for all monitors does not double it
        await NewChannelAsync(enabled: false);
        await NewChannelAsync(organization: other);
        await SelectAsync(chosen, selected);
        await SelectAsync(chosen, alsoSelected);

        await CheckAsync(chosen, Down);
        Assert.Equal(new[] { all, selected, alsoSelected }.Order(), (await DeliveriesAsync()).Select(d => d.ChannelId!.Value).Order());

        await CheckAsync(ignored, Down);
        Assert.Equal(new[] { all, alsoSelected }.Order(), (await DeliveriesAsync()).Skip(3).Select(d => d.ChannelId!.Value).Order());
        Assert.Empty(await DeliveriesAsync(other));
    }

    public static TheoryData<CheckErrorType> ErrorTypes() => [.. Enum.GetValues<CheckErrorType>()];

    [Theory]
    [MemberData(nameof(ErrorTypes))]
    public async Task Only_failures_of_the_target_open_and_extend_incidents(CheckErrorType type)
    {
        await NewChannelAsync();
        // Its own expectation: AffectsState is what is tested here.
        var concernsTarget = type is not (CheckErrorType.InternalError or CheckErrorType.ConfigurationError);
        var outcome = CheckOutcome.Failed(new CheckFailure(type, "x"));
        var up = await NewMonitorAsync(failures: 1);
        await CheckAsync(up, outcome);
        Assert.Equal(concernsTarget ? 1 : 0, (await IncidentsAsync()).Count);
        Assert.Equal(concernsTarget ? 1 : 0, (await DeliveriesAsync()).Count(d => d.Event == AlertEvent.Opened));

        var down = await NewMonitorAsync(failures: 1);
        await CheckAsync(down, Down);
        await CheckAsync(down, outcome);
        var incident = (await IncidentsAsync()).Single(i => i.MonitorId == down);
        Assert.Equal((true, concernsTarget ? 2 : 1), (incident.IsOpen, incident.FailedChecks));
    }

    [Fact]
    public async Task A_monitor_that_is_down_without_an_incident_recovers_silently()
    {
        // From before incidents existed.
        await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        await SqlAsync("UPDATE monitors SET state = 'Down', consecutive_failures = 5 WHERE id = @id", ("id", monitor));
        await CheckAsync(monitor, Down);
        await CheckAsync(monitor, Success);
        Assert.Equal(StateTransition.Recovered, (await CheckAsync(monitor, Success)).Transition);
        Assert.Empty(await IncidentsAsync());
        Assert.Empty(await DeliveriesAsync());
    }

    [Fact]
    public async Task An_open_incident_is_extended_and_a_channel_is_not_told_twice()
    {
        var first = await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        await CheckAsync(monitor, Down);
        // Cannot happen through the flow: the state is Up although an incident is open.
        await SqlAsync("UPDATE monitors SET state = 'Up', consecutive_failures = 0 WHERE id = @id", ("id", monitor));
        var second = await NewChannelAsync();

        Assert.Equal(StateTransition.WentDown, (await CheckAsync(monitor, Down)).Transition);

        Assert.Equal(2, Assert.Single(await IncidentsAsync()).FailedChecks);
        Assert.Equal(new[] { first, second }.Order(), (await DeliveriesAsync()).Select(d => d.ChannelId!.Value).Order());
    }

    [Theory]
    [InlineData("alert_deliveries")]
    [InlineData("incidents")]
    [InlineData("check_results")]
    public async Task A_failure_anywhere_leaves_nothing_behind(string table)
    {
        await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        await SqlAsync($"ALTER TABLE {table} ADD CONSTRAINT refuse CHECK (false) NOT VALID");
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => CheckAsync(monitor, Down));

        Assert.Empty(await IncidentsAsync());
        Assert.Empty(await DeliveriesAsync());
        Assert.Equal(0, await CountAsync("check_results"));
        Assert.Equal(MonitorState.Unknown, (await ReadAsync(monitor)).State);

        await SqlAsync($"ALTER TABLE {table} DROP CONSTRAINT refuse");
        await SqlAsync("UPDATE monitors SET lease_owner = NULL, lease_until = NULL");
        await CheckAsync(monitor, Down);
        Assert.Single(await IncidentsAsync());
        Assert.Single(await DeliveriesAsync());
    }

    [Fact]
    public async Task Incidents_and_deliveries_go_with_the_monitor()
    {
        await NewChannelAsync();
        var (gone, stays) = (await NewMonitorAsync(2, failures: 1), await NewMonitorAsync(1, failures: 1));
        await CheckAsync(gone, Down);
        await CheckAsync(stays, Down);
        await InTenantAsync(OrganizationId, db => db.Monitors.Where(m => m.Id == gone).ExecuteDeleteAsync(Ct));
        Assert.Equal(stays, Assert.Single(await IncidentsAsync()).MonitorId);
        Assert.Single(await DeliveriesAsync());

        await SqlAsync("DELETE FROM organizations WHERE id = @id", ("id", OrganizationId));
        foreach (var table in new[] { "incidents", "alert_deliveries", "alert_channels", "monitor_alert_channels" })
        {
            Assert.Equal(0, await CountAsync(table));
        }
    }

    [Fact]
    public async Task Selections_go_with_the_channel_and_deliveries_stay()
    {
        var channel = await NewChannelAsync(ChannelScope.Selected);
        var monitor = await NewMonitorAsync(failures: 1);
        await SelectAsync(monitor, channel);
        await CheckAsync(monitor, Down);
        Assert.Single(await DeliveriesAsync());
        await InTenantAsync(OrganizationId, db => db.AlertChannels.ExecuteDeleteAsync(Ct));
        Assert.Null(Assert.Single(await DeliveriesAsync()).ChannelId);
        Assert.Equal(0, await CountAsync("monitor_alert_channels"));
        Assert.Single(await IncidentsAsync());
    }

    [Fact]
    public async Task The_indexes_are_there()
    {
        async Task<string> Index(string name) => (string)(await SqlAsync("SELECT indexdef FROM pg_indexes WHERE indexname = @n", ("n", name)))!;
        Assert.Contains("UNIQUE INDEX ix_incidents_open ON public.incidents USING btree (monitor_id) WHERE ((status)::text = 'Open'::text)", await Index("ix_incidents_open"), StringComparison.Ordinal);
        Assert.Contains("(next_attempt_at) WHERE ((status)::text = ANY", await Index("ix_alert_deliveries_due"), StringComparison.Ordinal);
        Assert.Contains("UNIQUE", await Index("ix_alert_deliveries_incident_id_channel_id_event"), StringComparison.Ordinal);
        Assert.Equal(0L, await SqlAsync("""
            SELECT count(*) FROM pg_constraint
            WHERE contype = 'f' AND confrelid = 'organizations'::regclass AND conrelid IN ('incidents'::regclass, 'alert_deliveries'::regclass)
            """));
    }
}

[Collection(PostgresCollection.Name)]
public sealed class IncidentConcurrencyTests(PostgresFixture postgres) : IncidentTest(postgres)
{
    [Fact]
    public async Task Parallel_completions_open_exactly_one_incident()
    {
        await NewChannelAsync();
        for (var round = 0; round < 5; round++)
        {
            var monitor = await NewMonitorAsync(failures: 1);
            var node = NewNode();
            await ClaimAsync(node);
            var completions = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => CompleteAsync(node, monitor, Down)));
            Assert.Single(completions, c => c.Transition == StateTransition.WentDown);
            Assert.Single(await IncidentsAsync(), i => i.MonitorId == monitor);
        }

        Assert.Equal(5, (await DeliveriesAsync()).Count);
    }

    [Fact]
    public async Task A_replay_of_the_same_completion_changes_nothing()
    {
        await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        var node = NewNode();
        await ClaimAsync(node);
        var version = (await ReadAsync(monitor)).SettingsVersion;
        Assert.Equal(CompletionStatus.Recorded, (await CompleteAsync(node, monitor, Down, version)).Status);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(CompletionStatus.LeaseLost, (await CompleteAsync(node, monitor, Down, version)).Status);
        }

        Assert.Equal(1, Assert.Single(await IncidentsAsync()).FailedChecks);
        Assert.Single(await DeliveriesAsync());
    }

    [Fact]
    public async Task The_database_refuses_a_second_open_incident()
    {
        var monitor = await NewMonitorAsync(failures: 1);
        await CheckAsync(monitor, Down);
        const string Copy = """
            INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, cause, failed_checks)
            SELECT gen_random_uuid(), organization_id, monitor_id, @status, started_at, cause, 1 FROM incidents LIMIT 1
            """;
        var error = await Assert.ThrowsAsync<PostgresException>(() => SqlAsync(Copy, ("status", "Open")));
        Assert.Equal((PostgresErrorCodes.UniqueViolation, "ix_incidents_open"), (error.SqlState, error.ConstraintName));
        await SqlAsync(Copy, ("status", "Resolved")); // any number of those
        await SqlAsync(Copy, ("status", "Resolved"));
    }

    [Fact]
    public async Task The_database_refuses_the_same_event_for_a_channel_twice_but_not_tests()
    {
        var channel = await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        await CheckAsync(monitor, Down);
        const string Copy = """
            INSERT INTO alert_deliveries (id, organization_id, incident_id, channel_id, event, payload, status, attempts, next_attempt_at, created_at)
            SELECT gen_random_uuid(), organization_id, incident_id, channel_id, event, payload, status, 0, next_attempt_at, created_at FROM alert_deliveries LIMIT 1
            """;
        var error = await Assert.ThrowsAsync<PostgresException>(() => SqlAsync(Copy));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);

        for (var i = 0; i < 2; i++)
        {
            await SqlAsync(
                "INSERT INTO alert_deliveries (id, organization_id, channel_id, event, payload, status, attempts, next_attempt_at, created_at) VALUES (gen_random_uuid(), @o, @c, 'Test', '{}', 'Pending', 0, now(), now())",
                ("o", OrganizationId),
                ("c", channel));
        }

        var both = await Assert.ThrowsAsync<PostgresException>(() => SqlAsync(
            "INSERT INTO alert_deliveries (id, organization_id, channel_id, recipient_user_id, event, payload, status, attempts, next_attempt_at, created_at) VALUES (gen_random_uuid(), @o, @c, gen_random_uuid(), 'Test', '{}', 'Pending', 0, now(), now())",
            ("o", OrganizationId),
            ("c", channel)));
        Assert.Equal("ck_alert_deliveries_recipient", both.ConstraintName);
        var nobody = await Assert.ThrowsAsync<PostgresException>(() => SqlAsync(
            "INSERT INTO alert_deliveries (id, organization_id, event, payload, status, attempts, next_attempt_at, created_at) VALUES (gen_random_uuid(), @o, 'Test', '{}', 'Pending', 0, now(), now())",
            ("o", OrganizationId)));
        Assert.Equal("ck_alert_deliveries_recipient", nobody.ConstraintName);
        var noOrganization = await Assert.ThrowsAsync<PostgresException>(() => SqlAsync("UPDATE alert_deliveries SET organization_id = NULL"));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, noOrganization.SqlState);
    }

    /// <summary>Changes of the API lock the organization and then the monitor. A completion must not wait for the organization.</summary>
    [Fact]
    public async Task A_completion_does_not_need_the_row_of_the_organization()
    {
        await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        var node = NewNode();
        await ClaimAsync(node);
        await InTenantAsync(OrganizationId, async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM organizations WHERE id = {OrganizationId} FOR UPDATE", Ct);
            await CompleteAsync(node, monitor, Down).WaitAsync(TimeSpan.FromSeconds(5), Ct);
            await transaction.RollbackAsync(Ct);
            return true;
        });
        Assert.Single(await IncidentsAsync());
        Assert.Single(await DeliveriesAsync());
    }
}

[Collection(PostgresCollection.Name)]
public sealed class PauseIncidentTests(PostgresFixture postgres) : IncidentTest(postgres)
{
    /// <summary>Pauses like the use case does: the row lock first, then the incident, in one transaction.</summary>
    private async Task PauseAsync(Guid monitor)
    {
        await using var scope = NewNode().Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(OrganizationId, OrganizationRole.Owner);
        var services = scope.ServiceProvider;
        await services.GetRequiredService<IUnitOfWork>().InTransactionAsync(
            async () =>
            {
                Assert.True(await services.GetRequiredService<IMonitorLock>().LockAsync(monitor, Ct));
                var entity = (await services.GetRequiredService<ICheckStore>().FindAsync(monitor, Ct))!;
                Assert.True(entity.Pause(Now));
                await services.GetRequiredService<IncidentTracker>().PauseAsync(entity, Now, Ct);
                return true;
            },
            Ct);
    }

    [Fact]
    public async Task Pausing_resolves_the_incident_and_tells_nobody()
    {
        await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        await CheckAsync(monitor, Down);
        await PauseAsync(monitor);
        var incident = Assert.Single(await IncidentsAsync());
        Assert.Equal((IncidentStatus.Resolved, ResolvedReason.MonitorPaused), (incident.Status, incident.ResolvedReason));
        Assert.Equal([AlertEvent.Opened], (await DeliveriesAsync()).Select(d => d.Event));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_result_that_arrives_while_paused_opens_and_extends_nothing(bool wasDown)
    {
        await NewChannelAsync();
        var monitor = await NewMonitorAsync(failures: 1);
        if (wasDown)
        {
            await CheckAsync(monitor, Down);
            await SqlAsync("UPDATE monitors SET next_run_at = now() - interval '1 second'");
        }

        var node = NewNode();
        await ClaimAsync(node);
        await PauseAsync(monitor);
        var before = await DeliveriesAsync();

        Assert.Equal(new CheckCompletion(CompletionStatus.Recorded), await CompleteAsync(node, monitor, Down));

        var incidents = await IncidentsAsync();
        Assert.Equal(wasDown ? 1 : 0, incidents.Count);
        Assert.All(incidents, i => Assert.Equal((false, 1), (i.IsOpen, i.FailedChecks)));
        Assert.Equal(before.Count, (await DeliveriesAsync()).Count);
    }

    /// <summary>The check ends while somebody pauses. Whoever is first, no incident stays open on a paused monitor.</summary>
    [Fact]
    public async Task A_paused_monitor_never_keeps_an_open_incident()
    {
        await NewChannelAsync();
        for (var round = 0; round < 8; round++)
        {
            var monitor = await NewMonitorAsync(failures: 1);
            var node = NewNode();
            await ClaimAsync(node);
            await Task.WhenAll(CompleteAsync(node, monitor, Down), PauseAsync(monitor));
            Assert.DoesNotContain(await IncidentsAsync(), i => i.MonitorId == monitor && i.IsOpen);
        }
    }
}

[Collection(PostgresCollection.Name)]
public sealed class ConfigurationErrorNotificationTests(PostgresFixture postgres) : IncidentTest(postgres)
{
    private static CheckOutcome Unreadable { get; } =
        CheckOutcome.Failed(new CheckFailure(CheckErrorType.ConfigurationError, "Pingra could not read the monitor's secret settings."));

    /// <summary>Members need a user row.</summary>
    private async Task<Guid> NewMemberAsync(string role, Guid? organization = null)
    {
        var id = Guid.CreateVersion7();
        await SqlAsync(
            """
            INSERT INTO users (id, display_name, is_platform_admin, created_at, user_name, normalized_user_name, email, normalized_email, email_confirmed,
                               phone_number_confirmed, two_factor_enabled, lockout_enabled, access_failed_count)
            VALUES (@id, 'U', false, now(), @e, upper(@e), @e, upper(@e), true, false, false, true, 0)
            """,
            ("id", id),
            ("e", $"u{id:N}@example.com"));
        await SqlAsync(
            "INSERT INTO organization_members (organization_id, user_id, role, joined_at) VALUES (@o, @u, @r, now())",
            ("o", organization ?? OrganizationId),
            ("u", id),
            ("r", role));
        return id;
    }

    [Fact]
    public async Task Owners_and_admins_are_told_once_for_each_episode()
    {
        var other = await NewOrganizationAsync();
        var (owner, admin) = (await NewMemberAsync("Owner"), await NewMemberAsync("Admin"));
        await NewMemberAsync("Member");
        await NewMemberAsync("Viewer");
        await NewMemberAsync("Owner", other);
        await NewChannelAsync(); // channels are for incidents
        var monitor = await NewMonitorAsync(path: "x?token=in-the-query", failures: 1);

        await CheckAsync(monitor, Unreadable);
        await CheckAsync(monitor, Unreadable);
        await CheckAsync(monitor, Unreadable);

        var first = await DeliveriesAsync();
        Assert.Equal(new[] { owner, admin }.Order(), first.Select(d => d.RecipientUserId!.Value).Order());
        Assert.All(first, d =>
        {
            Assert.Equal((AlertEvent.ConfigurationError, monitor, DeliveryStatus.Pending), (d.Event, d.MonitorId, d.Status));
            Assert.Equal((null, null), (d.ChannelId, d.IncidentId));
            using var json = JsonDocument.Parse(d.Payload);
            Assert.Equal((d.Id, "ConfigurationError"), (json.RootElement.GetProperty("deliveryId").GetGuid(), json.RootElement.GetProperty("event").GetString()));
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("incident").ValueKind);
            Assert.DoesNotContain("in-the-query", d.Payload, StringComparison.Ordinal);
        });
        Assert.NotNull((await ReadAsync(monitor)).ConfigErrorNotifiedAt);
        Assert.Empty(await IncidentsAsync());

        await CheckAsync(monitor, Success);
        Assert.Null((await ReadAsync(monitor)).ConfigErrorNotifiedAt);
        var fixedOnes = (await DeliveriesAsync()).Where(d => d.Event == AlertEvent.ConfigurationFixed).ToList();
        Assert.Equal(new[] { owner, admin }.Order(), fixedOnes.Select(d => d.RecipientUserId!.Value).Order());
        Assert.All(fixedOnes, d =>
        {
            Assert.Equal((monitor, DeliveryStatus.Pending, null, null), (d.MonitorId, d.Status, d.ChannelId, d.IncidentId));
            using var json = JsonDocument.Parse(d.Payload);
            Assert.Equal("ConfigurationFixed", json.RootElement.GetProperty("event").GetString());
        });

        await CheckAsync(monitor, Success); // no second all-clear
        Assert.Equal(4, (await DeliveriesAsync()).Count);
        await CheckAsync(monitor, Unreadable);
        Assert.Equal(6, (await DeliveriesAsync()).Count);
        Assert.Empty(await DeliveriesAsync(other));
    }

    [Fact]
    public async Task Faults_of_pingra_do_not_end_an_episode()
    {
        await NewMemberAsync("Owner");
        var monitor = await NewMonitorAsync(failures: 1);
        for (var i = 0; i < 3; i++)
        {
            await CheckAsync(monitor, Unreadable);
            await CheckAsync(monitor, CheckOutcome.Broken);
        }

        Assert.Single(await DeliveriesAsync());
        Assert.NotNull((await ReadAsync(monitor)).ConfigErrorNotifiedAt);

        await CheckAsync(monitor, Failure); // the target failed, so the secrets could be read
        Assert.Null((await ReadAsync(monitor)).ConfigErrorNotifiedAt);
        await CheckAsync(monitor, CheckOutcome.Broken);
        await CheckAsync(monitor, Unreadable);
        Assert.Equal(3, (await DeliveriesAsync()).Count); // the first message, its all-clear, the second
    }

    [Fact]
    public async Task When_the_all_clear_cannot_be_written_the_episode_has_not_ended()
    {
        await NewMemberAsync("Owner");
        var monitor = await NewMonitorAsync();
        await CheckAsync(monitor, Unreadable);
        await SqlAsync("ALTER TABLE alert_deliveries ADD CONSTRAINT refuse CHECK (false) NOT VALID");
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => CheckAsync(monitor, Success));
        Assert.NotNull((await ReadAsync(monitor)).ConfigErrorNotifiedAt);
        Assert.Equal(1, await CountAsync("check_results"));
    }

    [Fact]
    public async Task Without_recipients_the_episode_still_counts()
    {
        var monitor = await NewMonitorAsync();
        await CheckAsync(monitor, Unreadable);
        Assert.Empty(await DeliveriesAsync());
        Assert.NotNull((await ReadAsync(monitor)).ConfigErrorNotifiedAt);
    }

    [Fact]
    public async Task When_the_message_cannot_be_written_the_episode_has_not_begun()
    {
        await NewMemberAsync("Owner");
        var monitor = await NewMonitorAsync();
        await SqlAsync("ALTER TABLE alert_deliveries ADD CONSTRAINT refuse CHECK (false) NOT VALID");
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => CheckAsync(monitor, Unreadable));
        Assert.Null((await ReadAsync(monitor)).ConfigErrorNotifiedAt);
        Assert.Equal(0, await CountAsync("check_results"));
    }

    [Fact]
    public async Task They_go_with_the_monitor()
    {
        await NewMemberAsync("Owner");
        var monitor = await NewMonitorAsync();
        await CheckAsync(monitor, Unreadable);
        await InTenantAsync(OrganizationId, db => db.Monitors.ExecuteDeleteAsync(Ct));
        Assert.Equal(0, await CountAsync("alert_deliveries"));
    }
}
