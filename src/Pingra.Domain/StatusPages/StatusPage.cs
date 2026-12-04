using Pingra.Domain.Checks;
using Pingra.Domain.Common;

namespace Pingra.Domain.StatusPages;

/// <summary>
/// The public address of a status page: lower-case letters, digits and single inner hyphens. Unique across all
/// organizations, because it is the whole URL. Names that belong to the application are reserved.
/// </summary>
public sealed record StatusPageSlug
{
    public const int MinLength = 3;
    public const int MaxLength = 50;

    private static readonly HashSet<string> _reserved = new(StringComparer.Ordinal)
    {
        "about", "admin", "api", "app", "assets", "auth", "billing", "docs", "health", "help", "login", "logout", "new",
        "o", "organizations", "pingra", "public", "register", "settings", "static", "status", "support", "www",
    };

    private StatusPageSlug(string value) => Value = value;

    public string Value { get; }

    /// <summary>Null when the input is invalid; the reason is added to <paramref name="errors"/>.</summary>
    public static StatusPageSlug? Parse(string? value, string field, List<FieldError> errors)
    {
        var slug = value?.Trim() ?? string.Empty;
        if (slug.Length == 0)
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "This field is required."));
            return null;
        }

        if (!HasValidFormat(slug))
        {
            errors.Add(new FieldError(
                field, ErrorCodes.InvalidFormat, $"Use {MinLength} to {MaxLength} lower-case letters, digits and single hyphens between them."));
            return null;
        }

        if (_reserved.Contains(slug))
        {
            errors.Add(new FieldError(field, ErrorCodes.Reserved, "This slug is reserved."));
            return null;
        }

        return new StatusPageSlug(slug);
    }

    /// <summary>For values that were validated when they were saved.</summary>
    public static StatusPageSlug FromStorage(string value) => new(value);

    public override string ToString() => Value;

    private static bool HasValidFormat(string slug) =>
        slug.Length is >= MinLength and <= MaxLength
        && slug.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')
        && slug[0] != '-'
        && slug[^1] != '-'
        && !slug.Contains("--", StringComparison.Ordinal);
}

/// <summary>What visitors read at the top of the page, and whether search engines are asked not to index it.</summary>
public sealed record StatusPageDetails(string Title, string? Description, bool NoIndex)
{
    public const int TitleMaxLength = 100;
    public const int DescriptionMaxLength = 500;

    public static StatusPageDetails Parse(string? title, string? description, bool? noIndex, List<FieldError> errors)
    {
        var parsedTitle = FieldRules.Text(title, "title", TitleMaxLength, errors);
        string? parsedDescription = null;
        if (!string.IsNullOrWhiteSpace(description))
        {
            parsedDescription = FieldRules.Text(description, "description", DescriptionMaxLength, errors);
        }

        return new StatusPageDetails(parsedTitle, parsedDescription, noIndex ?? false);
    }
}

/// <summary>A monitor as it is asked for: the public name is checked by the page.</summary>
public sealed record StatusPageMonitorChoice(Guid MonitorId, string? DisplayName);

/// <summary>A monitor shown on a status page under its public name. The real name and URL are never public.</summary>
public sealed class StatusPageMonitor : ITenantEntity
{
    public const int DisplayNameMaxLength = 60;

    private StatusPageMonitor()
    {
    }

    public Guid StatusPageId { get; private set; }

    public Guid OrganizationId { get; private set; }

    public Guid MonitorId { get; private set; }

    public string DisplayName { get; private set; } = string.Empty;

    public int Position { get; private set; }

    internal static StatusPageMonitor Create(Guid statusPageId, Guid monitorId, string displayName, int position) => new()
    {
        StatusPageId = statusPageId,
        MonitorId = monitorId,
        DisplayName = displayName,
        Position = position,
    };
}

/// <summary>
/// A public status page of an organization. Nothing is public until it is published, and a published page always shows
/// at least one monitor. Every change moves <see cref="Version"/>, which the public read model uses as its cache key.
/// </summary>
public sealed class StatusPage : ITenantEntity
{
    public const int MaxMonitors = 50;

