namespace Pingra.Application.Common;

/// <summary>No authenticated caller: background work, tools and tests.</summary>
public sealed class AnonymousUser : ICurrentUser
{
    public Guid? Id => null;

    public string? NormalizedEmail => null;
}
