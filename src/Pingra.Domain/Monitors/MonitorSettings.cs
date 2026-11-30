using System.Text;
using Pingra.Domain.Common;

namespace Pingra.Domain.Monitors;

/// <summary>Stored and serialized by name.</summary>
public enum MonitorState
{
    Unknown,
    Up,
    Down,
}

/// <summary>Stored and serialized by name, which is the HTTP method itself.</summary>
/// <summary>What a check changed. Unknown to Up is not a transition, nothing was wrong before.</summary>
public enum StateTransition
{
    None,
    WentDown,
    Recovered,
}

public enum MonitorMethod
{
    GET,
    HEAD,
    POST,
}

public sealed record MonitorName
{
    public const int MaxLength = 100;

    private MonitorName(string value) => Value = value;

    public string Value { get; }

    public static MonitorName? Parse(string? value, string field, List<FieldError> errors)
    {
        var before = errors.Count;
        var text = FieldRules.Text(value, field, MaxLength, errors);
        return errors.Count > before ? null : new MonitorName(text);
    }

    public static MonitorName FromStorage(string value) => new(value);

    public override string ToString() => Value;
}

/// <summary>Seconds between two checks. The plan of the organization may ask for more than the minimum here.</summary>
public sealed record CheckInterval
{
    public const int MinSeconds = 30;
    public const int MaxSeconds = 86_400;

    private CheckInterval(int seconds) => Seconds = seconds;

    public int Seconds { get; }

    public TimeSpan Duration => TimeSpan.FromSeconds(Seconds);

    public static CheckInterval? Parse(int? seconds, string field, List<FieldError> errors)
    {
        if (seconds is null)
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "This field is required."));
            return null;
        }

        if (seconds is < MinSeconds or > MaxSeconds)
        {
            errors.Add(new FieldError(field, ErrorCodes.OutOfRange, $"Must be between {MinSeconds} and {MaxSeconds} seconds."));
            return null;
        }

        return new CheckInterval(seconds.Value);
    }

    public static CheckInterval FromStorage(int seconds) => new(seconds);
}

/// <summary>What is requested. A body exists only for POST.</summary>
public sealed record MonitorTarget
{
    public const int MaxBodyBytes = 10 * 1024;

    private MonitorTarget(MonitorUrl url, MonitorMethod method, string? body)
    {
        Url = url;
        Method = method;
        Body = body;
    }

    public MonitorUrl Url { get; }

    public MonitorMethod Method { get; }

    public string? Body { get; }

    public static MonitorTarget? Create(MonitorUrl? url, MonitorMethod? method, string? body, List<FieldError> errors)
    {
        var text = string.IsNullOrEmpty(body) ? null : body;
        if (text is not null && Encoding.UTF8.GetByteCount(text) > MaxBodyBytes)
        {
            errors.Add(new FieldError("body", ErrorCodes.TooLong, $"At most {MaxBodyBytes} bytes are allowed."));
            return null;
        }

        // PostgreSQL text cannot store NUL.
        if (text?.Contains('\0') == true)
        {
            errors.Add(new FieldError("body", ErrorCodes.InvalidFormat, "NUL characters are not allowed."));
            return null;
        }

        if (text is not null && method is not null and not MonitorMethod.POST)
        {
            errors.Add(new FieldError("body", ErrorCodes.NotAllowedForMethod, "Only POST requests can have a body."));
            return null;
        }

        return url is null || method is null ? null : new MonitorTarget(url, method.Value, text);
    }

    /// <summary>URL and body may contain credentials.</summary>
    public override string ToString() => nameof(MonitorTarget);
}

/// <summary>When it is requested, and how long the answer may take.</summary>
public sealed record MonitorSchedule
{
    public const int MinTimeoutSeconds = 1;
    public const int MaxTimeoutSeconds = 60;
    public const int DefaultTimeoutSeconds = 10;

    private MonitorSchedule(CheckInterval interval, int timeoutSeconds)
    {
        Interval = interval;
        TimeoutSeconds = timeoutSeconds;
    }

