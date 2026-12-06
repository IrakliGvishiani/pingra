using Pingra.Domain.Checks;
using Pingra.Domain.Common;

namespace Pingra.Domain.Monitors;

/// <summary>
/// An HTTP endpoint that is checked on a schedule. OrganizationId is assigned from the current tenant on save.
/// State and counters change only through recorded checks.
/// </summary>
public sealed class Monitor : ITenantEntity
{
    /// <summary>The jitter is at most a tenth of the interval and at most this.</summary>
    public static readonly TimeSpan MaxJitter = TimeSpan.FromSeconds(15);

    /// <summary>Checks on request are not closer together than this.</summary>
    public static readonly TimeSpan CheckRequestInterval = TimeSpan.FromSeconds(10);

    private List<MonitorHeader> _headers = [];

    private Monitor()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public MonitorName Name { get; private set; } = null!;

    public MonitorUrl Url { get; private set; } = null!;

    public MonitorMethod Method { get; private set; }

    public IReadOnlyList<MonitorHeader> Headers => _headers;

    public string? Body { get; private set; }

    public ExpectedStatus ExpectedStatus { get; private set; } = null!;

    public int? MaxResponseMs { get; private set; }

    public string? BodyContains { get; private set; }

    public CheckInterval Interval { get; private set; } = null!;

    public int TimeoutSeconds { get; private set; }

    public int FailureThreshold { get; private set; }

    public int RecoveryThreshold { get; private set; }

    public bool IsPaused { get; private set; }

    public MonitorState State { get; private set; }

    public int ConsecutiveFailures { get; private set; }

    public int ConsecutiveSuccesses { get; private set; }

    public DateTimeOffset? LastCheckedAt { get; private set; }

    public int? LastStatusCode { get; private set; }

    public int? LastResponseMs { get; private set; }

    public CheckErrorType? LastErrorType { get; private set; }

    /// <summary>Changes with everything that a check depends on, so that a result about old settings is recognized.</summary>
    public int SettingsVersion { get; private set; }

    public DateTimeOffset NextRunAt { get; private set; }

    /// <summary>Since when the secret settings cannot be read. Owners and Admins were told then, and not again until it ends.</summary>
    public DateTimeOffset? ConfigErrorNotifiedAt { get; private set; }

    /// <summary>Its secrets cannot be read. True until a check worked again, so also right after they were entered.</summary>
    public bool NeedsSecretReentry => ConfigErrorNotifiedAt is not null;

    /// <summary>When somebody last asked for a check.</summary>
    public DateTimeOffset? CheckRequestedAt { get; private set; }

    public string? LeaseOwner { get; private set; }

