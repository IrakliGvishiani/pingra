using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Alerts;
using Pingra.Domain.Organizations;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Alerts;

/// <summary>The endpoints: status codes, shapes, roles. The rules behind them are tested with the use cases.</summary>
public abstract class ChannelApiTest(AccountsFixture fixture) : ChannelsTest(fixture)
{
    protected const string Url = "https://hooks.example.com/T0/secret-path?token=secret";

    protected static string Channels(Guid org) => $"{Orgs}/{org}/channels";

    protected static object Webhook(string name = "Hook", string target = Url) => new { type = "Webhook", name, target };

    protected async Task<(string Id, string Secret)> CreateHookAsync(Guid org, TestUser user)
    {
        var created = await PostAsync(Channels(org), Webhook(), user);
        Assert.True(created.Status == HttpStatusCode.Created, created.Body);
        return (created.Json.GetProperty("channel").GetProperty("id").GetString()!, created.Text("signingSecret"));
    }

    protected Task<ApiResponse> PutAsync(string path, object body, TestUser user) => SendAsync(HttpMethod.Put, path, body, user.AccessToken);

    protected static string Names(JsonElement element) =>
        string.Join(',', element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
}

[Collection(AccountsCollection.Name)]
public sealed class ChannelEndpointTests(AccountsFixture fixture) : ChannelApiTest(fixture)
{
    [Fact]
    public async Task Creating_a_webhook_returns_the_channel_and_the_secret_once()
    {
        var (owner, org) = await NewProAsync();
        var created = await PostAsync(Channels(org), Webhook(), owner);

        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.Equal("channel,signingSecret", Names(created.Json));
        var channel = created.Json.GetProperty("channel");
        Assert.Equal("createdAt,hasSecret,id,isEnabled,isTargetMasked,lastTest,monitorIds,name,scope,target,type,updatedAt", Names(channel));
        Assert.Equal($"{Channels(org)}/{channel.GetProperty("id").GetString()}", created.Headers.Location!.ToString());
        Assert.True(created.Headers.CacheControl!.NoStore);
        Assert.Equal(
            ("Webhook", "https://hooks.example.com/…", true, "AllMonitors"),
            (channel.GetProperty("type").GetString(), channel.GetProperty("target").GetString(), channel.GetProperty("isEnabled").GetBoolean(), channel.GetProperty("scope").GetString()));
        Assert.Equal((JsonValueKind.Null, 0), (channel.GetProperty("lastTest").ValueKind, channel.GetProperty("monitorIds").GetArrayLength()));
    }

