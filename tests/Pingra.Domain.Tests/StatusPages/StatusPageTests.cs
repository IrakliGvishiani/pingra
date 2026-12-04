using Pingra.Domain.Checks;
using Pingra.Domain.Common;
using Pingra.Domain.StatusPages;

namespace Pingra.Domain.Tests.StatusPages;

public sealed class StatusPageSlugTests
{
    [Theory]
    [InlineData("acme")]
    [InlineData("acme-status")]
    [InlineData("a1b")]
    public void Valid_slugs_are_accepted(string value)
    {
        var errors = new List<FieldError>();
        Assert.Equal(value, StatusPageSlug.Parse(value, "slug", errors)?.Value);
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(null, "required")]
    [InlineData("", "required")]
    [InlineData("ab", "invalid_format")]
    [InlineData("Acme", "invalid_format")]
    [InlineData("-acme", "invalid_format")]
    [InlineData("acme-", "invalid_format")]
    [InlineData("ac--me", "invalid_format")]
    [InlineData("ac me", "invalid_format")]
    [InlineData("acme.io", "invalid_format")]
    [InlineData("api", "reserved")]
    [InlineData("admin", "reserved")]
    [InlineData("status", "reserved")]
    [InlineData("pingra", "reserved")]
    [InlineData("assets", "reserved")]
    public void Invalid_and_reserved_slugs_have_stable_codes(string? value, string code)
    {
        var errors = new List<FieldError>();
        Assert.Null(StatusPageSlug.Parse(value, "slug", errors));
        Assert.Equal(("slug", code), (errors.Single().Field, errors.Single().Code));
    }

    [Fact]
    public void A_slug_is_at_most_50_characters() =>
        Assert.Null(StatusPageSlug.Parse(new string('a', 51), "slug", []));
}

public sealed class StatusPageTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid _a = Guid.CreateVersion7();
    private static readonly Guid _b = Guid.CreateVersion7();

    private static StatusPage NewPage() => StatusPage.Create(
        StatusPageSlug.Parse("acme", "slug", [])!, new StatusPageDetails("Acme status", "All our services", NoIndex: false), _now);

    private static StatusPageMonitorChoice Choice(Guid id, string name) => new(id, name);

    [Fact]
    public void A_new_page_is_not_published_and_has_no_monitors()
    {
        var page = NewPage();
        Assert.False(page.IsPublished);
        Assert.Null(page.PublishedAt);
        Assert.Empty(page.Monitors);
        Assert.Equal(("acme", "Acme status", "All our services", 1), (page.Slug.Value, page.Title, page.Description, page.Version));
    }

    [Fact]
    public void A_page_without_monitors_cannot_be_published()
    {
        var page = NewPage();
        var error = Assert.Throws<DomainException>(() => page.Publish(_now));
        Assert.Equal(ErrorCodes.StatusPageEmpty, error.Code);
        Assert.False(page.IsPublished);
    }

    [Fact]
    public void Publishing_and_unpublishing_change_the_version_so_caches_follow()
    {
        var page = NewPage();
        page.ReplaceMonitors([Choice(_a, "API")], _now);
        var before = page.Version;
        page.Publish(_now.AddMinutes(1));
        Assert.True(page.IsPublished);
        Assert.Equal(_now.AddMinutes(1), page.PublishedAt);
        Assert.True(page.Version > before);
        var published = page.Version;
        page.Unpublish(_now.AddMinutes(2));
        Assert.False(page.IsPublished);
        Assert.True(page.Version > published);
    }

    [Fact]
    public void Every_change_moves_the_version()
    {
        var page = NewPage();
        var versions = new List<int> { page.Version };
        page.Change(StatusPageSlug.Parse("acme-2", "slug", [])!, new StatusPageDetails("New", null, NoIndex: true), _now);
        versions.Add(page.Version);
        page.ReplaceMonitors([Choice(_a, "API")], _now);
        versions.Add(page.Version);
        Assert.Equal(versions.Distinct().Count(), versions.Count);
        Assert.Equal(("acme-2", "New", (string?)null, true), (page.Slug.Value, page.Title, page.Description, page.NoIndex));
    }

    [Fact]
    public void Monitors_keep_the_chosen_order_and_their_public_names()
    {
        var page = NewPage();
        page.ReplaceMonitors([Choice(_b, "Website"), Choice(_a, "API")], _now);
        Assert.Equal([(_b, "Website", 0), (_a, "API", 1)], page.Monitors.Select(m => (m.MonitorId, m.DisplayName, m.Position)));
        page.ReplaceMonitors([Choice(_a, "Public API")], _now);
        Assert.Equal([(_a, "Public API", 0)], page.Monitors.Select(m => (m.MonitorId, m.DisplayName, m.Position)));
    }

    [Fact]
    public void An_empty_list_unpublishes_nothing_but_cannot_stay_published()
    {
        var page = NewPage();
        page.ReplaceMonitors([Choice(_a, "API")], _now);
        page.Publish(_now);
        var error = Assert.Throws<DomainException>(() => page.ReplaceMonitors([], _now));
        Assert.Equal(ErrorCodes.StatusPageEmpty, error.Code);
        Assert.Single(page.Monitors);
    }

    [Fact]
    public void Wrong_monitor_lists_have_field_errors()
    {
        var page = NewPage();
        var duplicate = Assert.Throws<DomainException>(() => page.ReplaceMonitors([Choice(_a, "API"), Choice(_a, "Again")], _now));
        Assert.Contains(("monitors[1].monitorId", "duplicate_name"), duplicate.Errors.Select(e => (e.Field, e.Code)));
        var unnamed = Assert.Throws<DomainException>(() => page.ReplaceMonitors([Choice(_a, " ")], _now));
        Assert.Contains(("monitors[0].displayName", "required"), unnamed.Errors.Select(e => (e.Field, e.Code)));
        var tooLong = Assert.Throws<DomainException>(() => page.ReplaceMonitors([Choice(_a, new string('x', 61))], _now));
        Assert.Contains(("monitors[0].displayName", "too_long"), tooLong.Errors.Select(e => (e.Field, e.Code)));
        var many = Enumerable.Range(0, StatusPage.MaxMonitors + 1).Select(i => Choice(Guid.CreateVersion7(), $"M{i}")).ToList();
        var tooMany = Assert.Throws<DomainException>(() => page.ReplaceMonitors(many, _now));
        Assert.Contains(("monitors", "too_many"), tooMany.Errors.Select(e => (e.Field, e.Code)));
        Assert.Empty(page.Monitors);
    }

    [Theory]
    [InlineData(null, "", "title", "required")]
    [InlineData(101, "", "title", "too_long")]
    [InlineData(10, "501", "description", "too_long")]
    public void Details_are_checked(int? titleLength, string description, string field, string code)
    {
        var errors = new List<FieldError>();
        StatusPageDetails.Parse(
            titleLength is { } n ? new string('t', n) : null,
            description == "501" ? new string('d', 501) : null,
            noIndex: null,
            errors);
        Assert.Contains((field, code), errors.Select(e => (e.Field, e.Code)));
    }

    [Fact]
    public void An_empty_description_is_no_description_and_noindex_is_off_by_default()
    {
        var errors = new List<FieldError>();
        var details = StatusPageDetails.Parse("Title", "  ", noIndex: null, errors);
        Assert.Empty(errors);
        Assert.Equal(new StatusPageDetails("Title", null, NoIndex: false), details);
    }
}

