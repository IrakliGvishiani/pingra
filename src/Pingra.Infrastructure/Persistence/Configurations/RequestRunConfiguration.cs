using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pingra.Domain.Organizations;
using Pingra.Domain.Requests;

namespace Pingra.Infrastructure.Persistence.Configurations;

internal sealed class RequestRunConfiguration : IEntityTypeConfiguration<RequestRun>
{
    public void Configure(EntityTypeBuilder<RequestRun> builder)
    {
        builder.ToTable("request_runs");
        builder.Property(r => r.Method).HasConversion<string>().HasMaxLength(10);
        builder.Property(r => r.Url).HasMaxLength(4096); // the URL of a monitor, with secret values replaced
        builder.Ignore(r => r.Headers);
        builder.Property<List<StoredHeader>>("_headers")
            .HasColumnName("headers")
            .HasColumnType("jsonb")
            .HasConversion(new StoredHeadersConverter(), new StoredHeadersComparer());
        builder.Property(r => r.BodyType).HasConversion<string>().HasMaxLength(10);
        builder.Property(r => r.ErrorCode).HasMaxLength(50);
        builder.HasIndex(r => new { r.OrganizationId, r.RanAt });
        builder.HasOne<Organization>().WithMany().HasForeignKey(r => r.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>[{"name": ..., "value": plain or null}]. A null value is a secret that was not stored.</summary>
internal sealed class StoredHeadersConverter()
    : ValueConverter<List<StoredHeader>, string>(headers => JsonSerializer.Serialize(headers, JsonSerializerOptions.Web), json => Read(json))
{
    private static List<StoredHeader> Read(string json) => JsonSerializer.Deserialize<List<StoredHeader>>(json, JsonSerializerOptions.Web)!;
}

internal sealed class StoredHeadersComparer()
    : ValueComparer<List<StoredHeader>>((a, b) => a!.SequenceEqual(b!), headers => headers.Count, headers => headers.ToList());
