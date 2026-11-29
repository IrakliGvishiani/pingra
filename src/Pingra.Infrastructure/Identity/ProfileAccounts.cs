using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Pingra.Application.Auth;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Identity;

internal sealed class ProfileWriter(PingraDbContext db) : IProfileWriter
{
    public async Task<UserAccount?> SetDisplayNameAsync(Guid userId, string displayName, CancellationToken cancellationToken)
    {
        // One column only: a concurrent failed login or password change must not be overwritten.
        await db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.DisplayName, displayName), cancellationToken);
        return await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserAccount(u.Id, u.Email!, u.DisplayName, u.IsPlatformAdmin, u.EmailConfirmed))
            .FirstOrDefaultAsync(cancellationToken);
    }
}

internal sealed class PasswordChanger(
    UserManager<ApplicationUser> users, IPasswordHasher<ApplicationUser> hasher, PingraDbContext db) : IPasswordChanger
{
    public async Task<bool> TryChangeAsync(
        Guid userId, string currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        // The row lock serializes guesses with each other and with logins, so the counter cannot be bypassed.
        if (!await db.LockUserAsync(userId, cancellationToken))
        {
            return false;
        }

        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        if (await users.IsLockedOutAsync(user))
        {
            return false;
        }

        if (!await users.CheckPasswordAsync(user, currentPassword))
        {
            Ensure(await users.AccessFailedAsync(user));
            return false;
        }

        user.AccessFailedCount = 0;
        user.PasswordHash = hasher.HashPassword(user, newPassword);
        Ensure(await users.UpdateSecurityStampAsync(user));
        return true;
    }

    private static void Ensure(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Updating a user failed: {string.Join(", ", result.Errors.Select(e => e.Code))}");
        }
    }
}

internal sealed class OtherSessions(PingraDbContext db) : IOtherSessions
{
    public Task RevokeAsync(Guid userId, string? keepTokenHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // The token may have been rotated meanwhile by another tab, so the family is kept, not the token.
        var keep = db.RefreshTokens
            .Where(t => t.UserId == userId && t.TokenHash == keepTokenHash)
            .Select(t => t.FamilyId);
        return db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && !keep.Contains(t.FamilyId))
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), cancellationToken);
    }
}
