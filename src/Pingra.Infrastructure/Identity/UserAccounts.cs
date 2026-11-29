using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pingra.Application.Auth;
using Pingra.Domain.Common;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Identity;

internal sealed class UserAccounts(
    UserManager<ApplicationUser> users,
    IPasswordHasher<ApplicationUser> hasher,
    PingraDbContext db,
    TimeProvider timeProvider)
    : IAccountReader, IAccountRegistration, IAccountLock, IPasswordVerifier, IMailboxOwnerActions
{
    private static readonly ApplicationUser _nobody = new();
    private static string? _dummyHash;

    public async Task<UserAccount?> FindByEmailAsync(EmailAddress email, CancellationToken cancellationToken)
    {
        var normalized = email.Normalized;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.NormalizedEmail == normalized, cancellationToken);
        return user is null ? null : ToAccount(user);
    }

    public async Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        return user is null ? null : ToAccount(user);
    }

    public async Task<bool> TryCreateAsync(EmailAddress email, string displayName, string password, CancellationToken cancellationToken)
    {
        if (await FindByEmailAsync(email, cancellationToken) is not null)
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        var user = new ApplicationUser
        {
            Id = UuidV7ValueGenerator.NewId(now),
            UserName = email.Value,
            Email = email.Value,
            DisplayName = displayName,
            CreatedAt = now,
        };

        try
        {
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded && result.Errors.Any(e => !e.Code.StartsWith("Duplicate", StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"Creating a user failed: {string.Join(", ", result.Errors.Select(e => e.Code))}");
            }

            if (!result.Succeeded)
            {
                // The duplicate check tracked the other account. Later reads under its row lock must not see that stale copy.
                db.ChangeTracker.Clear();
            }

            return result.Succeeded;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Two registrations of the same address raced.
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<Guid?> OverwritePendingAsync(
        EmailAddress email, string displayName, string password, CancellationToken cancellationToken)
    {
        // Always one hash, as for a new account, so timing does not tell new, pending and confirmed addresses apart.
        var hash = hasher.HashPassword(_nobody, password);
        if (await FindByEmailAsync(email, cancellationToken) is not { } account || !await LockAsync(account.Id, cancellationToken))
        {
            return null;
        }

        var user = await db.Users.SingleAsync(u => u.Id == account.Id, cancellationToken);
        if (user.EmailConfirmed)
        {
            return null;
        }

        user.PasswordHash = hash;
        user.DisplayName = displayName;
        EnsureSucceeded(await users.UpdateSecurityStampAsync(user));
        return user.Id;
    }

    public async Task<UserAccount?> VerifyAsync(string email, string password, CancellationToken cancellationToken)
    {
        var normalized = EmailAddress.Normalize(email);
        var id = await db.Users.Where(u => u.NormalizedEmail == normalized).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(cancellationToken);
        if (id is null || !await LockAsync(id.Value, cancellationToken))
        {
            SimulateVerification(password);
            return null;
        }

        var user = await db.Users.SingleAsync(u => u.Id == id, cancellationToken);
        if (await users.IsLockedOutAsync(user))
        {
            // Even the right password gets the same answer, otherwise guessing could go on during a lockout.
            SimulateVerification(password);
            return null;
        }

        if (!await users.CheckPasswordAsync(user, password))
        {
            EnsureSucceeded(await users.AccessFailedAsync(user));
            return null;
        }

        EnsureSucceeded(await users.ResetAccessFailedCountAsync(user));
        return ToAccount(user);
    }

    public Task<bool> LockAsync(Guid userId, CancellationToken cancellationToken) => db.LockUserAsync(userId, cancellationToken);

    public async Task ConfirmEmailAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        user.EmailConfirmed = true;
        EnsureSucceeded(await users.UpdateAsync(user));
    }

    public async Task ResetPasswordAsync(Guid userId, string newPassword, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        user.PasswordHash = hasher.HashPassword(user, newPassword);
        user.EmailConfirmed = true;
        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        EnsureSucceeded(await users.UpdateSecurityStampAsync(user));
    }

    private void SimulateVerification(string password)
    {
        _dummyHash ??= hasher.HashPassword(_nobody, Guid.NewGuid().ToString());
        hasher.VerifyHashedPassword(_nobody, _dummyHash, password);
    }

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Updating a user failed: {string.Join(", ", result.Errors.Select(e => e.Code))}");
        }
    }

    private static UserAccount ToAccount(ApplicationUser user) =>
        new(user.Id, user.Email!, user.DisplayName, user.IsPlatformAdmin, user.EmailConfirmed);
}