    private readonly List<StatusPageMonitor> _monitors = [];

    private StatusPage()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public StatusPageSlug Slug { get; private set; } = null!;

    public string Title { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public bool NoIndex { get; private set; }

    public bool IsPublished { get; private set; }

    public DateTimeOffset? PublishedAt { get; private set; }

    public int Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<StatusPageMonitor> Monitors => _monitors.OrderBy(m => m.Position).ToList();

    public static StatusPage Create(StatusPageSlug slug, StatusPageDetails details, DateTimeOffset now)
    {
        var page = new StatusPage { Id = Guid.CreateVersion7(now), CreatedAt = now };
        page.Apply(slug, details, now);
        return page;
    }

    public void Change(StatusPageSlug slug, StatusPageDetails details, DateTimeOffset now) => Apply(slug, details, now);

    /// <summary>Replaces the shown monitors in the given order. Whether they belong to the organization is checked outside.</summary>
    public void ReplaceMonitors(IReadOnlyList<StatusPageMonitorChoice> choices, DateTimeOffset now)
    {
        var errors = new List<FieldError>();
        if (choices.Count > MaxMonitors)
        {
            errors.Add(new FieldError("monitors", ErrorCodes.TooMany, $"At most {MaxMonitors} monitors are allowed."));
            FieldRules.ThrowIfAny(errors);
        }

        var seen = new HashSet<Guid>();
        var names = new List<string>();
        for (var i = 0; i < choices.Count; i++)
        {
            if (!seen.Add(choices[i].MonitorId))
            {
                errors.Add(new FieldError($"monitors[{i}].monitorId", ErrorCodes.DuplicateName, "Each monitor can be shown once."));
            }

            names.Add(FieldRules.Text(choices[i].DisplayName, $"monitors[{i}].displayName", StatusPageMonitor.DisplayNameMaxLength, errors));
        }

        FieldRules.ThrowIfAny(errors);
        if (IsPublished && choices.Count == 0)
        {
            throw EmptyError();
        }

        _monitors.Clear();
        _monitors.AddRange(choices.Select((c, i) => StatusPageMonitor.Create(Id, c.MonitorId, names[i], i)));
        Touch(now);
    }

    public void Publish(DateTimeOffset now)
    {
        if (_monitors.Count == 0)
        {
            throw EmptyError();
        }

        IsPublished = true;
        PublishedAt = now;
        Touch(now);
    }

    public void Unpublish(DateTimeOffset now)
    {
        IsPublished = false;
        Touch(now);
    }

    private static DomainException EmptyError() =>
        DomainException.Conflict(ErrorCodes.StatusPageEmpty, "A published status page shows at least one monitor.");

    private void Apply(StatusPageSlug slug, StatusPageDetails details, DateTimeOffset now)
    {
        Slug = slug;
        Title = details.Title;
        Description = details.Description;
        NoIndex = details.NoIndex;
        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }
}

/// <summary>Stored and serialized by name.</summary>
public enum PublicState
{
    Unknown,
    Operational,
    Degraded,
    Down,
}

/// <summary>How a monitor looks to visitors, derived from its open incident.</summary>
public static class PublicStatus
{
    /// <summary>
    /// No open incident: operational. An open incident because the target is too slow: degraded. Any other open incident:
    /// down. A paused monitor, or one without any result, is unknown: Pingra cannot say it is fine.
    /// </summary>
    public static PublicState Of(CheckErrorType? openIncidentCause, bool isPaused, bool hasResults) => openIncidentCause switch
    {
        CheckErrorType.TooSlow => PublicState.Degraded,
        not null => PublicState.Down,
        null when isPaused || !hasResults => PublicState.Unknown,
        null => PublicState.Operational,
    };

    /// <summary>The worst known state. Unknown monitors do not make a page look better or worse; only unknown is unknown.</summary>
    public static PublicState Worst(IEnumerable<PublicState> states) =>
        states.Where(s => s is not PublicState.Unknown).DefaultIfEmpty(PublicState.Unknown).Max();
}
