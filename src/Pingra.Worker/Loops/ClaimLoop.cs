namespace Pingra.Worker.Loops;

/// <summary>
/// Claims due work and runs it, at most <paramref name="maxConcurrency"/> pieces at a time. It claims only what it can
/// start at once, so other workers get the rest. <paramref name="claim"/> and <paramref name="run"/> do not throw, except
/// when they are cancelled.
/// </summary>
public sealed class ClaimLoop<T>(
    int maxConcurrency,
    TimeSpan pollInterval,
    TimeSpan shutdownGracePeriod,
    TimeProvider time,
    Func<int, CancellationToken, Task<IReadOnlyList<T>>> claim,
    Func<T, CancellationToken, Task> run)
{
    private readonly List<Task> _running = [];

    /// <summary>Runs until it is stopped. Then running work may finish, and is aborted after the grace period.</summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        using var abort = new CancellationTokenSource();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunIterationAsync(abort.Token, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }

        var all = Task.WhenAll(_running);
        await Task.WhenAny(all, Task.Delay(shutdownGracePeriod, time, CancellationToken.None));
        await abort.CancelAsync();
        await all;
    }

    private async Task RunIterationAsync(CancellationToken abort, CancellationToken stoppingToken)
    {
        _running.RemoveAll(task => task.IsCompleted);
        var free = maxConcurrency - _running.Count;
        var claimed = free > 0 ? await claim(free, stoppingToken) : [];
        _running.AddRange(claimed.Select(item => Task.Run(() => run(item, abort), CancellationToken.None)));

        var pause = Task.Delay(pollInterval, time, stoppingToken);
        if (claimed.Count == free && _running.Count > 0)
        {
            // Probably there is more. Do not wait for the interval when a slot becomes free before.
            await Task.WhenAny(_running.Append(pause));
        }
        else
        {
            await pause;
        }
    }
}
