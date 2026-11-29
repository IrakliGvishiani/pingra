using Pingra.Application.Common;

namespace Pingra.Application.Organizations;

public sealed class ListMembers(IMemberQueries members)
{
    public Task<PagedResult<MemberDto>> ExecuteAsync(PageRequest page, CancellationToken ct) => members.ListAsync(page, ct);
}
