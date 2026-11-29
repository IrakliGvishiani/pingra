using Microsoft.EntityFrameworkCore;
using Pingra.Application.Organizations;

namespace Pingra.Infrastructure.Persistence;

internal sealed class InvitationPreviewReader(PingraDbContext db, IPresentedInvitation presented) : IInvitationPreviewReader
{
    public async Task<InvitationPreviewDto?> ReadAsync(DateTimeOffset now, CancellationToken ct)
    {
        // The query filters already limit both tables to the presented invitation. The condition is repeated
        // because a signed-in caller also sees other invitations to their own address.
        var row = await (
            from i in db.OrganizationInvitations.AsNoTracking()
            join o in db.Organizations on i.OrganizationId equals o.Id
            where i.TokenHash == presented.TokenHash
            select new { Invitation = i, o.Name }).FirstOrDefaultAsync(ct);

        return row is null
            ? null
            : new InvitationPreviewDto(
                row.Name, row.Invitation.Role.ToString(), row.Invitation.MaskEmail(), row.Invitation.StatusAt(now).ToString());
    }
}
