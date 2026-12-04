using System.Net;
using System.Text.Json;
using Pingra.Domain.Analytics;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Monitors;

namespace Pingra.Integration.Tests.StatusPages;

/// <summary>Helpers for the admin and the public side of status pages.</summary>
public abstract class StatusPagesTest(AccountsFixture fixture) : MonitorsTest(fixture)
{
    protected const string Public = "/api/v1/public/status";

    protected DateTimeOffset Now => Fixture.Time.GetUtcNow();

    protected static string Pages(Guid org) => $"{Orgs}/{org}/status-pages";

    protected static string NewPageSlug() => $"s-{Guid.NewGuid():N}"[..30];

    protected static object Body(string slug, IEnumerable<(string MonitorId, string DisplayName)> monitors, string title = "Acme status", bool noIndex = false, string? description = "Our services") =>
        new { slug, title, description, noIndex, monitors = monitors.Select(m => new { monitorId = m.MonitorId, displayName = m.DisplayName }).ToArray() };

    protected Task<ApiResponse> PutAsync(string path, object body, TestUser user) => SendAsync(HttpMethod.Put, path, body, user.AccessToken);

    protected async Task<string> CreatePageAsync(Guid org, TestUser user, object body)
    {
        var response = await PostAsync(Pages(org), body, user);
        Assert.True(response.Status == HttpStatusCode.Created, response.Body);
        return response.Text("id");
    }

    protected async Task PublishAsync(Guid org, string page, TestUser user)
    {
        var response = await PostAsync($"{Pages(org)}/{page}/publish", null, user);
        Assert.True(response.Status == HttpStatusCode.OK, response.Body);
    }

    /// <summary>The public page as an anonymous visitor sees it, with optional extra request headers.</summary>
    protected async Task<HttpResponseMessage> VisitAsync(string slug, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{Public}/{slug}");
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await Fixture.Http.SendAsync(request, Ct);
    }

    protected async Task<(HttpStatusCode Status, string Body)> ReadAsync(string slug)
    {
        using var response = await VisitAsync(slug);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    protected Task AddIncidentAsync(Guid org, string monitor, DateTimeOffset startedAt, DateTimeOffset? resolvedAt, string cause = "Timeout") => SqlAsync(
        "INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, resolved_at, cause, failed_checks) VALUES (gen_random_uuid(), @o, @m, @s, @a, @r, @c, 1)",
        ("o", org), ("m", Guid.Parse(monitor)), ("s", resolvedAt is null ? "Open" : "Resolved"), ("a", startedAt),
        ("r", resolvedAt is { } r ? r : DBNull.Value), ("c", cause));

    /// <summary>A successful check, as the Worker records it: a result and the time of the last check.</summary>
    protected async Task AddResultAsync(Guid org, string monitor, DateTimeOffset at)
    {
        await SqlAsync(
            "INSERT INTO check_results (monitor_id, organization_id, checked_at, success, response_ms, worker_id) VALUES (@m, @o, @t, true, 100, 'w')",
            ("m", Guid.Parse(monitor)), ("o", org), ("t", at));
        await SqlAsync("UPDATE monitors SET last_checked_at = @t, state = 'Up' WHERE id = @m", ("m", Guid.Parse(monitor)), ("t", at));
    }

    protected Task AddDayAsync(Guid org, string monitor, DateTimeOffset day, int counted, int successes)
    {
        var histogram = new int[LatencyHistogram.BucketCount];
        histogram[LatencyHistogram.BucketOf(100)] = counted;
        return SqlAsync(
            """
            INSERT INTO check_rollups (monitor_id, organization_id, granularity, bucket_start, total, counted, successes, failures,
                                       latency_count, latency_sum_ms, latency_min_ms, latency_max_ms, updated_at, errors, histogram)
            VALUES (@m, @o, 'Day', @t, @c, @c, @s, @c - @s, @c, @c * 100, 100, 100, now(), '{}', @h)
            """,
            ("m", Guid.Parse(monitor)), ("o", org), ("t", RollupSchedule.DayOf(day)), ("c", counted), ("s", successes), ("h", histogram));
    }

    /// <summary>Every property name anywhere in a JSON document.</summary>
    protected static SortedSet<string> PropertyNames(JsonElement element)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in e.EnumerateObject())
                {
                    names.Add(p.Name);
                    Walk(p.Value);
                }
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in e.EnumerateArray())
                {
                    Walk(item);
                }
            }
        }

        Walk(element);
        return names;
    }
}