    [Fact]
    public async Task No_later_answer_contains_the_secret_or_the_url()
    {
        var (owner, org) = await NewProAsync();
        var (id, secret) = await CreateHookAsync(org, owner);
        var path = $"{Channels(org)}/{id}";
        var answers = new[]
        {
            await GetAsync(path, owner),
            await GetAsync(Channels(org), owner),
            await PatchAsync(path, new { name = "New" }, owner),
            await PostAsync($"{path}/test", user: owner),
            await GetAsync(path, owner),
            await PostAsync($"{path}/rotate-secret", user: owner),
        };
        Assert.All(answers, a =>
        {
            Assert.True((int)a.Status < 300, a.Body);
            Assert.All(new[] { secret, "/T0", "secret-path", "token=", "v1:" }, s => Assert.DoesNotContain(s, a.Body, StringComparison.Ordinal));
        });
        Assert.All(answers[..^1], a => Assert.DoesNotContain("signingSecret", a.Body, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rotating_returns_a_new_secret_that_must_not_be_stored()
    {
        var (owner, org) = await NewProAsync();
        var (id, secret) = await CreateHookAsync(org, owner);
        var rotated = await PostAsync($"{Channels(org)}/{id}/rotate-secret", user: owner);
        Assert.Equal((HttpStatusCode.OK, true), (rotated.Status, rotated.Headers.CacheControl!.NoStore));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", rotated.Text("signingSecret"));
        Assert.NotEqual(secret, rotated.Text("signingSecret"));
        var mail = await PostAsync(Channels(org), new { type = "Email", name = "Mail", target = owner.Email }, owner);
        AssertProblem(
            await PostAsync($"{Channels(org)}/{mail.Json.GetProperty("channel").GetProperty("id").GetString()}/rotate-secret", user: owner),
            HttpStatusCode.Conflict,
            "channel_has_no_secret");
    }

    [Fact]
    public async Task A_patch_changes_what_was_sent()
    {
        var (owner, org) = await NewProAsync();
        var path = $"{Channels(org)}/{(await CreateHookAsync(org, owner)).Id}";
        var patched = await PatchAsync(path, new { name = "New", isEnabled = false, target = "" }, owner);
        Assert.Equal(("New", false, "https://hooks.example.com/…"), (patched.Text("name"), patched.Json.GetProperty("isEnabled").GetBoolean(), patched.Text("target")));
        Assert.Equal("https://other.example.com/…", (await PatchAsync(path, new { target = "https://other.example.com/x" }, owner)).Text("target"));
        var refused = await PatchAsync(path, new { target = "http://other.example.com/x" }, owner);
        AssertProblem(refused, HttpStatusCode.BadRequest, "validation_failed");
        Assert.Contains("scheme_not_allowed", refused.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Email_goes_to_members_only()
    {
        var (owner, org) = await NewProAsync();
        var outsider = await NewUserAsync();
        var refused = await PostAsync(Channels(org), new { type = "Email", name = "Mail", target = outsider.Email }, owner);
        AssertProblem(refused, HttpStatusCode.BadRequest, "validation_failed");
        Assert.Contains("target_not_a_member", refused.Body, StringComparison.Ordinal);
        var created = await PostAsync(Channels(org), new { type = "Email", name = "Mail", target = owner.Email }, owner);
        Assert.Equal((HttpStatusCode.Created, JsonValueKind.Null), (created.Status, created.Json.GetProperty("signingSecret").ValueKind));
        Assert.Equal(owner.Email, created.Json.GetProperty("channel").GetProperty("target").GetString());
    }

    [Fact]
    public async Task Deleting()
    {
        var (owner, org) = await NewProAsync();
        var path = $"{Channels(org)}/{(await CreateHookAsync(org, owner)).Id}";
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(path, owner)).Status);
        AssertProblem(await GetAsync(path, owner), HttpStatusCode.NotFound, "channel_not_found");
        AssertProblem(await DeleteAsync(path, owner), HttpStatusCode.NotFound, "channel_not_found");
        AssertProblem(await PostAsync($"{path}/test", user: owner), HttpStatusCode.NotFound, "channel_not_found");
    }

    [Fact]
    public async Task The_plan_limit_is_a_problem_with_numbers()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await CreateHookAsync(org, owner);
        var refused = await PostAsync(Channels(org), Webhook(), owner);
        AssertProblem(refused, HttpStatusCode.Forbidden, "plan_limit_reached");
        Assert.Equal((1, 1), (refused.Json.GetProperty("limit").GetInt32(), refused.Json.GetProperty("usage").GetInt32()));
    }

    [Fact]
    public async Task The_list_is_paged_and_ordered_by_name()
    {
        var (owner, org) = await NewProAsync();
        foreach (var name in new[] { "b", "c", "a" })
        {
            await PostAsync(Channels(org), Webhook(name), owner);
        }

        var page = (await GetAsync($"{Channels(org)}?page=2&pageSize=2", owner)).Json;
        Assert.Equal((3, 2, "c"), (page.GetProperty("totalCount").GetInt32(), page.GetProperty("page").GetInt32(), Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("name").GetString()));
        AssertProblem(await GetAsync($"{Channels(org)}?pageSize=101", owner), HttpStatusCode.BadRequest, "validation_failed");
    }

    [Theory]
    [InlineData("Owner", true)]
    [InlineData("Admin", true)]
    [InlineData("Member", false)]
    [InlineData("Viewer", false)]
    public async Task Owners_and_admins_manage_and_everybody_reads(string role, bool manages)
    {
        var (owner, org) = await NewProAsync();
        var user = role == "Owner" ? owner : await NewMemberAsync(org, owner, role);
        var (id, _) = await CreateHookAsync(org, owner);
        var mail = (await PostAsync(Channels(org), new { type = "Email", name = "Mail", target = owner.Email }, owner)).Json.GetProperty("channel").GetProperty("id").GetString();
        var path = $"{Channels(org)}/{id}";

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(Channels(org), user)).Status);
        Assert.Equal("https://hooks.example.com/…", (await GetAsync(path, user)).Text("target"));
        Assert.Equal(manages ? owner.Email : owner.Email[..1] + "***@example.com", (await GetAsync($"{Channels(org)}/{mail}", user)).Text("target"));

        var answers = new[]
        {
            await PostAsync(Channels(org), Webhook(), user),
            await PatchAsync(path, new { name = "New" }, user),
            await PostAsync($"{path}/test", user: user),
            await PostAsync($"{path}/rotate-secret", user: user),
            await DeleteAsync(path, user),
        };
        Assert.All(answers, a => Assert.True(manages ? (int)a.Status < 300 : a.Status == HttpStatusCode.Forbidden, $"{a.Status} {a.Body}"));
        Assert.Equal(manages ? 2 : 2, (await GetAsync(Channels(org), owner)).Json.GetProperty("totalCount").GetInt32());
        Assert.Equal(manages ? HttpStatusCode.NotFound : HttpStatusCode.OK, (await GetAsync(path, owner)).Status);
    }

