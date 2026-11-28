namespace Pingra.Domain.Common;

/// <summary>
/// Data owned by one organization. The DbContext filters every query on it and assigns or verifies
/// <see cref="OrganizationId"/> on save.
/// </summary>
public interface ITenantEntity
{
    Guid OrganizationId { get; }
}
