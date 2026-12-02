namespace Pingra.Domain.Alerts;

/// <summary>How long to wait after each failed attempt. There is one attempt more than there are delays.</summary>
public sealed class RetrySchedule
{
    private readonly TimeSpan[] _delays;

    public RetrySchedule(IEnumerable<TimeSpan> delays)
    {
        _delays = [.. delays];
        if (_delays.Any(delay => delay <= TimeSpan.Zero))
        {
            throw new ArgumentException("Delays are positive.", nameof(delays));
        }
    }

    /// <summary>Six attempts.</summary>
    public static RetrySchedule Default { get; } = new(
        [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1), TimeSpan.FromHours(6)]);

    public int MaxAttempts => _delays.Length + 1;

    /// <summary>The pause after the first, the second, … failed attempt.</summary>
    public IReadOnlyList<TimeSpan> Delays => _delays;

    /// <summary>Null when there is no next attempt.</summary>
    public TimeSpan? DelayAfter(int failedAttempts) =>
        failedAttempts >= 1 && failedAttempts <= _delays.Length ? _delays[failedAttempts - 1] : null;
}
