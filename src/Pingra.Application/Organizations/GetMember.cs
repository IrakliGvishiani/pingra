namespace Pingra.Application.Organizations;

public sealed class GetMember(IMemberQueries members)
{
    public async Task<MemberDto> ExecuteAsync(Guid userId, CancellationToken ct) =>
        await members.GetAsync(userId, ct) ?? throw OrganizationErrors.MemberNotFound();
}
