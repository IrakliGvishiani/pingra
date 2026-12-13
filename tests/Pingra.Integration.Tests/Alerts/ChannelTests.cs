using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Alerts;
using Pingra.Application.Common;
using Pingra.Application.Security;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Monitors;

namespace Pingra.Integration.Tests.Alerts;

/// <summary>The use cases of channels in the real API host. Their endpoints follow in part C.</summary>
public abstract class ChannelsTest(AccountsFixture fixture) : MonitorsTest(fixture)
{
    /// <summary>Like a request of this user: the claims, and the tenant with the role the authorization found.</summary>
    protected async Task<T> AsAsync<T>(TestUser user, Guid org, OrganizationRole role, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", user.Id.ToString()), new Claim("email", user.Email)], "test")),
        };
        try
        {
            scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(org, role);
            return await work(scope.ServiceProvider);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    protected Task<ChannelSecretDto> CreateAsync(TestUser user, Guid org, CreateChannelInput input, OrganizationRole role = OrganizationRole.Owner) =>
        AsAsync(user, org, role, s => s.GetRequiredService<CreateChannel>().ExecuteAsync(input, Ct));

    protected Task<ChannelDto> UpdateAsync(TestUser user, Guid org, Guid id, UpdateChannelInput input, OrganizationRole role = OrganizationRole.Owner) =>
        AsAsync(user, org, role, s => s.GetRequiredService<UpdateChannel>().ExecuteAsync(id, input, Ct));

    protected Task<ChannelDto> ReadAsync(TestUser user, Guid org, Guid id, OrganizationRole role = OrganizationRole.Owner) =>
        AsAsync(user, org, role, s => s.GetRequiredService<GetChannel>().ExecuteAsync(id, Ct));

    protected Task<PagedResult<ChannelDto>> ListAsync(TestUser user, Guid org, OrganizationRole role = OrganizationRole.Owner) =>
        AsAsync(user, org, role, s => s.GetRequiredService<ListChannels>().ExecuteAsync(PageRequest.Create(1, 100), Ct));

    protected Task<ChannelSecretDto> RotateAsync(TestUser user, Guid org, Guid id, OrganizationRole role = OrganizationRole.Owner) =>
        AsAsync(user, org, role, s => s.GetRequiredService<RotateWebhookSecret>().ExecuteAsync(id, Ct));

    protected Task<bool> RemoveAsync(TestUser user, Guid org, Guid id, OrganizationRole role = OrganizationRole.Owner) =>
        AsAsync(user, org, role, async s =>
        {
            await s.GetRequiredService<DeleteChannel>().ExecuteAsync(id, Ct);
            return true;
        });

    protected Task<IReadOnlyList<Guid>> SelectAsync(
        TestUser user, Guid org, Guid monitor, IReadOnlyList<Guid>? channels, OrganizationRole role = OrganizationRole.Owner) =>
        AsAsync(user, org, role, s => s.GetRequiredService<SetMonitorChannels>().ExecuteAsync(monitor, channels, Ct));

    protected static CreateChannelInput Hook(string target = "https://hooks.example.com/T0/secret-path?token=secret") =>
        new("Webhook", "Hook", target);

    protected static async Task<DomainException> RefusedAsync(Func<Task> action) => await Assert.ThrowsAsync<DomainException>(action);

    protected static async Task AssertFieldAsync(Func<Task> action, string field, string code)
    {
        var error = await RefusedAsync(action);
        Assert.Contains((field, code), error.Errors.Select(e => (e.Field, e.Code)));
    }

    /// <summary>Records with lists in them are never equal.</summary>
    protected static string Json(ChannelDto channel) => System.Text.Json.JsonSerializer.Serialize(channel);

    protected Task<long> CountAsync(string table, Guid org) => Task.Run(async () =>
        (long)(await SqlAsync($"SELECT count(*) FROM {table} WHERE organization_id = @o", ("o", org)))!);

    protected async Task<(TestUser Owner, Guid Org)> NewProAsync()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await UseProPlanAsync(org);
        return (owner, org);
    }

    protected async Task<string> ChannelAuditAsync(Guid org) => await SqlAsync(
        "SELECT string_agg(action || coalesce('(' || details || ')', ''), ';' ORDER BY created_at, id) FROM audit_log WHERE organization_id = @o AND (entity = 'channel' OR action LIKE '%channels%')",
        ("o", org)) as string ?? string.Empty;
}

