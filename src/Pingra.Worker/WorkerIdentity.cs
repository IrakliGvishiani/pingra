namespace Pingra.Worker;

/// <summary>
/// Unique identity of this worker process. Later phases store it as the lease owner of claimed
/// monitors and as check_results.worker_id, so it must differ between processes, also between
/// restarts on the same machine.
/// </summary>
public sealed class WorkerIdentity
{
    private WorkerIdentity(string id) => Id = id;

    public string Id { get; }

    /// <summary>Format: {machine}-{pid}-{8 random hex chars}, lower case, at most 64 characters.</summary>
    public static WorkerIdentity Create(string? machineName = null, int? processId = null)
    {
        var machine = new string([.. (machineName ?? Environment.MachineName)
            .ToLowerInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);
        if (machine.Length > 40)
        {
            machine = machine[..40];
        }

        var random = Guid.NewGuid().ToString("N")[..8];
        return new WorkerIdentity($"{machine}-{processId ?? Environment.ProcessId}-{random}");
    }

    public override string ToString() => Id;
}
