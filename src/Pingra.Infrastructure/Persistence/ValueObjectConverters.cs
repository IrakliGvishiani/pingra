using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pingra.Domain.Organizations;

namespace Pingra.Infrastructure.Persistence;

internal sealed class OrganizationSlugConverter()
    : ValueConverter<OrganizationSlug, string>(slug => slug.Value, value => OrganizationSlug.FromStorage(value));