    public DateTimeOffset? LeaseUntil { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Monitor Create(
        MonitorName name,
        MonitorTarget target,
        MonitorSchedule schedule,
        MonitorExpectations expectations,
        IReadOnlyList<MonitorHeader> headers,
        DateTimeOffset now)
    {
        var monitor = new Monitor { Id = Guid.CreateVersion7(now), CreatedAt = now, NextRunAt = now };
        monitor.Rename(name, now);
        monitor.ChangeTargetAndExpectations(target, expectations, now);
        monitor.ChangeSchedule(schedule, now);
        monitor.ReplaceHeaders(headers, now);
        return monitor;
    }

    public void Rename(MonitorName name, DateTimeOffset now)
    {
        Name = name;
        UpdatedAt = now;
    }

    /// <summary>
    /// Stored secrets belong to the origin they were entered for. They are dropped when it changes, so that nobody can
    /// send them to another server by editing the URL.
    /// </summary>
    public void ChangeTarget(MonitorTarget target, DateTimeOffset now)
    {
        RequireMatch(target.Method, BodyContains);
        if (Url is not null && !Url.HasSameOrigin(target.Url))
        {
            _headers = [.. _headers.Where(h => !h.IsSecret)];
        }

        Url = target.Url;
        Method = target.Method;
        Body = target.Body;
        SettingsVersion++;
        UpdatedAt = now;
    }

    public void ChangeSchedule(MonitorSchedule schedule, DateTimeOffset now)
    {
        Interval = schedule.Interval;
        TimeoutSeconds = schedule.TimeoutSeconds;
        SettingsVersion++;
        UpdatedAt = now;

        // A shorter interval applies at once and not only after the next run of the old one.
        var latest = now + schedule.Interval.Duration;
        if (NextRunAt > latest)
        {
            NextRunAt = latest;
        }
    }

    public void ChangeExpectations(MonitorExpectations expectations, DateTimeOffset now)
    {
        RequireMatch(Method, expectations.BodyContains);
        ExpectedStatus = expectations.Status;
        MaxResponseMs = expectations.MaxResponseMs;
        BodyContains = expectations.BodyContains;
        FailureThreshold = expectations.FailureThreshold;
        RecoveryThreshold = expectations.RecoveryThreshold;
        SettingsVersion++;
        UpdatedAt = now;
    }

    /// <summary>Both at once, for changes that are only valid together.</summary>
    public void ChangeTargetAndExpectations(MonitorTarget target, MonitorExpectations expectations, DateTimeOffset now)
    {
        RequireMatch(target.Method, expectations.BodyContains);
        BodyContains = null;
        ChangeTarget(target, now);
        ChangeExpectations(expectations, now);
    }

    public void ReplaceHeaders(IReadOnlyList<MonitorHeader> headers, DateTimeOffset now)
    {
        if (headers.Count > MonitorHeader.MaxCount)
        {
            throw DomainException.Invalid(new FieldError(
                "headers", ErrorCodes.TooMany, $"At most {MonitorHeader.MaxCount} headers are allowed."));
        }

        if (headers.DistinctBy(h => h.Name, StringComparer.OrdinalIgnoreCase).Count() != headers.Count)
        {
            throw DomainException.Invalid(new FieldError("headers", ErrorCodes.DuplicateName, "Header names must be unique."));
        }

        _headers = [.. headers];
        SettingsVersion++;
        UpdatedAt = now;
    }

    public MonitorHeader? FindHeader(string name) => _headers.Find(h => h.HasName(name));

    /// <summary>False when it was paused already.</summary>
    public bool Pause(DateTimeOffset now)
    {
        if (IsPaused)
        {
            return false;
        }

        IsPaused = true;
        UpdatedAt = now;
        return true;
    }

    /// <summary>False when it was not paused. A resumed monitor is due at once.</summary>
    public bool Resume(DateTimeOffset now)
    {
        if (!IsPaused)
        {
            return false;
        }

        IsPaused = false;
        NextRunAt = now;
        UpdatedAt = now;
        return true;
    }

    /// <summary>
    /// Counts the result and moves the state. Not an edit, so UpdatedAt stays. An outcome that says nothing about the target
    /// is only kept as the last one.
    /// </summary>
    public StateTransition RecordCheck(CheckOutcome outcome, DateTimeOffset now)
    {
        LastCheckedAt = now;
        LastStatusCode = outcome.StatusCode;
        LastResponseMs = outcome.ResponseMs;
        LastErrorType = outcome.Failure?.Type;
        if (!outcome.AffectsState)
        {
            return StateTransition.None;
        }

        ConsecutiveFailures = outcome.Success ? 0 : ConsecutiveFailures + 1;
        ConsecutiveSuccesses = outcome.Success ? ConsecutiveSuccesses + 1 : 0;

        if (State is not MonitorState.Down && ConsecutiveFailures >= FailureThreshold)
        {
            State = MonitorState.Down;
            return StateTransition.WentDown;
        }

        if (State is MonitorState.Down && ConsecutiveSuccesses >= RecoveryThreshold)
        {
            State = MonitorState.Up;
            return StateTransition.Recovered;
        }

        if (State is MonitorState.Unknown && outcome.Success)
        {
            State = MonitorState.Up;
        }

        return StateTransition.None;
    }

    /// <summary>
    /// The end of a check by the worker that holds the lease. Without the lease nothing changes, a stale worker cannot
    /// overwrite anything. A result about old settings is discarded and the monitor is due at once.
    /// </summary>
    public CheckCompletion CompleteCheck(string workerId, int settingsVersion, CheckOutcome outcome, DateTimeOffset now, double jitter)
    {
        if (LeaseOwner != workerId || !(LeaseUntil > now))
        {
            return new CheckCompletion(CompletionStatus.LeaseLost);
        }

        LeaseOwner = null;
        LeaseUntil = null;
        if (SettingsVersion != settingsVersion)
        {
            NextRunAt = now;
            return new CheckCompletion(CompletionStatus.SettingsChanged);
        }

        if (IsPaused)
        {
            // The result is kept, but a paused monitor neither changes nor runs again.
            return new CheckCompletion(CompletionStatus.Recorded);
        }

        var transition = RecordCheck(outcome, now);
        var (began, ended) = TrackConfigurationError(outcome, now);
        ScheduleNext(now, jitter);
        return new CheckCompletion(CompletionStatus.Recorded, transition, began, ended);
    }

    /// <summary>
    /// One interval from now. Missed intervals are not caught up. The jitter, from -1 to 1, spreads monitors that would
    /// otherwise always run at the same moment.
    /// </summary>
    public void ScheduleNext(DateTimeOffset now, double jitter)
    {
        var range = Math.Min(Interval.Seconds / 10.0, MaxJitter.TotalSeconds);
        var bounded = double.IsNaN(jitter) ? 0 : Math.Clamp(jitter, -1, 1);
        NextRunAt = now + Interval.Duration + TimeSpan.FromSeconds(range * bounded);
    }

    /// <summary>Makes the monitor due. Not an edit, so UpdatedAt stays.</summary>
    public void RequestCheck(DateTimeOffset now)
    {
        if (IsPaused)
        {
            throw DomainException.Conflict(ErrorCodes.MonitorPaused, "A paused monitor is not checked.");
        }

        if (CheckRequestedAt is { } last && now < last + CheckRequestInterval)
        {
            throw DomainException.Conflict(
                ErrorCodes.CheckNowTooSoon, $"A check can be requested every {CheckRequestInterval.TotalSeconds:0} seconds.");
        }

        CheckRequestedAt = now;
        NextRunAt = now;
    }

    /// <summary>
    /// Began: the first result of an episode. Ended: the result that ends one. Only a result of the target ends it, not another
    /// fault of ours.
    /// </summary>
    private (bool Began, bool Ended) TrackConfigurationError(CheckOutcome outcome, DateTimeOffset now)
    {
        if (outcome.AffectsState)
        {
            var ended = ConfigErrorNotifiedAt is not null;
            ConfigErrorNotifiedAt = null; // the target answered or failed, so the secrets could be read
            return (false, ended);
        }

        if (outcome.Failure?.Type is not CheckErrorType.ConfigurationError)
        {
            return (false, false); // another fault of ours says nothing about the secrets
        }

        var first = ConfigErrorNotifiedAt is null;
        ConfigErrorNotifiedAt ??= now;
        return (first, false);
    }

    /// <summary>Rows that were saved before this rule existed stay readable, only changes are refused.</summary>
    private static void RequireMatch(MonitorMethod method, string? bodyContains)
    {
        if (MonitorExpectations.CheckMethod(method, bodyContains) is { } error)
        {
            throw DomainException.Invalid(error);
        }
    }
}
