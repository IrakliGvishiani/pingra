namespace Pingra.Domain.Checks;

public enum CheckErrorType
{
    Timeout,
    Dns,
    Connect,
    Tls,
    UnexpectedStatus,
    TooSlow,
    BodyMismatch,
    Blocked,
    TooManyRedirects,
    ConfigurationError,

    /// <summary>A fault of Pingra itself. It says nothing about the target.</summary>
    InternalError,
}

public static class CheckErrorTypes
{
    /// <summary>
    /// False for faults of Pingra: a bug, or a key that cannot read the stored secrets. They are recorded, but they say
    /// nothing about the target, so they never move a monitor, open an incident or count in the uptime.
    /// </summary>
    public static bool ConcernsTarget(this CheckErrorType type) =>
        type is not (CheckErrorType.InternalError or CheckErrorType.ConfigurationError);
}

/// <summary>
/// Why a check failed. Messages are written by this application. They never contain header values, bodies, resolved
/// addresses or query strings, because results are stored and shown.
/// </summary>
public sealed record CheckFailure
{
    public const int MaxMessageLength = 200;

    public CheckFailure(CheckErrorType type, string message)
    {
        Type = type;
        var text = new string([.. message.Select(c => char.IsControl(c) ? ' ' : c)]);
        Message = text.Length <= MaxMessageLength ? text : text[..MaxMessageLength];
    }

    public CheckErrorType Type { get; }

    public string Message { get; }
}

/// <summary>What was measured. The body is only there when a rule needs it, and it can be cut off.</summary>
public sealed record CheckObservation(int StatusCode, int ResponseMs, string? Body)
{
    /// <summary>The body is not for logs.</summary>
    public override string ToString() => $"{StatusCode} in {ResponseMs} ms";
}

/// <summary>The result of one check. Status and time are null when no answer arrived.</summary>
public sealed record CheckOutcome
{
    private CheckOutcome(int? statusCode, int? responseMs, CheckFailure? failure)
    {
        StatusCode = statusCode;
        ResponseMs = responseMs;
        Failure = failure;
    }

    public bool Success => Failure is null;

    /// <summary>False when the check says nothing about the target, so that a fault of ours never takes a monitor down.</summary>
    public bool AffectsState => Failure?.Type.ConcernsTarget() ?? true;

    public int? StatusCode { get; }

    public int? ResponseMs { get; }

    public CheckFailure? Failure { get; }

    public static CheckOutcome From(CheckObservation observation, CheckFailure? failure) =>
        new(observation.StatusCode, observation.ResponseMs, failure);

    public static CheckOutcome Failed(CheckFailure failure) => new(null, null, failure);

    /// <summary>The check broke. The text is fixed, an exception text could contain parts of what was sent.</summary>
    public static CheckOutcome Broken { get; } =
        Failed(new CheckFailure(CheckErrorType.InternalError, "The check could not be completed because of an internal error."));
}
