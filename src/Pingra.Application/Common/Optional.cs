namespace Pingra.Application.Common;

/// <summary>
/// A property of a partial update. Distinguishes "not sent" (leave unchanged) from null (clear the value).
/// </summary>
public readonly record struct Optional<T>(bool IsSet, T? Value)
{
    public static implicit operator Optional<T>(T? value) => new(true, value);

    /// <summary>Values can be secrets, so they are never printed.</summary>
    public override string ToString() => IsSet ? "set" : "not set";
}
