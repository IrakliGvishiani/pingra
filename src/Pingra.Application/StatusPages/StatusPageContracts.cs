using Pingra.Domain.StatusPages;

namespace Pingra.Application.StatusPages;

/// <summary>Status pages of the current organization (tenant filters apply).</summary>
public interface IStatusPages
{
    void Add(StatusPage page);

    void Remove(StatusPage page);

    /// <summary>With its monitors.</summary>
    Task<StatusPage?> FindAsync(Guid id, CancellationToken ct);

    Task<int> CountAsync(CancellationToken ct);

    Task<IReadOnlyList<StatusPage>> ListAsync(CancellationToken ct);
}

/// <summary>The real names of monitors of the current organization, for the admin pages only.</summary>
public interface IMonitorNames
{
    /// <summary>Only ids of monitors of this organization are in the answer.</summary>
    Task<IReadOnlyDictionary<Guid, string>> FindAsync(IReadOnlyCollection<Guid> monitorIds, CancellationToken ct);
}

public sealed record StatusPageMonitorInput(Guid MonitorId, string? DisplayName);

public sealed record StatusPageInput(string? Slug, string? Title, string? Description, bool? NoIndex, IReadOnlyList<StatusPageMonitorInput>? Monitors);

public sealed record ShownMonitorDto(Guid MonitorId, string DisplayName, string MonitorName);

public sealed record StatusPageDto(
    Guid Id,
    string Slug,
    string Title,
    string? Description,
    bool NoIndex,
    bool IsPublished,
    DateTimeOffset? PublishedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ShownMonitorDto> Monitors);

public sealed record StatusPageListItemDto(Guid Id, string Slug, string Title, bool IsPublished, int Monitors, DateTimeOffset UpdatedAt);
