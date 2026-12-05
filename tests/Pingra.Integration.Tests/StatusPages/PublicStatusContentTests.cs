using System.Net;
using System.Text.Json;
using Pingra.Domain.Analytics;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.StatusPages;

[Collection(AccountsCollection.Name)]
public sealed class PublicStatusContentTests(AccountsFixture fixture) : StatusPagesTest(fixture)
{
    private async Task<(Guid Org, string Slug, string[] Monitors)> PublishedAsync(params string[] names)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitors = new List<string>();
        foreach (var name in names)
        {
            monitors.Add(Id(await CreateAsync(org, owner, Valid(name))));
        }

        var slug = NewPageSlug();
        await PublishAsync(org, await CreatePageAsync(org, owner, Body(slug, monitors.Select((m, i) => (m, $"Public {names[i]}")))), owner);
        return (org, slug, [.. monitors]);
    }

    private async Task<JsonElement> ReadJsonAsync(string slug)
    {
        var (status, body) = await ReadAsync(slug);
        Assert.True(status == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement;
    }

    [Fact]
    public async Task The_state_of_each_monitor_comes_from_its_open_incident_and_the_page_shows_the_worst()
    {
        var (org, slug, m) = await PublishedAsync("A", "B", "C", "D");
        foreach (var monitor in m.Take(3))
        {
            await AddResultAsync(org, monitor, Now.AddMinutes(-1));
        }

        await AddIncidentAsync(org, m[1], Now.AddMinutes(-10), null, cause: "TooSlow");
        await AddIncidentAsync(org, m[2], Now.AddMinutes(-5), null, cause: "Timeout");
        await AddIncidentAsync(org, m[0], Now.AddHours(-3), Now.AddHours(-2), cause: "Timeout"); // resolved

        var json = await ReadJsonAsync(slug);

        Assert.Equal(
            ["Public A operational", "Public B degraded", "Public C down", "Public D unknown"],
            json.GetProperty("monitors").EnumerateArray().Select(x => $"{x.GetProperty("name").GetString()} {x.GetProperty("state").GetString()}"));
        Assert.Equal("down", json.GetProperty("state").GetString());
        Assert.Equal(("Acme status", "Our services"), (json.GetProperty("title").GetString(), json.GetProperty("description").GetString()));
    }

    [Fact]
    public async Task Every_monitor_has_90_daily_bars_from_rollups_with_honest_gaps()
    {
        // The bars end with the day of the request. Seeding and request must fall on the same day.
        Fixture.Time.StayClearOfMidnight(TimeSpan.FromMinutes(5));
        var (org, slug, m) = await PublishedAsync("A");
        var today = RollupSchedule.DayOf(Now);
        await AddDayAsync(org, m[0], today.AddDays(-1), counted: 200, successes: 199);
        await AddDayAsync(org, m[0], today.AddDays(-89), counted: 100, successes: 100);
        await AddDayAsync(org, m[0], today.AddDays(-90), counted: 100, successes: 0); // outside

        var monitor = (await ReadJsonAsync(slug)).GetProperty("monitors")[0];
        var days = monitor.GetProperty("days").EnumerateArray().ToList();

        Assert.Equal(90, days.Count);
        Assert.Equal(DateOnly.FromDateTime(today.AddDays(-89).UtcDateTime).ToString("O"), days[0].GetProperty("date").GetString());
        Assert.Equal(DateOnly.FromDateTime(today.UtcDateTime).ToString("O"), days[^1].GetProperty("date").GetString());
        var yesterday = days[^2];
        Assert.Equal((200, 1, 99.5), (yesterday.GetProperty("checks").GetInt32(), yesterday.GetProperty("failures").GetInt32(), yesterday.GetProperty("uptimePercent").GetDouble()));
        Assert.Equal((0, JsonValueKind.Null), (days[^3].GetProperty("checks").GetInt32(), days[^3].GetProperty("uptimePercent").ValueKind));
        Assert.Equal(99.67, monitor.GetProperty("uptimePercent").GetDouble());
    }

    [Fact]
    public async Task Incident_history_has_start_end_duration_and_ongoing_newest_first()
    {
        var (org, slug, m) = await PublishedAsync("A");
        var started = Now.AddDays(-3);
        await AddIncidentAsync(org, m[0], started, started.AddMinutes(42));
        await AddIncidentAsync(org, m[0], Now.AddMinutes(-15), null);
        await AddIncidentAsync(org, m[0], Now.AddDays(-91), Now.AddDays(-91).AddMinutes(1)); // too old

        var incidents = (await ReadJsonAsync(slug)).GetProperty("incidents").EnumerateArray().ToList();

        Assert.Equal(2, incidents.Count);
        Assert.True(incidents[0].GetProperty("ongoing").GetBoolean());
        Assert.Equal(JsonValueKind.Null, incidents[0].GetProperty("resolvedAt").ValueKind);
        Assert.InRange(incidents[0].GetProperty("durationSeconds").GetInt64(), 15 * 60 - 5, 15 * 60 + 60);
        Assert.False(incidents[1].GetProperty("ongoing").GetBoolean());
        Assert.Equal(42 * 60, incidents[1].GetProperty("durationSeconds").GetInt64());
        Assert.Equal("Public A", incidents[1].GetProperty("monitor").GetString());
    }
}
