using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

// The account system (ASP.NET Core Identity) behind small interfaces, one per role.

public sealed record UserAccount(Guid Id, string Email, string DisplayName, bool IsPlatformAdmin, bool EmailConfirmed)
{
    public const int DisplayNameMaxLength = 100;
}

public interface IAccountReader
{
    Task<UserAccount?> FindByEmailAsync(EmailAddress email, CancellationToken cancellationToken);

    Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);
}

public interface IAccountRegistration
{
    /// <summary>Creates an unconfirmed account. False when the address is taken.</summary>
    Task<bool> TryCreateAsync(EmailAddress email, string displayName, string password, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces password and name of an account that is still unconfirmed and returns its id. A confirmed account stays
    /// untouched, at the same cost. Must run in a transaction: the row is locked against a concurrent confirmation.
    /// </summary>
    Task<Guid?> OverwritePendingAsync(EmailAddress email, string displayName, string password, CancellationToken cancellationToken);
}

public interface IAccountLock
{
    /// <summary>Locks the user row for the rest of the transaction. Session changes of one user are serialized by it.</summary>
    Task<bool> LockAsync(Guid userId, CancellationToken cancellationToken);
}

public interface IPasswordVerifier
{
    /// <summary>
    /// Verifies the password and counts failures towards the lockout. Null for an unknown user, a wrong password and a
    /// locked account alike. Must run in a transaction: the user row is locked so parallel guesses cannot bypass the counter.
    /// </summary>
    Task<UserAccount?> VerifyAsync(string email, string password, CancellationToken cancellationToken);
}

/// <summary>What a user who proved to own the mailbox may do.</summary>
public interface IMailboxOwnerActions
{
    Task ConfirmEmailAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Sets a new password, ends a lockout, and confirms the email (the mailbox was proven).</summary>
    Task ResetPasswordAsync(Guid userId, string newPassword, CancellationToken cancellationToken);
}