    public CheckInterval Interval { get; }

    public int TimeoutSeconds { get; }

    public static MonitorSchedule? Create(CheckInterval? interval, int timeoutSeconds, List<FieldError> errors)
    {
        if (timeoutSeconds is < MinTimeoutSeconds or > MaxTimeoutSeconds)
        {
            errors.Add(new FieldError(
                "timeoutSeconds", ErrorCodes.OutOfRange, $"Must be between {MinTimeoutSeconds} and {MaxTimeoutSeconds} seconds."));
            return null;
        }

        if (interval is not null && timeoutSeconds > interval.Seconds)
        {
            errors.Add(new FieldError("timeoutSeconds", ErrorCodes.ExceedsInterval, "Must not be longer than the interval."));
            return null;
        }

        return interval is null ? null : new MonitorSchedule(interval, timeoutSeconds);
    }
}

/// <summary>When a check is a success, and how many results in a row change the state.</summary>
public sealed record MonitorExpectations
{
    public const int MinMaxResponseMs = 100;
    public const int MaxMaxResponseMs = 60_000;
    public const int MaxBodyContainsLength = 200;
    public const int MinThreshold = 1;
    public const int MaxThreshold = 10;
    public const int DefaultFailureThreshold = 3;
    public const int DefaultRecoveryThreshold = 2;

    private MonitorExpectations(
        ExpectedStatus status, int? maxResponseMs, string? bodyContains, int failureThreshold, int recoveryThreshold)
    {
        Status = status;
        MaxResponseMs = maxResponseMs;
        BodyContains = bodyContains;
        FailureThreshold = failureThreshold;
        RecoveryThreshold = recoveryThreshold;
    }

    public ExpectedStatus Status { get; }

    public int? MaxResponseMs { get; }

    public string? BodyContains { get; }

    public int FailureThreshold { get; }

    public int RecoveryThreshold { get; }

    public static MonitorExpectations? Create(
        ExpectedStatus? status,
        int? maxResponseMs,
        string? bodyContains,
        int failureThreshold,
        int recoveryThreshold,
        List<FieldError> errors)
    {
        var before = errors.Count;
        if (maxResponseMs is < MinMaxResponseMs or > MaxMaxResponseMs)
        {
            errors.Add(new FieldError(
                "maxResponseMs", ErrorCodes.OutOfRange, $"Must be between {MinMaxResponseMs} and {MaxMaxResponseMs} milliseconds."));
        }

        var text = string.IsNullOrEmpty(bodyContains) ? null : bodyContains;
        if (text?.Length > MaxBodyContainsLength)
        {
            errors.Add(new FieldError("bodyContains", ErrorCodes.TooLong, $"At most {MaxBodyContainsLength} characters are allowed."));
        }
        else if (text?.Contains('\0') == true)
        {
            errors.Add(new FieldError("bodyContains", ErrorCodes.InvalidFormat, "NUL characters are not allowed."));
        }

        CheckThreshold(failureThreshold, "failureThreshold", errors);
        CheckThreshold(recoveryThreshold, "recoveryThreshold", errors);
        return errors.Count > before || status is null
            ? null
            : new MonitorExpectations(status, maxResponseMs, text, failureThreshold, recoveryThreshold);
    }

    /// <summary>Null when the text can be found in an answer to this method. HEAD answers have no body.</summary>
    public static FieldError? CheckMethod(MonitorMethod method, string? bodyContains) =>
        method is MonitorMethod.HEAD && bodyContains is not null
            ? new FieldError("bodyContains", ErrorCodes.BodyContainsNotAllowedForHead, "Responses to HEAD have no body to search.")
            : null;

    private static void CheckThreshold(int value, string field, List<FieldError> errors)
    {
        if (value is < MinThreshold or > MaxThreshold)
        {
            errors.Add(new FieldError(field, ErrorCodes.OutOfRange, $"Must be between {MinThreshold} and {MaxThreshold}."));
        }
    }
}
