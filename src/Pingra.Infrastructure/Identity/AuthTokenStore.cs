using Microsoft.EntityFrameworkCore;
using Pingra.Application.Auth;
using Pingra.Domain.Auth;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Identity;

internal sealed class AuthTokenStore(PingraDbContext db) : IAuthTokenStore
{
    public void Add(RefreshToken token) => db.RefreshTokens.Add(token);

    public Task<Guid?> FindRefreshTokenUserAsync(string tokenHash, CancellationToken cancellationToken) =>
        db.RefreshTokens.Where(t => t.TokenHash == tokenHash).Select(t => (Guid?)t.UserId).FirstOrDefaultAsync(cancellationToken);

    public Task<RefreshToken?> FindRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken) =>
        db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    public async Task<IReadOnlyList<RefreshToken>> FindIssuedForAsync(Guid previousId, CancellationToken cancellationToken) =>
        await db.RefreshTokens.AsNoTracking().Where(t => t.PreviousId == previousId).ToListAsync(cancellationToken);

    public Task RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), cancellationToken);

    public Task RevokeAllAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), cancellationToken);

    public Task DeleteExpiredAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.RefreshTokens.Where(t => t.UserId == userId && t.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);

    public void Add(OneTimeToken token) => db.OneTimeTokens.Add(token);

    public Task<Guid?> FindOneTimeTokenUserAsync(string tokenHash, OneTimeTokenPurpose purpose, CancellationToken cancellationToken) =>
        db.OneTimeTokens
            .Where(t => t.TokenHash == tokenHash && t.Purpose == purpose)
            .Select(t => (Guid?)t.UserId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> ConsumeOneTimeTokenAsync(
        string tokenHash, OneTimeTokenPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.OneTimeTokens
            .Where(t => t.TokenHash == tokenHash && t.Purpose == purpose && t.ExpiresAt > now)
            .ExecuteDeleteAsync(cancellationToken) == 1;

    public Task DeleteOneTimeTokensAsync(Guid userId, OneTimeTokenPurpose purpose, CancellationToken cancellationToken) =>
        db.OneTimeTokens.Where(t => t.UserId == userId && t.Purpose == purpose).ExecuteDeleteAsync(cancellationToken);
}