public sealed class PublicStateTests
{
    [Fact]
    public void Without_an_open_incident_a_monitor_is_operational() =>
        Assert.Equal(PublicState.Operational, PublicStatus.Of(openIncidentCause: null, isPaused: false, hasResults: true));

    [Fact]
    public void A_slow_monitor_is_degraded() =>
        Assert.Equal(PublicState.Degraded, PublicStatus.Of(CheckErrorType.TooSlow, isPaused: false, hasResults: true));

    [Theory]
    [InlineData(CheckErrorType.Timeout)]
    [InlineData(CheckErrorType.UnexpectedStatus)]
    [InlineData(CheckErrorType.Dns)]
    [InlineData(CheckErrorType.BodyMismatch)]
    public void Any_other_open_incident_is_down(CheckErrorType cause) =>
        Assert.Equal(PublicState.Down, PublicStatus.Of(cause, isPaused: false, hasResults: true));

    [Fact]
    public void A_paused_or_never_checked_monitor_is_unknown_not_operational()
    {
        Assert.Equal(PublicState.Unknown, PublicStatus.Of(null, isPaused: true, hasResults: true));
        Assert.Equal(PublicState.Unknown, PublicStatus.Of(null, isPaused: false, hasResults: false));
    }

    [Theory]
    [InlineData(new PublicState[0], PublicState.Unknown)]
    [InlineData(new[] { PublicState.Operational, PublicState.Operational }, PublicState.Operational)]
    [InlineData(new[] { PublicState.Operational, PublicState.Unknown }, PublicState.Operational)]
    [InlineData(new[] { PublicState.Unknown, PublicState.Unknown }, PublicState.Unknown)]
    [InlineData(new[] { PublicState.Operational, PublicState.Degraded }, PublicState.Degraded)]
    [InlineData(new[] { PublicState.Degraded, PublicState.Down, PublicState.Operational }, PublicState.Down)]
    public void The_page_shows_the_worst_known_state(PublicState[] states, PublicState expected) =>
        Assert.Equal(expected, PublicStatus.Worst(states));
}
