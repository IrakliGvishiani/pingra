using Pingra.Application.Common;

namespace Pingra.Application.Organizations;

public sealed class ListInvitations(IInvitationQueries invitations, TimeProvider timeProvider)
{
    public Task<PagedResult<InvitationDto>> ExecuteAsync(PageRequest page, CancellationToken ct) =>
        invitations.ListAsync(page, timeProvider.GetUtcNow(), ct);
}
