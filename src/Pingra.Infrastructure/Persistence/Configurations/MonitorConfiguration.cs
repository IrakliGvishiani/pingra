using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;

namespace Pingra.Infrastructure.Persistence.Configurations;

internal sealed class MonitorConfiguration : IEntityTypeConfiguration<Monitor>
{
    public void Configure(EntityTypeBuilder<Monitor> builder)
    {
        builder.ToTable("monitors");
        builder.Ignore(m => m.NeedsSecretReentry);
        builder.Property(m => m.Name).HasMaxLength(MonitorName.MaxLength);
        builder.Property(m => m.Url).HasMaxLength(MonitorUrl.MaxLength);
        builder.Property(m => m.Headers)
            .HasField("_headers")
            .HasColumnType("jsonb")
            .HasConversion(new MonitorHeadersConverter(), new MonitorHeadersComparer());
        builder.Property(m => m.ExpectedStatus).HasMaxLength(ExpectedStatus.MaxCanonicalLength);
        builder.Property(m => m.BodyContains).HasMaxLength(MonitorExpectations.MaxBodyContainsLength);
        builder.Property(m => m.Interval).HasColumnName("interval_seconds");
        builder.Property(m => m.LeaseOwner).HasMaxLength(64);

        builder.HasIndex(m => m.OrganizationId);
        builder.HasIndex(m => m.NextRunAt).HasDatabaseName("ix_monitors_due").HasFilter("NOT is_paused");
        builder.HasOne<Organization>().WithMany().HasForeignKey(m => m.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>[{"name": ..., "value": plain or encrypted, "secret": true|false}]</summary>
internal sealed class MonitorHeadersConverter()
    : ValueConverter<IReadOnlyList<MonitorHeader>, string>(headers => Write(headers), json => Read(json))
{
    private sealed record Row(string Name, string Value, bool Secret);

    private static string Write(IReadOnlyList<MonitorHeader> headers) => JsonSerializer.Serialize(
        headers.Select(h => new Row(h.Name, h.PlainValue ?? h.SecretValue!.Ciphertext, h.IsSecret)), JsonSerializerOptions.Web);

    private static List<MonitorHeader> Read(string json) =>
        [.. JsonSerializer.Deserialize<Row[]>(json, JsonSerializerOptions.Web)!.Select(r => r.Secret
            ? MonitorHeader.Secret(r.Name, new ProtectedValue(r.Value))
            : MonitorHeader.Plain(r.Name, r.Value))];
}

/// <summary>Header names are equal regardless of case, but a changed spelling still has to be saved.</summary>
internal sealed class MonitorHeadersComparer()
    : ValueComparer<IReadOnlyList<MonitorHeader>>(
        (a, b) => Same(a, b),
        headers => headers.Count,
        headers => headers.ToList())
{
    private static bool Same(IReadOnlyList<MonitorHeader>? a, IReadOnlyList<MonitorHeader>? b) =>
        a is null || b is null
            ? a is null && b is null
            : a.SequenceEqual(b) && a.Select(h => h.Name).SequenceEqual(b.Select(h => h.Name), StringComparer.Ordinal);
}
