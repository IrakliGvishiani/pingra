using Pingra.Domain.Organizations;

namespace Pingra.Application.Common;

/// <summary>The authenticated caller, or null values when there is none.</summary>
public interface ICurrentUser
{
    Guid? Id { get; }

    string? NormalizedEmail { get; }
}

/// <summary>
/// The organization this scope (request) works in. Nothing is selected until membership was verified.
/// Outside a tenant, queries only reach the caller's own memberships and invitations.
/// </summary>
public interface ICurrentTenant
{
    Guid? OrganizationId { get; }

    OrganizationRole? Role { get; }

    /// <summary>Selects the tenant once. Switching to another tenant within a scope is an error.</summary>
    void Enter(Guid organizationId, OrganizationRole role);

    /// <summary>For the Worker, which acts for nobody. Only classes that an architecture test names may call it.</summary>
    void EnterAsSystem(Guid organizationId);
}

public sealed class CurrentTenant : ICurrentTenant
{
    public Guid? OrganizationId { get; private set; }

    public OrganizationRole? Role { get; private set; }

    public void Enter(Guid organizationId, OrganizationRole role)
    {
        Select(organizationId);
        Role = role;
    }

    public void EnterAsSystem(Guid organizationId) => Select(organizationId);

    private void Select(Guid organizationId)
    {
        if (organizationId == Guid.Empty)
        {
            throw new ArgumentException("A tenant needs a non-empty id.", nameof(organizationId));
        }

        if (OrganizationId is { } current && current != organizationId)
        {
            throw new InvalidOperationException("A scope cannot switch to another tenant.");
        }

        OrganizationId = organizationId;
    }
}

public interface IUnitOfWork
{
    /// <summary>Runs the work in one transaction, saves and commits. An exception rolls everything back.</summary>
    Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken);

    /// <summary>Writes pending changes within the running transaction, so that queries see them.</summary>
    Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>Random URL-safe tokens and their storage hash.</summary>
public interface ITokenGenerator
{
    string Create();

    string Hash(string token);
}

public sealed record ClientInfo(string? Ip, string? UserAgent);
