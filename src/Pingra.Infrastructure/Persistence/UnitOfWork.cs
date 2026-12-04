using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pingra.Application.Common;
using Pingra.Domain.Common;

namespace Pingra.Infrastructure.Persistence;

internal sealed class UnitOfWork(PingraDbContext db) : IUnitOfWork
{
    public async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var result = await work();
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex)
        {
            db.ChangeTracker.Clear();
            if (ex is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } violation }
                && ToDomainException(violation.ConstraintName) is { } domainException)
            {
                throw domainException;
            }

            throw;
        }
    }

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    /// <summary>Uniqueness is decided by the database, so that concurrent requests cannot get past a prior check.</summary>
    private static DomainException? ToDomainException(string? constraint) => constraint switch
    {
        DatabaseNames.OrganizationSlugIndex =>
            DomainException.Conflict(ErrorCodes.SlugTaken, "This slug is already in use."),
        DatabaseNames.StatusPageSlugIndex =>
            DomainException.Conflict(ErrorCodes.SlugTaken, "This slug is already in use."),
        DatabaseNames.OpenInvitationIndex =>
            DomainException.Conflict(ErrorCodes.InvitationPending, "There is already a pending invitation for this address."),
        DatabaseNames.MemberKey =>
            DomainException.Conflict(ErrorCodes.AlreadyMember, "The user is already a member of this organization."),
        _ => null,
    };
}

internal static class DatabaseNames
{
    public const string OrganizationSlugIndex = "ix_organizations_slug";
    public const string OpenInvitationIndex = "ix_organization_invitations_open";
    public const string MemberKey = "pk_organization_members";
    public const string OpenIncidentIndex = "ix_incidents_open";
    public const string StatusPageSlugIndex = "ix_status_pages_slug";
}
