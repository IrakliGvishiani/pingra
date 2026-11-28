namespace Pingra.DemoTarget;

/// <summary>Runtime switch that makes the target fail on demand. Thread-safe.</summary>
public sealed class DemoState
{
    private int _failing;

    public bool IsFailing => Volatile.Read(ref _failing) == 1;

    public void Fail() => Volatile.Write(ref _failing, 1);

    public void Recover() => Volatile.Write(ref _failing, 0);
}
