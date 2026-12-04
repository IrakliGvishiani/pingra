using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.StatusPages;

namespace Pingra.Infrastructure.Persistence.Configurations;

internal sealed class StatusPageConfiguration : IEntityTypeConfiguration<StatusPage>
{
    public void Configure(EntityTypeBuilder<StatusPage> builder)
    {
        builder.ToTable("status_pages");
        builder.Property(p => p.Slug).HasMaxLength(StatusPageSlug.MaxLength);
        builder.HasIndex(p => p.Slug).IsUnique().HasDatabaseName(DatabaseNames.StatusPageSlugIndex);
        builder.Property(p => p.Title).HasMaxLength(StatusPageDetails.TitleMaxLength);
        builder.Property(p => p.Description).HasMaxLength(StatusPageDetails.DescriptionMaxLength);
        builder.Property(p => p.Version).IsConcurrencyToken();
        builder.HasIndex(p => p.OrganizationId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(p => p.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(p => p.Monitors).WithOne().HasForeignKey(m => m.StatusPageId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Monitors).HasField("_monitors").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class StatusPageMonitorConfiguration : IEntityTypeConfiguration<StatusPageMonitor>
{
    public void Configure(EntityTypeBuilder<StatusPageMonitor> builder)
    {
        builder.ToTable("status_page_monitors");
        builder.HasKey(m => new { m.StatusPageId, m.MonitorId });
        builder.Property(m => m.DisplayName).HasMaxLength(StatusPageMonitor.DisplayNameMaxLength);
        builder.HasOne<Monitor>().WithMany().HasForeignKey(m => m.MonitorId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(m => m.MonitorId);
    }
}
