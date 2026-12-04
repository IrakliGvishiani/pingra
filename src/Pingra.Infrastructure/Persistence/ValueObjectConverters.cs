using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;

namespace Pingra.Infrastructure.Persistence;

internal sealed class OrganizationSlugConverter()
    : ValueConverter<OrganizationSlug, string>(slug => slug.Value, value => OrganizationSlug.FromStorage(value));

internal sealed class StatusPageSlugConverter()
    : ValueConverter<Pingra.Domain.StatusPages.StatusPageSlug, string>(slug => slug.Value, value => Pingra.Domain.StatusPages.StatusPageSlug.FromStorage(value));

internal sealed class EmailAddressConverter()
    : ValueConverter<EmailAddress, string>(address => address.Value, value => EmailAddress.FromStorage(value));

/// <summary>Addresses are equal regardless of case, but a changed spelling still has to be saved.</summary>
internal sealed class EmailAddressComparer()
    : ValueComparer<EmailAddress>(
        (a, b) => (a == null ? null : a.Value) == (b == null ? null : b.Value),
        address => address.Value.GetHashCode(StringComparison.Ordinal));

internal sealed class MonitorNameConverter()
    : ValueConverter<MonitorName, string>(name => name.Value, value => MonitorName.FromStorage(value));

internal sealed class MonitorUrlConverter()
    : ValueConverter<MonitorUrl, string>(url => url.Value, value => MonitorUrl.FromStorage(value));

internal sealed class CheckIntervalConverter()
    : ValueConverter<CheckInterval, int>(interval => interval.Seconds, value => CheckInterval.FromStorage(value));

internal sealed class ExpectedStatusConverter()
    : ValueConverter<ExpectedStatus, string>(status => status.Value, value => ExpectedStatus.FromStorage(value));
