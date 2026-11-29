using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Identity;

/// <summary>
/// The only place that decides whether a password is accepted, counts failures and applies the lockout, for signing in
/// and for changing the password. Must run in a transaction.
/// </summary>
internal sealed class CredentialCheck(
    UserManager<ApplicationUser> users, IPasswordHasher<ApplicationUser> hasher, PingraDbContext db)
{
    private static readonly ApplicationUser _nobody = new();
    private static string? _dummyHash;

    /// <summary>
    /// The user when the password is right. Null for no user, a wrong password and a locked account alike, always after
    /// the work of one verification.
    /// </summary>
    public async Task<ApplicationUser?> AcceptAsync(Guid? userId, string password, CancellationToken cancellationToken)
    {
        // The row lock serializes guesses, so that parallel ones cannot get past the counter.
        if (userId is null || !await db.LockUserAsync(userId.Value, cancellationToken))
        {
            SimulateVerification(password);
            return null;
        }

        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        if (await users.IsLockedOutAsync(user))
        {
            // Even the right password gets the same answer, otherwise guessing could go on during a lockout.
            SimulateVerification(password);
            return null;
        }

        if (!await users.CheckPasswordAsync(user, password))
        {
            (await users.AccessFailedAsync(user)).EnsureSucceeded();
            return null;
        }

        (await users.ResetAccessFailedCountAsync(user)).EnsureSucceeded();
        return user;
    }

    private void SimulateVerification(string password)
    {
        _dummyHash ??= hasher.HashPassword(_nobody, Guid.NewGuid().ToString());
        hasher.VerifyHashedPassword(_nobody, _dummyHash, password);
    }
}

internal static class IdentityResults
{
    /// <summary>For updates that can only fail because of a programming error or a lost race.</summary>
    public static void EnsureSucceeded(this IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Updating a user failed: {string.Join(", ", result.Errors.Select(e => e.Code))}");
        }
    }
}
