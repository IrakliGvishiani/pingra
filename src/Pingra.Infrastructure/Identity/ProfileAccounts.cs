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
    CredentialCheck credentials, UserManager<ApplicationUser> users, IPasswordHasher<ApplicationUser> hasher) : IPasswordChanger
{
    public async Task<bool> TryChangeAsync(
        Guid userId, string currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        if (await credentials.AcceptAsync(userId, currentPassword, cancellationToken) is not { } user)
        {
            return false;
        }

        user.PasswordHash = hasher.HashPassword(user, newPassword);
        (await users.UpdateSecurityStampAsync(user)).EnsureSucceeded();
        return true;
    }
}
