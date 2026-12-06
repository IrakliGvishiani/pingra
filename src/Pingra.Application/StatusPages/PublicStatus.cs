using Pingra.Domain.Common;

namespace Pingra.Application.StatusPages;

/// <summary>One day of a monitor on the public page. Without counted checks the uptime is null: no data, not 100 %.</summary>
public sealed record PublicDayDto(DateOnly Date, int Checks, int Failures, double? UptimePercent);

/// <summary>A monitor as visitors see it: only its public name, never its id, real name or URL.</summary>
public sealed record PublicMonitorDto(string Name, string State, double? UptimePercent, IReadOnlyList<PublicDayDto> Days);

/// <summary>An incident as visitors see it: no cause, no status code, no ids.</summary>
public sealed record PublicIncidentDto(string Monitor, DateTimeOffset StartedAt, DateTimeOffset? ResolvedAt, long DurationSeconds, bool Ongoing);

/// <summary>The read model of a published status page. Everything in it may be public.</summary>
public sealed record PublicStatusPageDto(
    string Title,
    string? Description,
    bool NoIndex,
    string State,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<PublicMonitorDto> Monitors,
    IReadOnlyList<PublicIncidentDto> Incidents);

/// <summary>A published page found by its slug: only what is needed to read it and to key the cache.</summary>
public sealed record PublishedPage(Guid Id, Guid OrganizationId, int Version);

/// <summary>
/// The one reader that works without a member (docs/adr/0017). It finds a published page across organizations, and then
/// reads only inside the organization of that page.
/// </summary>
public interface IPublicStatusReader
{
    Task<PublishedPage?> FindPublishedAsync(string slug, CancellationToken ct);

    Task<PublicStatusPageDto> ReadAsync(PublishedPage page, CancellationToken ct);
}

/// <summary>A short-lived cache of read models, keyed by page version and organization version, so that changes are seen at once.</summary>
public interface IPublicStatusCache
{
    Task<PublicStatusPageDto> GetOrAddAsync(PublishedPage page, Func<Task<PublicStatusPageDto>> read);
}

/// <summary>
/// Tells the public status pages of an organization that what they show has changed: an incident opened or closed, a monitor
/// was paused (ADR 0016). Call it after the transaction is committed, so that a page read after the signal sees the change.
/// Best effort: it does not fail when the signal cannot be sent; the short cache lifetime is the safety net.
/// </summary>
public interface IStatusPageChanges
{
    Task OrganizationChangedAsync(Guid organizationId, CancellationToken ct);
}

public sealed class GetPublicStatusPage(IPublicStatusReader reader, IPublicStatusCache cache)
{
    /// <summary>Unknown and unpublished slugs end in the same error, so that slugs cannot be found out.</summary>
    public async Task<PublicStatusPageDto> ExecuteAsync(string slug, CancellationToken ct)
    {
        var page = await reader.FindPublishedAsync(slug, ct) ?? throw NotFound();
        return await cache.GetOrAddAsync(page, () => reader.ReadAsync(page, ct));
    }

    private static DomainException NotFound() =>
        DomainException.NotFound(ErrorCodes.StatusPageNotFound, "There is no status page at this address.");
}