    [Fact]
    public async Task The_monitors_of_a_channel_can_be_chosen_with_it()
    {
        var (owner, org) = await NewProAsync();
        var (a, b) = (Id(await CreateAsync(org, owner)), Id(await CreateAsync(org, owner)));
        var created = await PostAsync(Channels(org), new { type = "Webhook", name = "Hook", target = Url, scope = "Selected", monitorIds = new[] { a, b, a } }, owner);
        var channel = created.Json.GetProperty("channel");
        var path = $"{Channels(org)}/{channel.GetProperty("id").GetString()}";
        string[] Ids(JsonElement c) => [.. c.GetProperty("monitorIds").EnumerateArray().Select(i => i.GetString()!).Order(StringComparer.Ordinal)];
        Assert.Equal(new[] { a, b }.Order(StringComparer.Ordinal), Ids(channel));
        Assert.Equal([b], Ids((await PatchAsync(path, new { monitorIds = new[] { b } }, owner)).Json));
        Assert.Equal([b], Ids((await PatchAsync(path, new { name = "x" }, owner)).Json));
        Assert.Equal([b], Ids((await GetAsync(Channels(org), owner)).Json.GetProperty("items")[0]));

        var other = await NewProAsync();
        var foreign = Id(await CreateAsync(other.Org, other.Owner));
        var refused = await PatchAsync(path, new { name = "y", monitorIds = new[] { foreign } }, owner);
        AssertProblem(refused, HttpStatusCode.BadRequest, "validation_failed");
        Assert.Contains("invalid_value", refused.Body, StringComparison.Ordinal);
        Assert.Equal(("x", 1), ((await GetAsync(path, owner)).Text("name"), Ids((await GetAsync(path, owner)).Json).Length));
        Assert.Empty(Ids((await PatchAsync(path, new { monitorIds = Array.Empty<string>() }, owner)).Json));
    }
}

[Collection(AccountsCollection.Name)]
public sealed class ChannelTestMessageTests(AccountsFixture fixture) : ChannelApiTest(fixture)
{
    [Fact]
    public async Task A_test_is_queued_and_the_channel_shows_what_became_of_it()
    {
        var (owner, org) = await NewProAsync();
        var (id, _) = await CreateHookAsync(org, owner);
        var path = $"{Channels(org)}/{id}";
        var queued = await PostAsync($"{path}/test", user: owner);

        Assert.Equal(HttpStatusCode.Accepted, queued.Status);
        Assert.Equal("attempts,id,lastError,nextAttemptAt,requestedAt,sentAt,status", Names(queued.Json));
        Assert.Equal(("Pending", 0), (queued.Text("status"), queued.Json.GetProperty("attempts").GetInt32()));
        var payload = (string)(await SqlAsync("SELECT payload::text FROM alert_deliveries WHERE id = @id AND event = 'Test' AND channel_id = @c AND incident_id IS NULL", ("id", Guid.Parse(queued.Text("id"))), ("c", Guid.Parse(id))))!;
        using var json = JsonDocument.Parse(payload);
        Assert.Equal((queued.Text("id"), "Test"), (json.RootElement.GetProperty("deliveryId").GetString(), json.RootElement.GetProperty("event").GetString()));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (json.RootElement.GetProperty("incident").ValueKind, json.RootElement.GetProperty("monitor").ValueKind));
        Assert.Equal("channel.created(Webhook);channel.tested", await ChannelAuditAsync(org));

        await SqlAsync("UPDATE alert_deliveries SET status = 'Dead', attempts = 1, last_error = 'status_404' WHERE id = @id", ("id", Guid.Parse(queued.Text("id"))));
        var test = (await GetAsync(path, owner)).Json.GetProperty("lastTest");
        Assert.Equal(("Dead", "status_404", JsonValueKind.Null), (test.GetProperty("status").GetString(), test.GetProperty("lastError").GetString(), test.GetProperty("nextAttemptAt").ValueKind));

