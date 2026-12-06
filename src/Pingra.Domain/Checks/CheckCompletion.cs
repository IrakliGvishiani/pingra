using Pingra.Domain.Monitors;

namespace Pingra.Domain.Checks;

public enum CompletionStatus
{
    /// <summary>The result counts.</summary>
    Recorded,

    /// <summary>The monitor was deleted during the check.</summary>
    MonitorGone,

    /// <summary>The lease expired or belongs to another worker. The result is discarded, somebody else is responsible.</summary>
    LeaseLost,

    /// <summary>The settings changed during the check. The result is about something else and is discarded.</summary>
    SettingsChanged,
}

/// <summary>
/// What became of a result. The transition is only meaningful for a recorded one. SecretsBecameUnreadable is true for the
/// first result of an episode, SecretsReadableAgain for the result that ends one.
/// </summary>
public sealed record CheckCompletion(
    CompletionStatus Status,
    StateTransition Transition = StateTransition.None,
    bool SecretsBecameUnreadable = false,
    bool SecretsReadableAgain = false);
