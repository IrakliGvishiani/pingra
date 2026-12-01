using System.Net;
using System.Text.Json;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Alerts;

[Collection(AccountsCollection.Name)]
public sealed class IncidentApiTests(AccountsFixture fixture) : ChannelApiTest(fixture)
{
    private static string Incidents(Guid org) => $"{Orgs}/{org}/incidents";

    private async Task<Guid> NewIncidentAsync(Guid org, string monitor, int minutesAgo, bool resolved = false)
    {
        var id = Guid.CreateVersion7();
        await SqlAsync(
            """
            INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, resolved_at, resolved_reason, cause, last_status_code, failed_checks)
            VALUES (@id, @o, @m, @s, now() - make_interval(mins => @a), CASE WHEN @s = 'Resolved' THEN now() END, CASE WHEN @s = 'Resolved' THEN 'Recovered' END,
                    'UnexpectedStatus', CASE WHEN @s = 'Resolved' THEN 503 END, 3)
            """,
            ("id", id),
            ("o", org),
            ("m", Guid.Parse(monitor)),
            ("s", resolved ? "Resolved" : "Open"),
            ("a", minutesAgo));
        return id;
    }

    private Task AddDeliveryAsync(Guid org, Guid incident, string? channel, string alertEvent, string status, int attempts, string? error) => SqlAsync(
        """
        INSERT INTO alert_deliveries (id, organization_id, incident_id, channel_id, event, payload, status, attempts, next_attempt_at, created_at, sent_at, last_error)
        VALUES (gen_random_uuid(), @o, @i, @c::uuid, @e, '{"secret":"payload-text"}', @s, @a, now(), clock_timestamp(), CASE WHEN @s = 'Sent' THEN now() END, @r::text)
        """,
        ("o", org),
        ("i", incident),
        ("c", (object?)channel ?? DBNull.Value),
        ("e", alertEvent),
        ("s", status),
        ("a", attempts),
        ("r", (object?)error ?? DBNull.Value));

