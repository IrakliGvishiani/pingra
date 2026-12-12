using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Organizations;

/// <summary>Limits of a subscription plan. Plans are global reference data, not tenant data.</summary>
public sealed class Plan
{
    public const int MaxApiRequestsPerMinute = 10_000;

    public const int NameMaxLength = 50;

    /// <summary>Runs kept in the history of the request runner, per organization.</summary>
    public const int MaxRequestHistorySize = 1000;

    public static readonly Guid FreeId = new("019ad0a8-0000-7000-8000-000000000101");
    public static readonly Guid ProId = new("019ad0a8-0000-7000-8000-000000000102");

    private Plan()
    {
    }

    public static IReadOnlyList<Plan> Seed =>
    [
        Define(FreeId, "Free", maxMonitors: 5, minIntervalSeconds: 300, rawRetentionDays: 7, maxChannels: 1, maxApiKeys: 1, maxStatusPages: 1, apiRequestsPerMinute: 60, requestRunsPerMinute: 10, requestRunsPerDay: 100, requestHistorySize: 20),
        Define(ProId, "Pro", maxMonitors: 50, minIntervalSeconds: 30, rawRetentionDays: 30, maxChannels: 10, maxApiKeys: 10, maxStatusPages: 5, apiRequestsPerMinute: 600, requestRunsPerMinute: 60, requestRunsPerDay: 2000, requestHistorySize: 200),
    ];

    public Guid Id { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public int MaxMonitors { get; private set; }

    public int MinIntervalSeconds { get; private set; }

    public int RawRetentionDays { get; private set; }

    public int MaxChannels { get; private set; }

    public int MaxApiKeys { get; private set; }

    /// <summary>Requests per minute for all API keys of an organization together (ADR 0019).</summary>
    public int ApiRequestsPerMinute { get; private set; }

    public int MaxStatusPages { get; private set; }

    /// <summary>Requests of the request runner per minute, for all members of an organization together (ADR 0023).</summary>
    public int RequestRunsPerMinute { get; private set; }

    /// <summary>The same per day: a bucket that refills continuously over 24 hours, not a calendar day.</summary>
    public int RequestRunsPerDay { get; private set; }

    /// <summary>How many runs the history keeps per organization; older ones are removed when a run is added.</summary>
    public int RequestHistorySize { get; private set; }

    /// <summary>Paused monitors count, too.</summary>
    public void EnsureRoomForMonitor(int usage) => EnsureRoom(usage, MaxMonitors, "monitors");

    /// <summary>Disabled channels count, too.</summary>
    public void EnsureRoomForChannel(int usage) => EnsureRoom(usage, MaxChannels, "alert channels");

    /// <summary>Revoked keys do not count; expired ones do until they are revoked.</summary>
    public void EnsureRoomForApiKey(int activeKeys) => EnsureRoom(activeKeys, MaxApiKeys, "API keys");

    /// <summary>Unpublished pages count, too.</summary>
    public void EnsureRoomForStatusPage(int usage) => EnsureRoom(usage, MaxStatusPages, "status pages");

    /// <summary>Null when the plan allows the interval.</summary>
    public FieldError? CheckInterval(CheckInterval interval, string field) => interval.Seconds < MinIntervalSeconds
        ? new FieldError(field, ErrorCodes.IntervalBelowPlanMinimum, $"The {Name} plan allows intervals from {MinIntervalSeconds} seconds.")
        : null;

    /// <summary>Plans are written by developers, so a wrong one is a programming error and not a domain error.</summary>
    public static Plan Define(
        Guid id,
        string name,
        int maxMonitors,
        int minIntervalSeconds,
        int rawRetentionDays,
        int maxChannels,
        int maxApiKeys,
        int maxStatusPages,
        int apiRequestsPerMinute,
        int requestRunsPerMinute = 10,
        int requestRunsPerDay = 100,
        int requestHistorySize = 20)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, NameMaxLength, nameof(name));
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMonitors);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minIntervalSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rawRetentionDays);
        ArgumentOutOfRangeException.ThrowIfNegative(maxChannels);
        ArgumentOutOfRangeException.ThrowIfNegative(maxApiKeys);
        ArgumentOutOfRangeException.ThrowIfNegative(maxStatusPages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(apiRequestsPerMinute);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(apiRequestsPerMinute, MaxApiRequestsPerMinute);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestRunsPerMinute);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(requestRunsPerMinute, MaxApiRequestsPerMinute);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestRunsPerDay);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(requestRunsPerDay, MaxApiRequestsPerMinute);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestHistorySize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(requestHistorySize, MaxRequestHistorySize);

        return new Plan
        {
            Id = id,
            Name = name,
            MaxMonitors = maxMonitors,
            MinIntervalSeconds = minIntervalSeconds,
            RawRetentionDays = rawRetentionDays,
            MaxChannels = maxChannels,
            MaxApiKeys = maxApiKeys,
            MaxStatusPages = maxStatusPages,
            ApiRequestsPerMinute = apiRequestsPerMinute,
            RequestRunsPerMinute = requestRunsPerMinute,
            RequestRunsPerDay = requestRunsPerDay,
            RequestHistorySize = requestHistorySize,
        };
    }

    private void EnsureRoom(int usage, int limit, string what)
    {
        if (usage >= limit)
        {
            throw new DomainException(ErrorKind.Forbidden, ErrorCodes.PlanLimitReached, $"The {Name} plan allows {limit} {what}.")
            {
                Extensions = new Dictionary<string, object> { ["limit"] = limit, ["usage"] = usage },
            };
        }
    }
}
