using Microsoft.EntityFrameworkCore;
using Pingra.Application.Administration;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Identity;

/// <summary>The flag as it is now, not as the token remembers it. One indexed primary-key read per admin request.</summary>
internal sealed class PlatformAdmins(PingraDbContext db) : IPlatformAdmins
{
    public Task<bool> IsPlatformAdminAsync(Guid userId, CancellationToken ct) =>
        db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsPlatformAdmin, ct);
}