[Collection(AccountsCollection.Name)]
public sealed class ChannelCrudTests(AccountsFixture fixture) : ChannelsTest(fixture)
{
    [Fact]
    public async Task A_webhook_returns_its_secret_once_and_stores_it_encrypted()
    {
        var (owner, org) = await NewProAsync();
        var created = await CreateAsync(owner, org, Hook());

        Assert.Matches("^[A-Za-z0-9_-]{43}$", created.SigningSecret); // 32 bytes as base64url
        Assert.Equal(("Webhook", "Hook", "AllMonitors", true, true), (created.Channel.Type, created.Channel.Name, created.Channel.Scope, created.Channel.IsEnabled, created.Channel.HasSecret));
        Assert.Equal(("https://hooks.example.com/…", true), (created.Channel.Target, created.Channel.IsTargetMasked));

        // The row without its two protected values (random bytes, checked below by decrypting them) holds no part of the URL's
        // secret parts and not the signing secret.
        var row = (string)(await SqlAsync("SELECT c::text FROM alert_channels c WHERE id = @id", ("id", created.Channel.Id)))!;
        var (rest, protectedValues) = Ciphertexts.TakeOut(row);
        Assert.Contains("https://hooks.example.com/…", rest, StringComparison.Ordinal); // looks at the right row
        Assert.All(new[] { "T0", "secret-path", "token=secret", created.SigningSecret! }, s => Assert.DoesNotContain(s, rest, StringComparison.Ordinal));
        var stored = (string)(await SqlAsync("SELECT signing_secret FROM alert_channels WHERE id = @id", ("id", created.Channel.Id)))!;
        Assert.StartsWith("v1:", stored, StringComparison.Ordinal);
        Assert.Equal(created.SigningSecret, Fixture.Factory.Services.GetRequiredService<ISecretProtector>().Unprotect(new ProtectedValue(stored)));
        var target = (string)(await SqlAsync("SELECT target_ciphertext FROM alert_channels WHERE id = @id", ("id", created.Channel.Id)))!;
        Assert.StartsWith("v1:", target, StringComparison.Ordinal);
        Assert.Equal(
            "https://hooks.example.com/T0/secret-path?token=secret",
            Fixture.Factory.Services.GetRequiredService<ISecretProtector>().Unprotect(new ProtectedValue(target)));
        Assert.Equal(new[] { stored, target }.Order(StringComparer.Ordinal), protectedValues.Order(StringComparer.Ordinal)); // exactly these two were taken out
    }