    private static IEnumerable<Guid> Ids(ApiResponse response) => response.Json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid());

    [Fact]
    public async Task The_list_has_the_newest_first_filters_and_pages()
    {
        var (owner, org) = await NewProAsync();
        var (a, b) = (Id(await CreateAsync(org, owner, Valid("A"))), Id(await CreateAsync(org, owner, Valid("B"))));
        var oldest = await NewIncidentAsync(org, a, 30, resolved: true);
        var newest = await NewIncidentAsync(org, a, 10);
        var middle = await NewIncidentAsync(org, b, 20);

        var all = await GetAsync(Incidents(org), owner);
        Assert.Equal([newest, middle, oldest], Ids(all));
        Assert.Equal(
            "cause,failedChecks,id,lastStatusCode,monitorId,monitorName,resolvedAt,resolvedReason,startedAt,status", Names(all.Json.GetProperty("items")[0]));
        Assert.Equal("A", all.Json.GetProperty("items")[0].GetProperty("monitorName").GetString());
        Assert.Equal([newest, middle], Ids(await GetAsync($"{Incidents(org)}?status=Open", owner)));
        Assert.Equal([oldest], Ids(await GetAsync($"{Incidents(org)}?status=Resolved", owner)));
        Assert.Equal([middle], Ids(await GetAsync($"{Incidents(org)}?monitorId={b}", owner)));
        Assert.Equal([oldest], Ids(await GetAsync($"{Incidents(org)}?monitorId={a}&status=Resolved", owner)));
        Assert.Empty(Ids(await GetAsync($"{Incidents(org)}?monitorId={Guid.NewGuid()}", owner)));
        var page = await GetAsync($"{Incidents(org)}?page=2&pageSize=2", owner);
        Assert.Equal((3, 2), (page.Json.GetProperty("totalCount").GetInt32(), page.Json.GetProperty("pageSize").GetInt32()));
        Assert.Equal([oldest], Ids(page));
        foreach (var query in new[] { "status=open", "status=1", "pageSize=101", "page=0" })
        {
            AssertProblem(await GetAsync($"{Incidents(org)}?{query}", owner), HttpStatusCode.BadRequest, "validation_failed");
        }
    }

    [Fact]
    public async Task One_incident_has_its_messages_with_channel_status_and_reason()
    {
        var (owner, org) = await NewProAsync();
        var monitor = Id(await CreateAsync(org, owner));
        var incident = await NewIncidentAsync(org, monitor, 5, resolved: true);
        var other = await NewIncidentAsync(org, monitor, 50, resolved: true);
        var (channel, _) = await CreateHookAsync(org, owner);
        await AddDeliveryAsync(org, incident, channel, "Opened", "Sent", 2, null);
        await AddDeliveryAsync(org, incident, channel, "Resolved", "Failed", 1, "status_503");
        await AddDeliveryAsync(org, incident, null, "Opened", "Dead", 0, "channel_deleted");
        await AddDeliveryAsync(org, other, channel, "Opened", "Sent", 1, null);

        var response = await GetAsync($"{Incidents(org)}/{incident}", owner);
        Assert.Equal("deliveries,incident", Names(response.Json));
        Assert.Equal((incident, "Recovered", 503), (response.Json.GetProperty("incident").GetProperty("id").GetGuid(), response.Json.GetProperty("incident").GetProperty("resolvedReason").GetString(), response.Json.GetProperty("incident").GetProperty("lastStatusCode").GetInt32()));
        var deliveries = response.Json.GetProperty("deliveries").EnumerateArray().ToList();
        Assert.Equal("attempts,channelId,channelName,channelType,createdAt,event,id,lastError,nextAttemptAt,sentAt,status", Names(deliveries[0]));
        Assert.Equal(
            ["Hook Webhook Opened Sent 2 - sent", "Hook Webhook Resolved Failed 1 status_503 next", "- - Opened Dead 0 channel_deleted"],
            deliveries.Select(d => string.Join(' ', new[]
            {
                d.GetProperty("channelName").GetString() ?? "-", d.GetProperty("channelType").GetString() ?? "-", d.GetProperty("event").GetString(),
                d.GetProperty("status").GetString(), d.GetProperty("attempts").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture),
                d.GetProperty("lastError").GetString() ?? "-",
                d.GetProperty("sentAt").ValueKind == JsonValueKind.Null ? null : "sent",
                d.GetProperty("nextAttemptAt").ValueKind == JsonValueKind.Null ? null : "next",
            }.Where(s => s is not null))));
        Assert.DoesNotContain("payload", response.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Admin")]
    [InlineData("Member")]
    [InlineData("Viewer")]
    public async Task Every_member_reads_them(string role)
    {
        var (owner, org) = await NewProAsync();
        var user = role == "Owner" ? owner : await NewMemberAsync(org, owner, role);
        var incident = await NewIncidentAsync(org, Id(await CreateAsync(org, owner)), 1);
        Assert.Equal([incident], Ids(await GetAsync(Incidents(org), user)));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Incidents(org)}/{incident}", user)).Status);
    }

    [Fact]
    public async Task Incidents_of_another_organization_do_not_exist()
    {
        var (victim, victimOrg) = await NewProAsync();
        var monitor = Id(await CreateAsync(victimOrg, victim));
        var incident = await NewIncidentAsync(victimOrg, monitor, 1);
        var (attacker, org) = await NewProAsync();
        AssertProblem(await GetAsync($"{Incidents(org)}/{incident}", attacker), HttpStatusCode.NotFound, "incident_not_found");
        Assert.Empty(Ids(await GetAsync(Incidents(org), attacker)));
        Assert.Empty(Ids(await GetAsync($"{Incidents(org)}?monitorId={monitor}", attacker)));
        AssertProblem(await GetAsync($"{Incidents(victimOrg)}/{incident}", attacker), HttpStatusCode.NotFound, "not_found");
        AssertProblem(await GetAsync($"{Incidents(org)}/{Guid.NewGuid()}", attacker), HttpStatusCode.NotFound, "incident_not_found");
    }

    [Fact]
    public async Task Monitors_show_their_open_incident()
    {
        var (owner, org) = await NewProAsync();
        var path = $"{Root(org)}/{Id(await CreateAsync(org, owner))}";
        var other = Id(await CreateAsync(org, owner, Valid("Other")));
        await NewIncidentAsync(org, path.Split('/')[^1], 60, resolved: true);
        string? Open(JsonElement m) => m.GetProperty("openIncidentId").GetString();
        Assert.Null(Open((await GetAsync(path, owner)).Json));

        var incident = (await NewIncidentAsync(org, path.Split('/')[^1], 1)).ToString();
        Assert.Equal(incident, Open((await GetAsync(path, owner)).Json));
        Assert.Equal(incident, Open((await PatchAsync(path, new { name = "New" }, owner)).Json));
        Assert.Equal(incident, Open((await PostAsync($"{path}/check-now", user: owner)).Json));
        var list = (await GetAsync(Root(org), owner)).Json.GetProperty("items").EnumerateArray().ToDictionary(m => m.GetProperty("id").GetString()!, Open);
        Assert.Equal((incident, null), (list[path.Split('/')[^1]], list[other]));

        // Pausing resolves it in the same request.
        Assert.Null(Open((await PostAsync($"{path}/pause", user: owner)).Json));
        Assert.Null(Open((await PostAsync($"{path}/resume", user: owner)).Json));
        Assert.Null(Open((await GetAsync(path, owner)).Json));
    }

    [Fact]
    public async Task Monitors_say_when_their_secrets_have_to_be_entered_again()
    {
        var (owner, org) = await NewProAsync();
        var path = $"{Root(org)}/{Id(await CreateAsync(org, owner))}";
        await CreateAsync(org, owner, Valid("Other"));
        async Task<(bool One, int InList, int Summary)> Read()
        {
            var list = (await GetAsync(Root(org), owner)).Json;
            return ((await GetAsync(path, owner)).Json.GetProperty("needsSecretReentry").GetBoolean(),
                list.GetProperty("items").EnumerateArray().Count(m => m.GetProperty("needsSecretReentry").GetBoolean()),
                list.GetProperty("summary").GetProperty("needsSecretReentry").GetInt32());
        }

        Assert.Equal((false, 0, 0), await Read());
        await SqlAsync("UPDATE monitors SET config_error_notified_at = now() WHERE id = @id", ("id", Guid.Parse(path.Split('/')[^1])));
        Assert.Equal((true, 1, 1), await Read());
    }
}
