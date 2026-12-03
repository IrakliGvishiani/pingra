using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pingra.Domain.Checks;

namespace Pingra.Infrastructure.Persistence.Configurations;

internal sealed class CheckResultConfiguration : IEntityTypeConfiguration<CheckResult>
{
    public void Configure(EntityTypeBuilder<CheckResult> builder)
    {
        builder.ToTable("check_results");
        builder.Property(r => r.Id).UseIdentityAlwaysColumn();
        builder.Property(r => r.ErrorMessage).HasMaxLength(CheckFailure.MaxMessageLength);
        builder.Property(r => r.WorkerId).HasMaxLength(CheckResult.MaxWorkerIdLength);
        builder.HasIndex(r => new { r.MonitorId, r.CheckedAt }).IsDescending(false, true);

        // Rollups and retention work one organization at a time (docs/scale-check.md).
        builder.HasIndex(r => new { r.OrganizationId, r.CheckedAt });
        builder.HasOne<Monitor>().WithMany().HasForeignKey(r => r.MonitorId).OnDelete(DeleteBehavior.Cascade);
    }
}