    [Fact]
    public async Task The_secret_is_never_returned_again()
    {
        var (owner, org) = await NewProAsync();
        var created = await CreateAsync(owner, org, Hook());
        var answers = new object[]
        {
            await ReadAsync(owner, org, created.Channel.Id),
            await ListAsync(owner, org),
            await UpdateAsync(owner, org, created.Channel.Id, new UpdateChannelInput { Name = "New" }),
        };
        Assert.All(answers, a =>
        {
            var json = System.Text.Json.JsonSerializer.Serialize(a);
            Assert.DoesNotContain(created.SigningSecret!, json, StringComparison.Ordinal);
            Assert.DoesNotContain("v1:", json, StringComparison.Ordinal);
            Assert.DoesNotContain("iphertext", json, StringComparison.Ordinal);
            Assert.DoesNotContain("SigningSecret", json, StringComparison.Ordinal);
            Assert.Contains("\"HasSecret\":true", json, StringComparison.Ordinal);
        });
        Assert.DoesNotContain(created.SigningSecret!, created.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_path_and_the_query_of_a_webhook_are_never_returned()
    {
        var (owner, org) = await NewProAsync();
        var created = await CreateAsync(owner, org, Hook());
        var answers = new object[]
        {
            created.Channel,
            await ReadAsync(owner, org, created.Channel.Id),
            await ListAsync(owner, org),
            await UpdateAsync(owner, org, created.Channel.Id, new UpdateChannelInput { Name = "New" }),
            (await RotateAsync(owner, org, created.Channel.Id)).Channel,
            await UpdateAsync(owner, org, created.Channel.Id, new UpdateChannelInput { Target = "https://hooks.example.com/T0/other?token=secret" }),
        };
        var options = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        Assert.All(answers, a =>
        {
            var json = System.Text.Json.JsonSerializer.Serialize(a, options);
            Assert.Contains("\"Target\":\"https://hooks.example.com/…\",\"IsTargetMasked\":true", json, StringComparison.Ordinal);
            Assert.All(new[] { "/T0", "secret-path", "other", "token=", "v1:" }, s => Assert.DoesNotContain(s, json, StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task An_empty_target_keeps_what_is_stored_and_a_new_one_replaces_it()
    {
        var (owner, org) = await NewProAsync();
        var hook = (await CreateAsync(owner, org, Hook())).Channel.Id;
        var mail = (await CreateAsync(owner, org, new CreateChannelInput("Email", "Mail", owner.Email))).Channel.Id;
        async Task<string> Stored(Guid id) =>
            (string)(await SqlAsync("SELECT target || ' ' || coalesce(target_ciphertext, '') FROM alert_channels WHERE id = @id", ("id", id)))!;
        var (hookBefore, mailBefore) = (await Stored(hook), await Stored(mail));

        foreach (var empty in new[] { null, "", "  " })
        {
            await UpdateAsync(owner, org, hook, new UpdateChannelInput { Target = new(true, empty) });
            await UpdateAsync(owner, org, mail, new UpdateChannelInput { Target = new(true, empty) });
        }

        Assert.Equal((hookBefore, mailBefore), (await Stored(hook), await Stored(mail)));
        Assert.Equal("channel.created(Webhook);channel.created(Email)", await ChannelAuditAsync(org));

        // Sending back what was shown must not replace the real URL.
        await AssertFieldAsync(
            () => UpdateAsync(owner, org, hook, new UpdateChannelInput { Target = "https://hooks.example.com/…" }), "target", "invalid_value");
        Assert.Equal(hookBefore, await Stored(hook));

        await UpdateAsync(owner, org, hook, new UpdateChannelInput { Target = "https://new.example.com/b" });
        var stored = (await Stored(hook)).Split(' ');
        Assert.Equal("https://new.example.com/…", stored[0]);
        Assert.Equal(
            "https://new.example.com/b", Fixture.Factory.Services.GetRequiredService<ISecretProtector>().Unprotect(new ProtectedValue(stored[1])));
    }

    [Fact]
    public async Task Rotating_returns_a_new_secret_once()
    {
        var (owner, org) = await NewProAsync();
        var created = await CreateAsync(owner, org, Hook());
        var rotated = await RotateAsync(owner, org, created.Channel.Id);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", rotated.SigningSecret);
        Assert.NotEqual(created.SigningSecret, rotated.SigningSecret);
        var stored = (string)(await SqlAsync("SELECT signing_secret FROM alert_channels WHERE id = @id", ("id", created.Channel.Id)))!;
        Assert.Equal(rotated.SigningSecret, Fixture.Factory.Services.GetRequiredService<ISecretProtector>().Unprotect(new ProtectedValue(stored)));

        var email = await CreateAsync(owner, org, new CreateChannelInput("Email", "Mail", owner.Email));
        Assert.Equal("channel_has_no_secret", (await RefusedAsync(() => RotateAsync(owner, org, email.Channel.Id))).Code);
    }

    [Fact]
    public async Task An_email_channel_goes_to_a_member_and_has_no_secret()
    {
        var (owner, org) = await NewProAsync();
        var member = await NewMemberAsync(org, owner, "Viewer");
        var created = await CreateAsync(owner, org, new CreateChannelInput("Email", "Mail", $" {member.Email.ToUpperInvariant()} ", "Selected"));
        Assert.Null(created.SigningSecret);
        Assert.Equal(("Email", "Selected", false), (created.Channel.Type, created.Channel.Scope, created.Channel.HasSecret));
    }

    [Fact]
    public async Task Email_goes_only_to_confirmed_members_of_this_organization()
    {
        var (owner, org) = await NewProAsync();
        var outsider = await NewUserAsync();
        var member = await NewMemberAsync(org, owner, "Member");
        Task Create(string target) => CreateAsync(owner, org, new CreateChannelInput("Email", "Mail", target));

        await AssertFieldAsync(() => Create(outsider.Email), "target", "target_not_a_member");
        await AssertFieldAsync(() => Create("nobody@example.com"), "target", "target_not_a_member");
        await AssertFieldAsync(() => Create("not an address"), "target", "invalid_format");
        await AssertFieldAsync(() => Create(""), "target", "required");

        var channel = (await CreateAsync(owner, org, new CreateChannelInput("Email", "Mail", owner.Email))).Channel;
        await AssertFieldAsync(
            () => UpdateAsync(owner, org, channel.Id, new UpdateChannelInput { Target = outsider.Email }), "target", "target_not_a_member");
        Assert.Equal(member.Email, (await UpdateAsync(owner, org, channel.Id, new UpdateChannelInput { Target = member.Email })).Target);

        await SqlAsync("UPDATE users SET email_confirmed = false WHERE id = @id", ("id", member.Id));
        await AssertFieldAsync(
            () => UpdateAsync(owner, org, channel.Id, new UpdateChannelInput { Target = member.Email }), "target", "target_not_a_member");
        await SqlAsync("UPDATE users SET email_confirmed = true WHERE id = @id", ("id", member.Id));
        await DeleteAsync($"{Orgs}/{org}/members/{member.Id}", owner);
        await AssertFieldAsync(
            () => UpdateAsync(owner, org, channel.Id, new UpdateChannelInput { Target = member.Email }), "target", "target_not_a_member");
    }

    [Theory]
    [InlineData(null, "Hook", "https://example.com/", null, "type", "invalid_value")]
    [InlineData("webhook", "Hook", "https://example.com/", null, "type", "invalid_value")]
    [InlineData("1", "Hook", "https://example.com/", null, "type", "invalid_value")]
    [InlineData("Webhook", " ", "https://example.com/", null, "name", "required")]
    [InlineData("Webhook", "Hook", "http://example.com/", null, "target", "scheme_not_allowed")]
    [InlineData("Webhook", "Hook", "https://u:p@example.com/", null, "target", "credentials_not_allowed")]
    [InlineData("Webhook", "Hook", "someone@example.com", null, "target", "invalid_format")]
    [InlineData("Webhook", "Hook", null, null, "target", "required")]
    [InlineData("Webhook", "Hook", "https://example.com/", "Everything", "scope", "invalid_value")]
    public async Task Invalid_fields_have_stable_codes(string? type, string? name, string? target, string? scope, string field, string code)
    {
        var (owner, org) = await NewProAsync();
        await AssertFieldAsync(() => CreateAsync(owner, org, new CreateChannelInput(type, name, target, scope)), field, code);
        Assert.Equal(0, await CountAsync("alert_channels", org));
        Assert.Equal("", await ChannelAuditAsync(org));
    }

    [Fact]
    public async Task Plain_http_is_for_the_demo_target_only()
    {
        var (owner, org) = await NewProAsync(); // the test host runs with the Development settings
        await CreateAsync(owner, org, Hook("http://demo-target:8080/webhook-sink"));
        await AssertFieldAsync(() => CreateAsync(owner, org, Hook("http://10.0.0.1/")), "target", "scheme_not_allowed");
    }

    [Fact]
    public async Task A_partial_update_changes_what_was_sent_and_nothing_when_something_is_wrong()
    {
        var (owner, org) = await NewProAsync();
        var id = (await CreateAsync(owner, org, Hook())).Channel.Id;
        var before = await ReadAsync(owner, org, id);

        var changed = await UpdateAsync(owner, org, id, new UpdateChannelInput { IsEnabled = false, Scope = "Selected" });
        Assert.Equal((false, "Selected", before.Name, before.Target), (changed.IsEnabled, changed.Scope, changed.Name, changed.Target));
        changed = await ReadAsync(owner, org, id); // the database keeps microseconds

        await AssertFieldAsync(
            () => UpdateAsync(owner, org, id, new UpdateChannelInput { Name = "Other", Target = "http://example.com/" }), "target", "scheme_not_allowed");
        await AssertFieldAsync(() => UpdateAsync(owner, org, id, new UpdateChannelInput { IsEnabled = new(true, null) }), "isEnabled", "required");
        await AssertFieldAsync(() => UpdateAsync(owner, org, id, new UpdateChannelInput { Scope = "x" }), "scope", "invalid_value");
        Assert.Equal(Json(changed), Json(await ReadAsync(owner, org, id)));
        Assert.Equal(Json(changed), Json(await UpdateAsync(owner, org, id, new UpdateChannelInput())));
        Assert.Equal("channel.created(Webhook);channel.updated(scope, isEnabled)", await ChannelAuditAsync(org));
    }

    [Fact]
    public async Task The_audit_has_no_targets_and_no_secrets()
    {
        var (owner, org) = await NewProAsync();
        var created = await CreateAsync(owner, org, Hook());
        var monitor = Guid.Parse(Id(await CreateAsync(org, owner)));
        await UpdateAsync(owner, org, created.Channel.Id, new UpdateChannelInput { Target = "https://other.example.com/private" });
        var rotated = await RotateAsync(owner, org, created.Channel.Id);
        await SelectAsync(owner, org, monitor, [created.Channel.Id]);
        await RemoveAsync(owner, org, created.Channel.Id);

        Assert.Equal(
            "channel.created(Webhook);channel.updated(target);channel.secret_rotated;monitor.channels_changed;channel.deleted", await ChannelAuditAsync(org));
        var all = (string)(await SqlAsync("SELECT string_agg(a::text, ';') FROM audit_log a WHERE organization_id = @o", ("o", org)))!;
        Assert.All(
            new[] { created.SigningSecret!, rotated.SigningSecret!, "hooks.example.com", "other.example.com", "secret-path" },
            s => Assert.DoesNotContain(s, all, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deleting_is_final()
    {
        var (owner, org) = await NewProAsync();
        var id = (await CreateAsync(owner, org, Hook())).Channel.Id;
        await RemoveAsync(owner, org, id);
        Assert.Equal("channel_not_found", (await RefusedAsync(() => ReadAsync(owner, org, id))).Code);
        Assert.Equal("channel_not_found", (await RefusedAsync(() => RemoveAsync(owner, org, id))).Code);
        Assert.Equal("channel_not_found", (await RefusedAsync(() => UpdateAsync(owner, org, id, new UpdateChannelInput()))).Code);
        Assert.Equal("channel_not_found", (await RefusedAsync(() => RotateAsync(owner, org, id))).Code);
    }

    [Fact]
    public async Task Nothing_prints_targets_or_secrets()
    {
        var (owner, org) = await NewProAsync();
        var created = await CreateAsync(owner, org, Hook());
        Assert.All(
            new object[] { created, created.Channel, Hook(), new UpdateChannelInput { Target = "https://leak.example.com/" } },
            o =>
            {
                Assert.DoesNotContain("example.com", o.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain(created.SigningSecret!, o.ToString(), StringComparison.Ordinal);
            });
    }
}

[Collection(AccountsCollection.Name)]
public sealed class ChannelPlanTests(AccountsFixture fixture) : ChannelsTest(fixture)
{
    [Fact]
    public async Task The_plan_limit_is_refused_with_limit_and_usage()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var first = await CreateAsync(owner, org, Hook());
        await UpdateAsync(owner, org, first.Channel.Id, new UpdateChannelInput { IsEnabled = false }); // disabled channels count

        var error = await RefusedAsync(() => CreateAsync(owner, org, Hook()));
        Assert.Equal((ErrorKind.Forbidden, "plan_limit_reached", 1, 1), (error.Kind, error.Code, (int)error.Extensions["limit"], (int)error.Extensions["usage"]));

        await RemoveAsync(owner, org, first.Channel.Id);
        await CreateAsync(owner, org, Hook());
    }

    [Fact]
    public async Task Parallel_creations_at_limit_minus_one_have_exactly_one_success()
    {
        for (var round = 0; round < 4; round++)
        {
            var owner = await NewUserAsync();
            var org = await NewOrganizationAsync(owner); // Free: one channel
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                try
                {
                    await CreateAsync(owner, org, Hook());
                    return "created";
                }
                catch (DomainException e)
                {
                    return e.Code;
                }
            })));
            Assert.Single(results, r => r == "created");
            Assert.Equal(7, results.Count(r => r == "plan_limit_reached"));
            Assert.Equal(1, await CountAsync("alert_channels", org));
        }
    }
}

[Collection(AccountsCollection.Name)]
public sealed class ChannelAccessTests(AccountsFixture fixture) : ChannelsTest(fixture)
{
    [Theory]
    [InlineData(OrganizationRole.Owner, true)]
    [InlineData(OrganizationRole.Admin, true)]
    [InlineData(OrganizationRole.Member, false)]
    [InlineData(OrganizationRole.Viewer, false)]
    public async Task Owners_and_admins_manage_everybody_else_sees_masked_targets(OrganizationRole role, bool manages)
    {
        var (owner, org) = await NewProAsync();
        var user = role is OrganizationRole.Owner ? owner : await NewMemberAsync(org, owner, role.ToString());
        var hook = (await CreateAsync(owner, org, Hook())).Channel.Id;
        var mail = (await CreateAsync(owner, org, new CreateChannelInput("Email", "Mail", owner.Email))).Channel.Id;

        var list = (await ListAsync(user, org, role)).Items.ToDictionary(c => c.Id);
        Assert.Equal("https://hooks.example.com/…", list[hook].Target);
        Assert.Equal(manages ? owner.Email : owner.Email[..1] + "***@example.com", list[mail].Target);
        Assert.Equal((true, !manages), (list[hook].IsTargetMasked, list[mail].IsTargetMasked));
        Assert.Equal(Json(list[hook]), Json(await ReadAsync(user, org, hook, role)));

        var actions = new Func<Task>[]
        {
            () => CreateAsync(user, org, Hook(), role),
            () => UpdateAsync(user, org, hook, new UpdateChannelInput { Name = "New" }, role),
            () => RotateAsync(user, org, hook, role),
            () => RemoveAsync(user, org, hook, role),
        };
        foreach (var action in actions)
        {
            if (manages)
            {
                await action();
            }
            else
            {
                Assert.Equal(ErrorKind.Forbidden, (await RefusedAsync(action)).Kind);
            }
        }
    }

    [Fact]
    public async Task The_role_in_the_database_decides_and_not_the_one_of_the_request()
    {
        var (owner, org) = await NewProAsync();
        var member = await NewMemberAsync(org, owner, "Member");
        Assert.Equal(ErrorKind.Forbidden, (await RefusedAsync(() => CreateAsync(member, org, Hook(), OrganizationRole.Owner))).Kind);
    }

    [Fact]
    public async Task Channels_of_another_organization_do_not_exist()
    {
        var (victim, victimOrg) = await NewProAsync();
        var channel = (await CreateAsync(victim, victimOrg, Hook())).Channel.Id;
        var monitor = Guid.Parse(Id(await CreateAsync(victimOrg, victim)));
        var (attacker, org) = await NewProAsync();
        var ownMonitor = Guid.Parse(Id(await CreateAsync(org, attacker)));
        const string Row = "SELECT c::text FROM alert_channels c WHERE id = @id";
        var before = await SqlAsync(Row, ("id", channel));

        foreach (var action in new Func<Task>[]
        {
            () => ReadAsync(attacker, org, channel),
            () => UpdateAsync(attacker, org, channel, new UpdateChannelInput { Target = "https://evil.example/" }),
            () => RotateAsync(attacker, org, channel),
            () => RemoveAsync(attacker, org, channel),
        })
        {
            Assert.Equal("channel_not_found", (await RefusedAsync(action)).Code);
        }

        Assert.Equal("monitor_not_found", (await RefusedAsync(() => SelectAsync(attacker, org, monitor, []))).Code);
        await AssertFieldAsync(() => SelectAsync(attacker, org, ownMonitor, [channel]), "channelIds", "invalid_value");
        Assert.Empty((await ListAsync(attacker, org)).Items);
        Assert.Equal(before, await SqlAsync(Row, ("id", channel)));
    }
}

[Collection(AccountsCollection.Name)]
public sealed class MonitorChannelTests(AccountsFixture fixture) : ChannelsTest(fixture)
{
    private async Task<string> SelectedAsync(Guid monitor) => await SqlAsync(
        "SELECT string_agg(channel_id::text, ',' ORDER BY channel_id) FROM monitor_alert_channels WHERE monitor_id = @m", ("m", monitor)) as string ?? string.Empty;

    [Fact]
    public async Task The_selection_is_replaced()
    {
        var (owner, org) = await NewProAsync();
        var monitor = Guid.Parse(Id(await CreateAsync(org, owner)));
        var (a, b, c) = ((await CreateAsync(owner, org, Hook())).Channel.Id, (await CreateAsync(owner, org, Hook())).Channel.Id, (await CreateAsync(owner, org, Hook())).Channel.Id);

        Assert.Equal([a, b], await SelectAsync(owner, org, monitor, [a, b, a]));
        await SelectAsync(owner, org, monitor, [b, c]);
        Assert.Equal(string.Join(',', new[] { b, c }.Order().Select(x => x.ToString())), await SelectedAsync(monitor));
        await SelectAsync(owner, org, monitor, []);
        Assert.Equal("", await SelectedAsync(monitor));
        Assert.Equal(0, await CountAsync("monitor_alert_channels", org));
    }

    [Fact]
    public async Task Wrong_selections_are_refused_and_change_nothing()
    {
        var (owner, org) = await NewProAsync();
        var monitor = Guid.Parse(Id(await CreateAsync(org, owner)));
        var channel = (await CreateAsync(owner, org, Hook())).Channel.Id;
        await SelectAsync(owner, org, monitor, [channel]);
        await AssertFieldAsync(() => SelectAsync(owner, org, monitor, null), "channelIds", "required");
        await AssertFieldAsync(() => SelectAsync(owner, org, monitor, [channel, Guid.CreateVersion7()]), "channelIds", "invalid_value");
        await AssertFieldAsync(
            () => SelectAsync(owner, org, monitor, [.. Enumerable.Range(0, 101).Select(_ => Guid.CreateVersion7())]), "channelIds", "too_many");
        Assert.Equal(channel.ToString(), await SelectedAsync(monitor));
        Assert.Equal("monitor_not_found", (await RefusedAsync(() => SelectAsync(owner, org, Guid.CreateVersion7(), []))).Code);
    }

    [Theory]
    [InlineData(OrganizationRole.Member, true)]
    [InlineData(OrganizationRole.Viewer, false)]
    public async Task Members_select_viewers_do_not(OrganizationRole role, bool allowed)
    {
        var (owner, org) = await NewProAsync();
        var user = await NewMemberAsync(org, owner, role.ToString());
        var monitor = Guid.Parse(Id(await CreateAsync(org, owner)));
        var channel = (await CreateAsync(owner, org, Hook())).Channel.Id;
        if (allowed)
        {
            await SelectAsync(user, org, monitor, [channel], role);
            Assert.Equal(channel.ToString(), await SelectedAsync(monitor));
        }
        else
        {
            Assert.Equal(ErrorKind.Forbidden, (await RefusedAsync(() => SelectAsync(user, org, monitor, [channel], role))).Kind);
        }
    }

    /// <summary>The real use case behind the endpoint, with its lock.</summary>
    [Fact]
    public async Task Pausing_through_the_api_resolves_the_incident_silently()
    {
        var (owner, org) = await NewProAsync();
        await CreateAsync(owner, org, Hook());
        var monitor = Id(await CreateAsync(org, owner));
        await SqlAsync(
            "INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, cause, failed_checks) VALUES (gen_random_uuid(), @o, @m, 'Open', now(), 'Timeout', 1)",
            ("o", org),
            ("m", Guid.Parse(monitor)));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await PostAsync($"{Root(org)}/{monitor}/pause", user: owner)).Status);
        Assert.Equal("Resolved MonitorPaused", await SqlAsync("SELECT status || ' ' || resolved_reason FROM incidents WHERE organization_id = @o", ("o", org)));
        Assert.Equal(0, await CountAsync("alert_deliveries", org));

        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await DeleteAsync($"{Root(org)}/{monitor}", owner)).Status);
        Assert.Equal(0, await CountAsync("incidents", org));
    }

    /// <summary>A check ends at the same moment: it holds the row of the monitor and has opened an incident, not committed yet.</summary>
    [Fact]
    public async Task Pausing_waits_for_a_check_that_is_just_ending()
    {
        var (owner, org) = await NewProAsync();
        var monitor = Id(await CreateAsync(org, owner));
        await using var connection = new Npgsql.NpgsqlConnection(Fixture.Factory.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        async Task RunAsync(string sql)
        {
            await using var command = new Npgsql.NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("m", Guid.Parse(monitor));
            command.Parameters.AddWithValue("o", org);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await RunAsync("SELECT 1 FROM monitors WHERE id = @m AND organization_id = @o FOR UPDATE");
        await RunAsync("INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, cause, failed_checks) VALUES (gen_random_uuid(), @o, @m, 'Open', now(), 'Timeout', 1)");
        var pausing = PostAsync($"{Root(org)}/{monitor}/pause", user: owner);
        await Task.Delay(500, Ct);
        Assert.False(pausing.IsCompleted);
        await transaction.CommitAsync(Ct);

        Assert.Equal(System.Net.HttpStatusCode.OK, (await pausing).Status);
        Assert.Equal("Resolved", await SqlAsync("SELECT status FROM incidents WHERE organization_id = @o", ("o", org)));
    }
}
