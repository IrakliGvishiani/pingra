using System.Net;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Api.Organizations;
using Pingra.Application.Common;
using Pingra.Domain.Auditing;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Organizations;

[Collection(AccountsCollection.Name)]
public sealed class TenantIsolationTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    private sealed record Tenant(TestUser Owner, Guid Id, TestUser Member, string InvitedEmail, Guid InvitationId, Guid MonitorId, Guid ChannelId, Guid IncidentId, Guid PageId, Guid KeyId, string Key, Guid RunId);

    private async Task<Tenant> NewTenantAsync()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var member = await NewMemberAsync(org, owner, "Member");
        var email = NewEmail();
        var invitation = await PostAsync($"{Orgs}/{org}/invitations", new { email, role = "Viewer" }, owner);
        var monitor = await PostAsync($"{Orgs}/{org}/monitors", new { name = "M", url = "https://example.com", intervalSeconds = 300 }, owner);
        await SqlAsync(
            "INSERT INTO check_results (monitor_id, organization_id, checked_at, success, worker_id) VALUES (@m, @o, now(), true, 'w')",
            ("m", monitor.Json.GetProperty("id").GetGuid()),
            ("o", org));
        await SqlAsync(
            """
            WITH c AS (INSERT INTO alert_channels (id, organization_id, type, name, target, is_enabled, scope, created_at, updated_at)
                       VALUES (gen_random_uuid(), @o, 'Email', 'Mail', 'a@example.com', true, 'AllMonitors', now(), now()) RETURNING id),
                 i AS (INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, cause, failed_checks)
                       VALUES (gen_random_uuid(), @o, @m, 'Open', now(), 'Timeout', 1) RETURNING id),
                 s AS (INSERT INTO monitor_alert_channels (monitor_id, channel_id, organization_id) SELECT @m, c.id, @o FROM c)
            INSERT INTO alert_deliveries (id, organization_id, incident_id, channel_id, event, payload, status, attempts, next_attempt_at, created_at)
            SELECT gen_random_uuid(), @o, i.id, c.id, 'Opened', '{}', 'Pending', 0, now(), now() FROM i, c
            """,
            ("m", monitor.Json.GetProperty("id").GetGuid()),
            ("o", org));
        var page = await PostAsync(
            $"{Orgs}/{org}/status-pages",
            new { slug = $"t-{Guid.NewGuid():N}"[..30], title = "Status", monitors = new[] { new { monitorId = monitor.Json.GetProperty("id").GetGuid(), displayName = "Public" } } },
            owner);
        Assert.Equal(HttpStatusCode.Created, page.Status);
        var key = await PostAsync($"{Orgs}/{org}/api-keys", new { name = "CI", scopes = new[] { "monitors:read", "monitors:write", "results:read", "incidents:read" } }, owner);
        Assert.Equal(HttpStatusCode.Created, key.Status);
        var run = Guid.CreateVersion7();
        await SqlAsync(
            """
            INSERT INTO request_runs (id, organization_id, user_id, method, url, body_type, body_omitted, duration_ms, ran_at, headers)
            VALUES (@r, @o, @u, 'GET', 'https://example.com/', 'None', false, 1, now(), '[]')
            """,
            ("r", run),
            ("o", org),
            ("u", owner.Id));
        return new Tenant(owner, org, member, email, invitation.Json.GetProperty("id").GetGuid(), monitor.Json.GetProperty("id").GetGuid(),
            (Guid)(await SqlAsync("SELECT id FROM alert_channels WHERE organization_id = @o", ("o", org)))!,
            (Guid)(await SqlAsync("SELECT id FROM incidents WHERE organization_id = @o", ("o", org)))!,
            page.Json.GetProperty("id").GetGuid(),
            key.Json.GetProperty("apiKey").GetProperty("id").GetGuid(),
            key.Text("key"),
            run);
    }

    /// <summary>Discovered from routing, so a new tenant endpoint is covered without touching this test.</summary>
    private List<(HttpMethod Method, string Pattern)> TenantEndpoints() =>
        [.. Fixture.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.Contains(OrganizationEndpoints.TenantPrefix, StringComparison.Ordinal))
            .SelectMany(e => e.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods
                .Select(m => (new HttpMethod(m), "/" + e.RoutePattern.RawText!.Trim('/'))))];

    private static string Path(string pattern, Guid org, Tenant ids) => pattern
        .Replace("{orgId:guid}", org.ToString(), StringComparison.Ordinal)
        .Replace("{userId:guid}", ids.Member.Id.ToString(), StringComparison.Ordinal)
        .Replace("{invitationId:guid}", ids.InvitationId.ToString(), StringComparison.Ordinal)
        .Replace("{monitorId:guid}", ids.MonitorId.ToString(), StringComparison.Ordinal)
        .Replace("{channelId:guid}", ids.ChannelId.ToString(), StringComparison.Ordinal)
        .Replace("{incidentId:guid}", ids.IncidentId.ToString(), StringComparison.Ordinal)
        .Replace("{pageId:guid}", ids.PageId.ToString(), StringComparison.Ordinal)
        .Replace("{keyId:guid}", ids.KeyId.ToString(), StringComparison.Ordinal)
        .Replace("{runId:guid}", ids.RunId.ToString(), StringComparison.Ordinal);

    private static object? Body(HttpMethod method, Tenant ids) => method == HttpMethod.Get || method == HttpMethod.Delete
        ? null
        : new { name = "Hacked", role = "Viewer", email = "x@example.com", userId = ids.Member.Id, url = "https://evil.example", intervalSeconds = 300, type = "Webhook", target = "https://evil.example/", channelIds = Array.Empty<Guid>() };

    private async Task<string?> SnapshotAsync(Guid org) => (string?)await SqlAsync(
        """
        SELECT concat_ws('|',
          (SELECT o::text FROM organizations o WHERE id = @o),
          (SELECT string_agg(m::text, ',' ORDER BY m.user_id) FROM organization_members m WHERE organization_id = @o),
          (SELECT string_agg(i::text, ',' ORDER BY i.id) FROM organization_invitations i WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.id) FROM incidents x WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.id) FROM alert_channels x WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.channel_id) FROM monitor_alert_channels x WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.id) FROM alert_deliveries x WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.id) FROM check_results x WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.id) FROM monitors x WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.id) FROM status_pages x WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.monitor_id) FROM status_page_monitors x WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.id) FROM api_keys x WHERE organization_id = @o),
          (SELECT string_agg(x::text, ',' ORDER BY x.id) FROM request_runs x WHERE organization_id = @o),
          (SELECT count(*) FROM audit_log WHERE organization_id = @o))
        """,
        ("o", org));

    [Fact]
    public void All_tenant_endpoints_are_discovered()
    {
        // Guards the discovery itself: an empty list would make the tests below pass vacuously.
        Assert.Equal(50, TenantEndpoints().Count);
        Assert.All(
            TenantEndpoints(),
            e => Assert.DoesNotContain("{", Path(e.Pattern, Guid.Empty, new Tenant(null!, Guid.Empty, new TestUser(Guid.Empty, "", "", ""), "", Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, "", Guid.Empty)), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_tenant_endpoint_answers_404_to_outsiders_exactly_like_for_a_missing_organization()
    {
        var victim = await NewTenantAsync();
        var outsider = await NewUserAsync();
        var before = await SnapshotAsync(victim.Id);

        foreach (var (method, pattern) in TenantEndpoints())
        {
            var existing = await SendAsync(method, Path(pattern, victim.Id, victim), Body(method, victim), outsider.AccessToken);
            var missing = await SendAsync(method, Path(pattern, Guid.NewGuid(), victim), Body(method, victim), outsider.AccessToken);

            AssertProblem(existing, HttpStatusCode.NotFound, "not_found");
            AssertProblem(missing, HttpStatusCode.NotFound, "not_found");
            Assert.Equal(Shape(missing), Shape(existing));
        }

        Assert.Equal(before, await SnapshotAsync(victim.Id));

        static string Shape(ApiResponse r) =>
            string.Join(',', r.Json.EnumerateObject().Where(p => p.Name is not ("traceId" or "correlationId")).Select(p => $"{p.Name}={p.Value}"));
    }

    /// <summary>
    /// A key with every scope, of another organization: endpoints that accept keys answer exactly like for a missing organization,
    /// all others refuse the key before anything else, and nothing of the victim changes (ADR 0018).
    /// </summary>
    [Fact]
    public async Task Every_tenant_endpoint_refuses_a_key_of_another_organization_without_revealing_or_changing_anything()
    {
        var victim = await NewTenantAsync();
        var outsider = await NewTenantAsync();
        var before = await SnapshotAsync(victim.Id);

        foreach (var (method, pattern) in TenantEndpoints())
        {
            var existing = await WithKeyAsync(method, Path(pattern, victim.Id, victim), Body(method, victim), outsider.Key);
            var missing = await WithKeyAsync(method, Path(pattern, Guid.NewGuid(), victim), Body(method, victim), outsider.Key);

            if (existing.Status == HttpStatusCode.Unauthorized)
            {
                AssertProblem(existing, HttpStatusCode.Unauthorized, "api_key_not_accepted");
            }
            else
            {
                AssertProblem(existing, HttpStatusCode.NotFound, "not_found");
            }

            Assert.Equal(existing.Status, missing.Status);
            Assert.Equal(existing.Code, missing.Code);
        }

        Assert.Equal(before, await SnapshotAsync(victim.Id));
    }

    private async Task<ApiResponse> WithKeyAsync(HttpMethod method, string path, object? body, string key)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = System.Net.Http.Json.JsonContent.Create(body);
        }

        request.Headers.Add("X-Api-Key", key);
        using var response = await Fixture.Http.SendAsync(request, Ct);
        return new ApiResponse(
            response.StatusCode, await response.Content.ReadAsStringAsync(Ct), response.Headers, response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Every_tenant_endpoint_answers_401_without_a_token()
    {
        var victim = await NewTenantAsync();
        foreach (var (method, pattern) in TenantEndpoints())
        {
            var response = await SendAsync(method, Path(pattern, victim.Id, victim), Body(method, victim));
            AssertProblem(response, HttpStatusCode.Unauthorized, "unauthorized");
        }
    }

    [Fact]
    public async Task An_owner_cannot_reach_resources_of_another_organization_through_their_own()
    {
        var victim = await NewTenantAsync();
        var attacker = await NewTenantAsync();
        var before = await SnapshotAsync(victim.Id);
        var own = $"{Orgs}/{attacker.Id}";

        AssertProblem(
            await DeleteAsync($"{own}/invitations/{victim.InvitationId}", attacker.Owner), HttpStatusCode.NotFound, "invitation_not_found");
        AssertProblem(await DeleteAsync($"{own}/members/{victim.Member.Id}", attacker.Owner), HttpStatusCode.NotFound, "member_not_found");
        AssertProblem(
            await PatchAsync($"{own}/members/{victim.Member.Id}", new { role = "Viewer" }, attacker.Owner), HttpStatusCode.NotFound, "member_not_found");
        AssertProblem(
            await PostAsync($"{own}/transfer-ownership", new { userId = victim.Member.Id }, attacker.Owner), HttpStatusCode.NotFound, "member_not_found");

        AssertProblem(await GetAsync($"{own}/incidents/{victim.IncidentId}", attacker.Owner), HttpStatusCode.NotFound, "incident_not_found");
        AssertProblem(await GetAsync($"{own}/channels/{victim.ChannelId}", attacker.Owner), HttpStatusCode.NotFound, "channel_not_found");
        AssertProblem(await PatchAsync($"{own}/channels/{victim.ChannelId}", new { name = "Hacked" }, attacker.Owner), HttpStatusCode.NotFound, "channel_not_found");
        AssertProblem(await DeleteAsync($"{own}/channels/{victim.ChannelId}", attacker.Owner), HttpStatusCode.NotFound, "channel_not_found");
        AssertProblem(await PostAsync($"{own}/channels/{victim.ChannelId}/test", user: attacker.Owner), HttpStatusCode.NotFound, "channel_not_found");
        AssertProblem(await PostAsync($"{own}/channels/{victim.ChannelId}/rotate-secret", user: attacker.Owner), HttpStatusCode.NotFound, "channel_not_found");
        AssertProblem(await GetAsync($"{own}/monitors/{victim.MonitorId}/channels", attacker.Owner), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await GetAsync($"{own}/status-pages/{victim.PageId}", attacker.Owner), HttpStatusCode.NotFound, "status_page_not_found");
        AssertProblem(await PostAsync($"{own}/status-pages/{victim.PageId}/publish", user: attacker.Owner), HttpStatusCode.NotFound, "status_page_not_found");
        AssertProblem(await DeleteAsync($"{own}/status-pages/{victim.PageId}", attacker.Owner), HttpStatusCode.NotFound, "status_page_not_found");
        AssertProblem(
            await SendAsync(HttpMethod.Put, $"{own}/monitors/{victim.MonitorId}/channels", new { channelIds = Array.Empty<Guid>() }, attacker.Owner.AccessToken),
            HttpStatusCode.NotFound,
            "monitor_not_found");

        Assert.Equal(before, await SnapshotAsync(victim.Id));
    }

    [Fact]
    public async Task Lists_contain_only_rows_of_the_organization()
    {
        var other = await NewTenantAsync();
        var mine = await NewTenantAsync();

        var members = await GetAsync($"{Orgs}/{mine.Id}/members?pageSize=100", mine.Owner);
        var invitations = await GetAsync($"{Orgs}/{mine.Id}/invitations?pageSize=100", mine.Owner);

        Assert.Equal(2, members.Json.GetProperty("totalCount").GetInt32());
        Assert.Contains(mine.Member.Email, members.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(other.Member.Email, members.Body, StringComparison.Ordinal);
        Assert.Equal(1, invitations.Json.GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain(other.InvitedEmail, invitations.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_in_two_organizations_sees_each_one_separately()
    {
        var a = await NewTenantAsync();
        var b = await NewTenantAsync();
        await AcceptAsync(await InviteAsync(b.Id, b.Owner, a.Member.Email, "Viewer"), a.Member);

        var inA = await GetAsync($"{Orgs}/{a.Id}/members", a.Member);
        var inB = await GetAsync($"{Orgs}/{b.Id}/members", a.Member);

        Assert.Equal(2, inA.Json.GetProperty("totalCount").GetInt32());
        Assert.Equal(3, inB.Json.GetProperty("totalCount").GetInt32());
        Assert.Equal("Member", (await GetAsync($"{Orgs}/{a.Id}", a.Member)).Text("role"));
        Assert.Equal("Viewer", (await GetAsync($"{Orgs}/{b.Id}", a.Member)).Text("role"));
    }

    [Fact]
    public async Task An_invitation_to_the_caller_from_elsewhere_does_not_show_up_inside_their_own_organization()
    {
        var mine = await NewTenantAsync();
        var other = await NewTenantAsync();
        var token = await InviteAsync(other.Id, other.Owner, mine.Owner.Email, "Viewer");

        var list = await GetAsync($"{Orgs}/{mine.Id}/invitations", mine.Owner);

        Assert.Equal(1, list.Json.GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain(mine.Owner.Email, list.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(token, mine.Owner)).Status);
    }

    [Fact]
    public async Task Queries_see_only_the_current_tenant()
    {
        var a = await NewTenantAsync();
        await NewTenantAsync();
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(a.Id, OrganizationRole.Owner);
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();

        Assert.Equal([a.Id], await db.Organizations.Select(o => o.Id).ToListAsync(Ct));
        Assert.Equal([a.Id], await db.OrganizationMembers.Select(m => m.OrganizationId).Distinct().ToListAsync(Ct));
        Assert.Equal([a.Id], await db.OrganizationInvitations.Select(i => i.OrganizationId).Distinct().ToListAsync(Ct));
        Assert.Equal([a.Id], await db.Monitors.Select(m => m.OrganizationId).Distinct().ToListAsync(Ct));
        Assert.Equal([a.Id], await db.CheckResults.Select(r => r.OrganizationId).Distinct().ToListAsync(Ct));
        Assert.Equal([a.Id], await db.Incidents.Select(r => r.OrganizationId).Distinct().ToListAsync(Ct));
        Assert.Equal([a.Id], await db.AlertChannels.Select(r => r.OrganizationId).Distinct().ToListAsync(Ct));
        Assert.Equal([a.Id], await db.MonitorAlertChannels.Select(r => r.OrganizationId).Distinct().ToListAsync(Ct));
        Assert.Equal([a.Id], await db.AlertDeliveries.Select(r => r.OrganizationId).Distinct().ToListAsync(Ct));
        Assert.Equal([a.Id], await db.AuditLog.Select(e => e.OrganizationId).Distinct().ToListAsync(Ct));
    }

    [Fact]
    public async Task Without_tenant_and_user_nothing_is_visible()
    {
        await NewTenantAsync();
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();

        Assert.False(await db.Organizations.AnyAsync(Ct));
        Assert.False(await db.OrganizationMembers.AnyAsync(Ct));
        Assert.False(await db.OrganizationInvitations.AnyAsync(Ct));
        Assert.False(await db.Monitors.AnyAsync(Ct));
        Assert.False(await db.CheckResults.AnyAsync(Ct));
        Assert.False(await db.Incidents.AnyAsync(Ct));
        Assert.False(await db.AlertChannels.AnyAsync(Ct));
        Assert.False(await db.MonitorAlertChannels.AnyAsync(Ct));
        Assert.False(await db.AlertDeliveries.AnyAsync(Ct));
        Assert.False(await db.AuditLog.AnyAsync(Ct));
    }

    [Fact]
    public async Task Bulk_updates_and_deletes_cannot_reach_another_tenant()
    {
        var victim = await NewTenantAsync();
        var mine = await NewTenantAsync();
        var before = await SnapshotAsync(victim.Id);
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(mine.Id, OrganizationRole.Owner);
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();

        await db.OrganizationInvitations.ExecuteDeleteAsync(Ct);
        await db.AlertDeliveries.ExecuteDeleteAsync(Ct);
        await db.MonitorAlertChannels.ExecuteDeleteAsync(Ct);
        await db.AlertChannels.ExecuteDeleteAsync(Ct);
        await db.Incidents.ExecuteDeleteAsync(Ct);
        await db.CheckResults.ExecuteDeleteAsync(Ct);
        await db.Monitors.ExecuteDeleteAsync(Ct);
        await db.Organizations.ExecuteUpdateAsync(s => s.SetProperty(o => o.Name, "Hacked"), Ct);
        Assert.Equal(0, await db.OrganizationMembers.Where(m => m.OrganizationId == victim.Id).ExecuteDeleteAsync(Ct));

        Assert.Equal(before, await SnapshotAsync(victim.Id));
    }

    [Fact]
    public async Task Saving_assigns_the_tenant_to_new_rows()
    {
        var tenant = await NewTenantAsync();
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(tenant.Id, OrganizationRole.Owner);
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        var entry = AuditLogEntry.Create(AuditActor.User(tenant.Owner.Id), "test", "test", Guid.NewGuid(), null, DateTimeOffset.UtcNow);

        db.AuditLog.Add(entry);
        await db.SaveChangesAsync(Ct);

        Assert.Equal(tenant.Id, entry.OrganizationId);
    }

    [Fact]
    public async Task Saving_without_a_tenant_is_refused()
    {
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        db.AuditLog.Add(AuditLogEntry.Create(AuditActor.User(Guid.NewGuid()), "test", "test", Guid.NewGuid(), null, DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
    }

    [Fact]
    public async Task Writing_a_row_of_another_tenant_is_refused()
    {
        var mine = await NewTenantAsync();
        var victim = await NewTenantAsync();
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(mine.Id, OrganizationRole.Owner);

        foreach (var state in new[] { EntityState.Added, EntityState.Modified, EntityState.Deleted })
        {
            var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
            db.ChangeTracker.Clear();
            var entry = AuditLogEntry.Create(AuditActor.User(Guid.NewGuid()), "test", "test", Guid.NewGuid(), null, DateTimeOffset.UtcNow);
            typeof(AuditLogEntry).GetProperty(nameof(ITenantEntity.OrganizationId))!.SetValue(entry, victim.Id);
            db.Entry(entry).State = state;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        }
    }

    [Fact]
    public async Task Moving_a_row_to_another_tenant_is_refused()
    {
        var mine = await NewTenantAsync();
        var victim = await NewTenantAsync();
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(mine.Id, OrganizationRole.Owner);
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        var invitation = await db.OrganizationInvitations.FirstAsync(i => i.Id == mine.InvitationId, Ct);

        db.Entry(invitation).Property(i => i.OrganizationId).CurrentValue = victim.Id;

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
    }
}
