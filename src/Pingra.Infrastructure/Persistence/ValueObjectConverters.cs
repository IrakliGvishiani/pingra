using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Infrastructure.Persistence;

internal sealed class OrganizationSlugConverter()
    : ValueConverter<OrganizationSlug, string>(slug => slug.Value, value => OrganizationSlug.FromStorage(value));

internal sealed class EmailAddressConverter()
    : ValueConverter<EmailAddress, string>(address => address.Value, value => EmailAddress.FromStorage(value));

/// <summary>Addresses are equal regardless of case, but a changed spelling still has to be saved.</summary>
internal sealed class EmailAddressComparer()
    : ValueComparer<EmailAddress>(
        (a, b) => (a == null ? null : a.Value) == (b == null ? null : b.Value),
        address => address.Value.GetHashCode(StringComparison.Ordinal));
