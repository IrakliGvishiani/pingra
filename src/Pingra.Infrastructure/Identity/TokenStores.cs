using Microsoft.EntityFrameworkCore;
using Pingra.Application.Auth;
using Pingra.Domain.Auth;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Identity;

internal sealed class RefreshTokenStore(PingraDbContext db) : IRefreshTokenStore, ISessionRevocation
{
    public void Add(RefreshToken token) => db.RefreshTokens.Add(token);

    public Task<Guid?> FindUserAsync(string tokenHash, CancellationToken cancellationToken) =>
        db.RefreshTokens.Where(t => t.TokenHash == tokenHash).Select(t => (Guid?)t.UserId).FirstOrDefaultAsync(cancellationToken);

    public Task<RefreshToken?> FindAsync(string tokenHash, CancellationToken cancellationToken) =>
        db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    public async Task<IReadOnlyList<RefreshToken>> FindIssuedForAsync(Guid previousId, CancellationToken cancellationToken) =>
        await db.RefreshTokens.AsNoTracking().Where(t => t.PreviousId == previousId).ToListAsync(cancellationToken);

    public Task DeleteExpiredAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.RefreshTokens.Where(t => t.UserId == userId && t.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);

    public Task RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken) =>
        RevokeAsync(db.RefreshTokens.Where(t => t.FamilyId == familyId), now, cancellationToken);

    public Task RevokeAllAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        RevokeAsync(db.RefreshTokens.Where(t => t.UserId == userId), now, cancellationToken);

    public Task RevokeOthersAsync(Guid userId, string? keepTokenHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // The token may have been rotated meanwhile by another tab, so the family is kept, not the token.
        var keep = db.RefreshTokens
            .Where(t => t.UserId == userId && t.TokenHash == keepTokenHash)
            .Select(t => t.FamilyId);
        return RevokeAsync(db.RefreshTokens.Where(t => t.UserId == userId && !keep.Contains(t.FamilyId)), now, cancellationToken);
    }

    private static Task RevokeAsync(IQueryable<RefreshToken> tokens, DateTimeOffset now, CancellationToken cancellationToken) =>
        tokens.Where(t => t.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), cancellationToken);
}

internal sealed class OneTimeTokenStore(PingraDbContext db) : IOneTimeTokenStore
{
    public void Add(OneTimeToken token) => db.OneTimeTokens.Add(token);

    public Task<Guid?> FindUserAsync(string tokenHash, OneTimeTokenPurpose purpose, CancellationToken cancellationToken) =>
        db.OneTimeTokens
            .Where(t => t.TokenHash == tokenHash && t.Purpose == purpose)
            .Select(t => (Guid?)t.UserId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> ConsumeAsync(
        string tokenHash, OneTimeTokenPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.OneTimeTokens
            .Where(t => t.TokenHash == tokenHash && t.Purpose == purpose && t.ExpiresAt > now)
            .ExecuteDeleteAsync(cancellationToken) == 1;

    public Task DeleteAllAsync(Guid userId, OneTimeTokenPurpose purpose, CancellationToken cancellationToken) =>
        db.OneTimeTokens.Where(t => t.UserId == userId && t.Purpose == purpose).ExecuteDeleteAsync(cancellationToken);
}
