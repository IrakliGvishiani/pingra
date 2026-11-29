using Pingra.Application.Common;

namespace Pingra.Application.Auth;

public sealed class SignOutEverywhere(
    ISessionRevocation sessions, IAccountLock accountLock, IUnitOfWork unitOfWork, TimeProvider timeProvider)
{
    public Task ExecuteAsync(Guid userId, CancellationToken ct) => unitOfWork.InTransactionAsync(
        async () =>
        {
            await accountLock.LockAsync(userId, ct);
            await sessions.RevokeAllAsync(userId, timeProvider.GetUtcNow(), ct);
            return true;
        },
        ct);
}
