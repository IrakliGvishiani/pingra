using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public sealed class GetProfile(IAccountReader accounts)
{
    public async Task<UserAccount> ExecuteAsync(Guid userId, CancellationToken ct) =>
        await accounts.FindByIdAsync(userId, ct) ?? throw DomainException.NotFound(ErrorCodes.NotFound, "Not found.");
}
