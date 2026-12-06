using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pingra.Domain.Analytics;

namespace Pingra.Infrastructure.Persistence.Configurations;

internal sealed class CheckRollupConfiguration : IEntityTypeConfiguration<CheckRollup>
{
    public void Configure(EntityTypeBuilder<CheckRollup> builder)
    {
        builder.ToTable("check_rollups");
        builder.HasKey(r => new { r.MonitorId, r.Granularity, r.BucketStart });
        builder.Ignore(r => r.Errors);
        builder.Ignore(r => r.Histogram);
        builder.Ignore(r => r.UptimePercent);
        builder.Ignore(r => r.AverageMs);
        builder.Property<Dictionary<string, int>>("_errors")
            .HasColumnName("errors")
            .HasColumnType("jsonb")
            .HasConversion(
                errors => JsonSerializer.Serialize(errors, JsonSerializerOptions.Default),
                json => JsonSerializer.Deserialize<Dictionary<string, int>>(json, JsonSerializerOptions.Default) ?? new Dictionary<string, int>(),
                new ValueComparer<Dictionary<string, int>>(
                    (a, b) => a!.Count == b!.Count && !a.Except(b).Any(),
                    d => d.Count,
                    d => new Dictionary<string, int>(d)));
        builder.Property<int[]>("_histogram")
            .HasColumnName("histogram")
            .Metadata.SetValueComparer(new ValueComparer<int[]>((a, b) => a!.SequenceEqual(b!), a => a.Length, a => a.ToArray()));
        builder.HasIndex(r => new { r.OrganizationId, r.Granularity, r.BucketStart });
        builder.HasOne<Monitor>().WithMany().HasForeignKey(r => r.MonitorId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class WorkerJobConfiguration : IEntityTypeConfiguration<WorkerJob>
{
    public void Configure(EntityTypeBuilder<WorkerJob> builder)
    {
        builder.ToTable("worker_jobs");
        builder.HasKey(j => j.Name);
        builder.Property(j => j.Name).HasMaxLength(50);
        builder.Property(j => j.LeaseOwner).HasMaxLength(64);
        builder.HasData(new WorkerJob { Name = "rollups" }, new WorkerJob { Name = "retention" });
    }
}

internal sealed class WorkerHeartbeatConfiguration : IEntityTypeConfiguration<WorkerHeartbeat>
{
    public void Configure(EntityTypeBuilder<WorkerHeartbeat> builder)
    {
        builder.ToTable("worker_heartbeats");
        builder.HasKey(h => h.WorkerId);
        builder.Property(h => h.WorkerId).HasMaxLength(64);
    }
}
