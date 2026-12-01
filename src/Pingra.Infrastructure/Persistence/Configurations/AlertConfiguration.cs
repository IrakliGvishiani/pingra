using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pingra.Domain.Alerts;
using Pingra.Domain.Incidents;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;

namespace Pingra.Infrastructure.Persistence.Configurations;

// Incidents and deliveries have no foreign key to organizations on purpose. Changes of the API lock the organization row
// and then the monitor; a completion locks the monitor and inserts these rows. The key would make it wait for the
// organization row, which is a deadlock. They are removed through the monitor, and the
// deliveries without one when the organization is deleted.

internal sealed class IncidentConfiguration : IEntityTypeConfiguration<Incident>
{
    public void Configure(EntityTypeBuilder<Incident> builder)
    {
        builder.ToTable("incidents");
        builder.Ignore(i => i.IsOpen);
        builder.HasOne<Monitor>().WithMany().HasForeignKey(i => i.MonitorId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(i => i.MonitorId).IsUnique().HasFilter("status = 'Open'").HasDatabaseName(DatabaseNames.OpenIncidentIndex);
        builder.HasIndex(i => new { i.OrganizationId, i.StartedAt }).IsDescending(false, true);
        builder.HasIndex(i => new { i.MonitorId, i.StartedAt }).IsDescending(false, true);
    }
}

internal sealed class AlertChannelConfiguration : IEntityTypeConfiguration<AlertChannel>
{
    public void Configure(EntityTypeBuilder<AlertChannel> builder)
    {
        builder.ToTable("alert_channels");
        builder.Property(c => c.Name).HasMaxLength(AlertChannel.NameMaxLength);
        builder.Property(c => c.Target).HasMaxLength(MonitorUrl.MaxLength);
        builder.Property(c => c.TargetCiphertext).HasConversion(value => value!.Ciphertext, text => new ProtectedValue(text));
        builder.Property(c => c.SigningSecret).HasConversion(secret => secret!.Ciphertext, text => new ProtectedValue(text));
        builder.HasIndex(c => c.OrganizationId);
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_alert_channels_target", "(type = 'Webhook') = (target_ciphertext IS NOT NULL)"));
        builder.HasOne<Organization>().WithMany().HasForeignKey(c => c.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MonitorAlertChannelConfiguration : IEntityTypeConfiguration<MonitorAlertChannel>
{
    public void Configure(EntityTypeBuilder<MonitorAlertChannel> builder)
    {
        builder.ToTable("monitor_alert_channels");
        builder.HasKey(s => new { s.MonitorId, s.ChannelId });
        builder.HasOne<Monitor>().WithMany().HasForeignKey(s => s.MonitorId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AlertChannel>().WithMany().HasForeignKey(s => s.ChannelId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AlertDeliveryConfiguration : IEntityTypeConfiguration<AlertDelivery>
{
    public void Configure(EntityTypeBuilder<AlertDelivery> builder)
    {
        builder.ToTable("alert_deliveries");
        builder.Property(d => d.Payload).HasColumnType("jsonb");
        builder.Property(d => d.LastError).HasMaxLength(200);
        builder.Property(d => d.LeaseOwner).HasMaxLength(64);
        builder.HasOne<Incident>().WithMany().HasForeignKey(d => d.IncidentId).OnDelete(DeleteBehavior.Cascade);

        // A deleted channel keeps its history. What was still waiting becomes Dead.
        builder.HasOne<AlertChannel>().WithMany().HasForeignKey(d => d.ChannelId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Monitor>().WithMany().HasForeignKey(d => d.MonitorId).OnDelete(DeleteBehavior.Cascade);

        // The same event of an incident reaches a channel once. Deliveries without an incident are exempt (NULLs differ).
        builder.HasIndex(d => new { d.IncidentId, d.ChannelId, d.Event }).IsUnique();
        builder.HasIndex(d => d.NextAttemptAt).HasFilter("status IN ('Pending', 'Failed')").HasDatabaseName("ix_alert_deliveries_due");
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_alert_deliveries_recipient",
            "(channel_id IS NULL OR recipient_user_id IS NULL) AND (channel_id IS NOT NULL OR recipient_user_id IS NOT NULL OR incident_id IS NOT NULL)"));
    }
}
