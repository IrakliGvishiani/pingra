using Microsoft.AspNetCore.Identity;

namespace Pingra.Infrastructure.Identity;

/// <summary>User name and email are always the same value.</summary>
public sealed class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;

    public bool IsPlatformAdmin { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