        Advance(11);
        var second = await PostAsync($"{path}/test", user: owner);
        Assert.Equal(second.Text("id"), (await GetAsync(Channels(org), owner)).Json.GetProperty("items")[0].GetProperty("lastTest").GetProperty("id").GetString());
    }

    [Fact]
    public async Task At_most_one_in_ten_seconds_for_each_channel()
    {
        var (owner, org) = await NewProAsync();
        var (first, second) = ((await CreateHookAsync(org, owner)).Id, (await CreateHookAsync(org, owner)).Id);
        Task<ApiResponse> Test(string id) => PostAsync($"{Channels(org)}/{id}/test", user: owner);

        Assert.Equal(HttpStatusCode.Accepted, (await Test(first)).Status);
        AssertProblem(await Test(first), HttpStatusCode.Conflict, "test_too_soon");
        Assert.Equal(HttpStatusCode.Accepted, (await Test(second)).Status);
        Advance(8);
        AssertProblem(await Test(first), HttpStatusCode.Conflict, "test_too_soon");
        Advance(3);
        Assert.Equal(HttpStatusCode.Accepted, (await Test(first)).Status);
        Assert.Equal(3, await CountAsync("alert_deliveries", org));
    }

    [Fact]
    public async Task Parallel_requests_queue_one()
    {
        var (owner, org) = await NewProAsync();
        var (id, _) = await CreateHookAsync(org, owner);
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostAsync($"{Channels(org)}/{id}/test", user: owner)));
        Assert.Single(answers, a => a.Status == HttpStatusCode.Accepted);
        Assert.Equal(7, answers.Count(a => a.Status == HttpStatusCode.Conflict && a.Code == "test_too_soon"));
        Assert.Equal(1, await CountAsync("alert_deliveries", org));
    }

    [Fact]
    public async Task A_disabled_channel_is_not_tested()
    {
        var (owner, org) = await NewProAsync();
        var (id, _) = await CreateHookAsync(org, owner);
        await PatchAsync($"{Channels(org)}/{id}", new { isEnabled = false }, owner);
        AssertProblem(await PostAsync($"{Channels(org)}/{id}/test", user: owner), HttpStatusCode.Conflict, "channel_disabled");
        Assert.Equal(0, await CountAsync("alert_deliveries", org));
    }
}

[Collection(AccountsCollection.Name)]
public sealed class MonitorChannelEndpointTests(AccountsFixture fixture) : ChannelApiTest(fixture)
{
    [Theory]
    [InlineData("Owner", true)]
    [InlineData("Admin", true)]
    [InlineData("Member", true)]
    [InlineData("Viewer", false)]
    public async Task Everybody_reads_and_members_choose(string role, bool allowed)
    {
        var (owner, org) = await NewProAsync();
        var user = role == "Owner" ? owner : await NewMemberAsync(org, owner, role);
        var path = $"{Root(org)}/{Id(await CreateAsync(org, owner))}/channels";
        var (channel, _) = await CreateHookAsync(org, owner);
        Assert.Equal("{\"channelIds\":[]}", (await GetAsync(path, user)).Body);

        var put = await PutAsync(path, new { channelIds = new[] { channel } }, user);
        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, put.Status);
        var expected = allowed ? $"{{\"channelIds\":[\"{channel}\"]}}" : "{\"channelIds\":[]}";
        Assert.Equal(expected, (await GetAsync(path, user)).Body);
    }

    [Fact]
    public async Task Only_channels_of_the_organization()
    {
        var (owner, org) = await NewProAsync();
        var (other, otherOrg) = await NewProAsync();
        var (foreign, _) = await CreateHookAsync(otherOrg, other);
        var path = $"{Root(org)}/{Id(await CreateAsync(org, owner))}/channels";
        AssertProblem(await PutAsync(path, new { channelIds = new[] { foreign } }, owner), HttpStatusCode.BadRequest, "validation_failed");
        AssertProblem(await PutAsync(path, new { }, owner), HttpStatusCode.BadRequest, "validation_failed");
        AssertProblem(await GetAsync($"{Root(org)}/{Guid.NewGuid()}/channels", owner), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await PutAsync($"{Root(org)}/{Guid.NewGuid()}/channels", new { channelIds = Array.Empty<string>() }, owner), HttpStatusCode.NotFound, "monitor_not_found");
    }
}
