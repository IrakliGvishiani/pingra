using System.ComponentModel.DataAnnotations;

namespace Pingra.Application.Auth;

/// <summary>Session settings, bound from the "Auth" section.</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>A refresh token family ends this many days after the login, however often it was rotated.</summary>
    [Range(1, 365)]
    public int RefreshAbsoluteLifetimeDays { get; set; } = 30;
}

/// <summary>The validated settings as the use cases need them.</summary>
public sealed record SessionLimits(TimeSpan AbsoluteLifetime);
