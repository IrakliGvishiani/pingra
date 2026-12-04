using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.StatusPages;

/// <summary>
/// What the public endpoint must never show. Each test also has a positive control, so that it cannot pass because the
/// endpoint shows nothing at all.
/// </summary>
[Collection(AccountsCollection.Name)]
public sealed partial class PublicStatusSecurityTests(AccountsFixture fixture) : StatusPagesTest(fixture)
{
    /// <summary>The only property names the public response may have, at any depth.</summary>
    private static readonly string[] _publicNames =
    [
        "checks", "date", "days", "description", "durationSeconds", "failures", "generatedAt", "incidents", "monitor", "monitors",
        "name", "noIndex", "ongoing", "resolvedAt", "startedAt", "state", "title", "uptimePercent",
    ];

    private async Task<(TestUser Owner, Guid Org, string Selected, string Unselected)> SeedAsync()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var selected = Id(await CreateAsync(org, owner, Valid("Internal Billing Backend", "https://internal.example.com/secret-path?token=change_me")));
        var unselected = Id(await CreateAsync(org, owner, Valid("Hidden Admin Panel", "https://hidden.example.com/admin")));
        return (owner, org, selected, unselected);
    }

    [Fact]
    public async Task An_unpublished_page_is_exactly_as_unknown_as_a_slug_that_never_existed()
    {
        var (owner, org, selected, _) = await SeedAsync();
        var slug = NewPageSlug();
        var page = await CreatePageAsync(org, owner, Body(slug, [(selected, "Billing")]));

        using var unpublished = await VisitAsync(slug);
        using var unknown = await VisitAsync(NewPageSlug());

        Assert.Equal(HttpStatusCode.NotFound, unpublished.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(unknown.Content.Headers.ContentType?.ToString(), unpublished.Content.Headers.ContentType?.ToString());
        var (a, b) = (Normalize(await unpublished.Content.ReadAsStringAsync(Ct)), Normalize(await unknown.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(b, a);
        Assert.Contains("code=status_page_not_found", a, StringComparison.Ordinal);
        Assert.Equal(HeaderNames(unknown), HeaderNames(unpublished));
        Assert.Equal(unknown.Headers.CacheControl?.ToString(), unpublished.Headers.CacheControl?.ToString());

        // Positive control: published it is visible, unpublished it is gone at once, also though the server caches pages.
        await PublishAsync(org, page, owner);
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(slug)).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync($"{Pages(org)}/{page}/unpublish", null, owner)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(slug)).Status);
    }

    [Fact]
    public async Task A_deleted_page_is_gone_at_once()
    {
        var (owner, org, selected, _) = await SeedAsync();
        var slug = NewPageSlug();
        var page = await CreatePageAsync(org, owner, Body(slug, [(selected, "Billing")]));
        await PublishAsync(org, page, owner);
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(slug)).Status);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Pages(org)}/{page}", owner)).Status);

        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(slug)).Status);
    }

    [Fact]
    public async Task Only_the_selected_monitors_appear_under_their_public_names()
    {
        var (owner, org, selected, unselected) = await SeedAsync();
        await AddIncidentAsync(org, selected, Now.AddHours(-5), Now.AddHours(-4));
        await AddResultAsync(org, selected, Now.AddMinutes(-1));
        await AddIncidentAsync(org, unselected, Now.AddHours(-3), null);
        await AddDayAsync(org, unselected, Now, 10, 0);
        var slug = NewPageSlug();
        await PublishAsync(org, await CreatePageAsync(org, owner, Body(slug, [(selected, "Billing")])), owner);

        var (status, body) = await ReadAsync(slug);

        Assert.Equal(HttpStatusCode.OK, status);
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal(["Billing"], json.GetProperty("monitors").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        var incident = Assert.Single(json.GetProperty("incidents").EnumerateArray());
        Assert.Equal("Billing", incident.GetProperty("monitor").GetString());
        Assert.Equal("operational", json.GetProperty("state").GetString());
        Assert.DoesNotContain("Hidden Admin Panel", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Internal Billing Backend", body, StringComparison.Ordinal);
        Assert.DoesNotContain(unselected, body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Monitors_and_incidents_of_other_organizations_never_appear()
    {
        var (owner, org, selected, _) = await SeedAsync();
        var (otherOwner, otherOrg, otherMonitor, _) = await SeedAsync();
        await AddResultAsync(org, selected, Now.AddMinutes(-1));
        await SqlAsync("UPDATE monitors SET name = 'Foreign Secret Monitor' WHERE id = @m", ("m", Guid.Parse(otherMonitor)));
        await AddIncidentAsync(otherOrg, otherMonitor, Now.AddHours(-2), null);
        await AddDayAsync(otherOrg, otherMonitor, Now, 10, 1);

        // The API refuses a monitor of another organization.
        var refused = await PostAsync(Pages(org), Body(NewPageSlug(), [(otherMonitor, "Foreign")]), owner);
        AssertField(refused, "monitors[0].monitorId", "invalid_value");

        var slug = NewPageSlug();
        var page = await CreatePageAsync(org, owner, Body(slug, [(selected, "Billing")]));
        await PublishAsync(org, page, owner);
        // A row that points at a monitor of another organization (cannot be made through the API) is still not shown.
        await SqlAsync(
            "INSERT INTO status_page_monitors (status_page_id, organization_id, monitor_id, display_name, position) VALUES (@p, @o, @m, 'Smuggled', 1)",
            ("p", Guid.Parse(page)), ("o", org), ("m", Guid.Parse(otherMonitor)));
        await SqlAsync("UPDATE status_pages SET version = version + 1 WHERE id = @p", ("p", Guid.Parse(page)));
        // The other organization has a published page too.
        var otherSlug = NewPageSlug();
        await PublishAsync(otherOrg, await CreatePageAsync(otherOrg, otherOwner, Body(otherSlug, [(otherMonitor, "Other public")])), otherOwner);

        var (status, body) = await ReadAsync(slug);

        Assert.Equal(HttpStatusCode.OK, status);
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal(["Billing"], json.GetProperty("monitors").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        Assert.Empty(json.GetProperty("incidents").EnumerateArray());
        Assert.Equal("operational", json.GetProperty("state").GetString());
        foreach (var leak in new[] { "Smuggled", "Foreign", "Other public", otherMonitor, otherOrg.ToString() })
        {
            Assert.DoesNotContain(leak, body, StringComparison.OrdinalIgnoreCase);
        }

        // Positive control: the other page shows its own monitor.
        Assert.Contains("Other public", (await ReadAsync(otherSlug)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_response_has_only_public_fields_and_no_identifiers_urls_or_secrets()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var body = Valid("Internal Billing Backend", "https://internal.example.com/secret-path");
        body["headers"] = new[] { new { name = "X-Internal", value = "change_me_internal_header", isSecret = true } };
        var monitor = Id(await CreateAsync(org, owner, body));
        await AddIncidentAsync(org, monitor, Now.AddHours(-2), Now.AddHours(-1), cause: "UnexpectedStatus");
        await AddIncidentAsync(org, monitor, Now.AddMinutes(-30), null, cause: "Timeout");
        await AddDayAsync(org, monitor, Now.AddDays(-1), 100, 99);
        var slug = NewPageSlug();
        var page = await CreatePageAsync(org, owner, Body(slug, [(monitor, "Billing")]));
        await PublishAsync(org, page, owner);

        var (status, text) = await ReadAsync(slug);

        Assert.Equal(HttpStatusCode.OK, status);
        var json = JsonDocument.Parse(text).RootElement;
        Assert.Subset(_publicNames.ToHashSet(StringComparer.Ordinal), PropertyNames(json).ToHashSet(StringComparer.Ordinal));
        Assert.NotEmpty(json.GetProperty("incidents").EnumerateArray());
        Assert.False(GuidPattern().IsMatch(text), "The public response contains an identifier.");
        foreach (var leak in new[] { "internal.example.com", "secret-path", "X-Internal", "change_me_internal_header", "Internal Billing Backend", "UnexpectedStatus", "Timeout", owner.Email })
        {
            Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Visitors_need_no_account_get_no_cookies_and_no_cors_permission()
    {
        var (owner, org, selected, _) = await SeedAsync();
        var slug = NewPageSlug();
        await PublishAsync(org, await CreatePageAsync(org, owner, Body(slug, [(selected, "Billing")])), owner);

        using var response = await VisitAsync(slug, ("Origin", "https://evil.example"), ("Cookie", $"pingra_rt={owner.Cookie}"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);

        using var preflight = new HttpRequestMessage(HttpMethod.Options, $"{Public}/{slug}");
        preflight.Headers.Add("Origin", "https://evil.example");
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        using var answer = await Fixture.Http.SendAsync(preflight, Ct);
        Assert.False(answer.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Pages_are_cached_briefly_and_revalidated_with_an_etag()
    {
        var (owner, org, selected, _) = await SeedAsync();
        var slug = NewPageSlug();
        var page = await CreatePageAsync(org, owner, Body(slug, [(selected, "Billing")]));
        await PublishAsync(org, page, owner);

        using var first = await VisitAsync(slug);
        var etag = first.Headers.ETag;
        Assert.NotNull(etag);
        Assert.True(first.Headers.CacheControl is { Public: true, MaxAge: { } age } && age <= TimeSpan.FromSeconds(60), first.Headers.CacheControl?.ToString());

        using var again = await VisitAsync(slug, ("If-None-Match", etag.ToString()));
        Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
        Assert.Empty(await again.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(etag, again.Headers.ETag);

        // A change of the settings shows at once and changes the ETag.
        Assert.Equal(HttpStatusCode.OK, (await PutAsync($"{Pages(org)}/{page}", Body(slug, [(selected, "Billing")], title: "Renamed status"), owner)).Status);
        using var changed = await VisitAsync(slug, ("If-None-Match", etag.ToString()));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Contains("Renamed status", await changed.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.NotEqual(etag, changed.Headers.ETag);
    }

    [Fact]
    public async Task Not_found_answers_are_not_cached_by_browsers()
    {
        using var response = await VisitAsync(NewPageSlug());
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true, response.Headers.CacheControl?.ToString());
        Assert.Null(response.Headers.ETag);
    }

    [Fact]
    public async Task A_page_can_ask_search_engines_not_to_index_it()
    {
        var (owner, org, selected, _) = await SeedAsync();
        await UseProPlanAsync(org);
        var hidden = NewPageSlug();
        await PublishAsync(org, await CreatePageAsync(org, owner, Body(hidden, [(selected, "Billing")], noIndex: true)), owner);
        var shown = NewPageSlug();
        await PublishAsync(org, await CreatePageAsync(org, owner, Body(shown, [(selected, "Billing")])), owner);

        using var noIndex = await VisitAsync(hidden);
        using var indexed = await VisitAsync(shown);

        Assert.Equal("noindex", noIndex.Headers.GetValues("X-Robots-Tag").Single());
        Assert.True(JsonDocument.Parse(await noIndex.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("noIndex").GetBoolean());
        Assert.False(indexed.Headers.Contains("X-Robots-Tag"));
    }

    /// <summary>Drops what differs from response to response anyway (trace ids).</summary>
    private static string Normalize(string problem)
    {
        var json = JsonDocument.Parse(problem).RootElement;
        return string.Join('|', json.EnumerateObject().Where(p => p.Name is not ("traceId" or "correlationId" or "instance")).Select(p => $"{p.Name}={p.Value}"));
    }

    private static string HeaderNames(HttpResponseMessage response) => string.Join(',', response.Headers
        .Select(h => h.Key)
        .Where(k => k is not ("Date" or "X-Correlation-Id"))
        .Order(StringComparer.OrdinalIgnoreCase));

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();
}
