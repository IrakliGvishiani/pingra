using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pingra.Domain.ApiKeys;
using Pingra.Domain.Organizations;

namespace Pingra.Infrastructure.Persistence.Configurations;

internal sealed class ApiKeyConfiguration : IEntityTypeConfiguration<ApiKey>
{
    public void Configure(EntityTypeBuilder<ApiKey> builder)
    {
        builder.ToTable("api_keys");
        builder.Property(k => k.Name).HasMaxLength(ApiKey.NameMaxLength);
        builder.Property(k => k.Prefix).HasColumnName("key_prefix").HasMaxLength(ApiKeyToken.Scheme.Length + (ApiKeyToken.IdBytes * 2));
        builder.HasIndex(k => k.Prefix).IsUnique().HasDatabaseName("ix_api_keys_key_prefix");
        builder.Property(k => k.KeyHash).HasMaxLength(32);
        builder.Ignore(k => k.Scopes);
        builder.PrimitiveCollection<ApiKeyScope[]>("_scopes").HasColumnName("scopes").ElementType().HasConversion<string>();
        builder.HasIndex(k => k.OrganizationId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(k => k.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}
