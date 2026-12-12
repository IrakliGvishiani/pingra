using System.Linq.Expressions;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.ApiKeys;
using Pingra.Domain.Auditing;
using Pingra.Domain.Auth;
using Pingra.Domain.Alerts;
using Pingra.Domain.Analytics;
using Pingra.Domain.Checks;
using Pingra.Domain.Common;
using Pingra.Domain.Incidents;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.StatusPages;
using Pingra.Infrastructure.Identity;

namespace Pingra.Infrastructure.Persistence;

public sealed class PingraDbContext(
    DbContextOptions<PingraDbContext> options, ICurrentTenant tenant, ICurrentUser currentUser, IPresentedInvitation presented)
    : IdentityUserContext<ApplicationUser, Guid>(options)
{
    /// <summary>Name of the global query filter every tenant entity must have.</summary>
    public const string TenantFilter = "Tenant";

    public DbSet<SchemaInfo> SchemaInfo => Set<SchemaInfo>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<OneTimeToken> OneTimeTokens => Set<OneTimeToken>();

    public DbSet<Plan> Plans => Set<Plan>();

    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<OrganizationMember> OrganizationMembers => Set<OrganizationMember>();

    public DbSet<OrganizationInvitation> OrganizationInvitations => Set<OrganizationInvitation>();

    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();

    public DbSet<Monitor> Monitors => Set<Monitor>();

    public DbSet<CheckResult> CheckResults => Set<CheckResult>();

    public DbSet<Incident> Incidents => Set<Incident>();

    public DbSet<AlertChannel> AlertChannels => Set<AlertChannel>();

    public DbSet<MonitorAlertChannel> MonitorAlertChannels => Set<MonitorAlertChannel>();

    public DbSet<AlertDelivery> AlertDeliveries => Set<AlertDelivery>();

    public DbSet<CheckRollup> CheckRollups => Set<CheckRollup>();

    public DbSet<WorkerJob> WorkerJobs => Set<WorkerJob>();

    public DbSet<WorkerHeartbeat> WorkerHeartbeats => Set<WorkerHeartbeat>();

    public DbSet<StatusPage> StatusPages => Set<StatusPage>();

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<StatusPageMonitor> StatusPageMonitors => Set<StatusPageMonitor>();

    public DbSet<Domain.Requests.RequestRun> RequestRuns => Set<Domain.Requests.RequestRun>();

    // Evaluated by the query filters on every query, so they follow ICurrentTenant.Enter.
    private Guid? TenantId => tenant.OrganizationId;

    private Guid? UserId => currentUser.Id;

    private string? UserEmail => currentUser.NormalizedEmail;

    private string? PresentedHash => presented.TokenHash;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceTenant();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceTenant();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // All instants are stored as timestamptz (UTC). DateTimeOffset is the preferred CLR type.
        configurationBuilder.Properties<DateTimeOffset>().HaveColumnType("timestamp with time zone");
        configurationBuilder.Properties<DateTime>().HaveColumnType("timestamp with time zone");

        // Value objects are stored as their plain value.
        configurationBuilder.Properties<OrganizationSlug>().HaveConversion<OrganizationSlugConverter>();
        configurationBuilder.Properties<StatusPageSlug>().HaveConversion<StatusPageSlugConverter>();
        configurationBuilder.Properties<EmailAddress>().HaveConversion<EmailAddressConverter, EmailAddressComparer>();
        configurationBuilder.Properties<MonitorName>().HaveConversion<MonitorNameConverter>();
        configurationBuilder.Properties<MonitorUrl>().HaveConversion<MonitorUrlConverter>();
        configurationBuilder.Properties<CheckInterval>().HaveConversion<CheckIntervalConverter>();
        configurationBuilder.Properties<ExpectedStatus>().HaveConversion<ExpectedStatusConverter>();

        // Enums are stored by name.
        configurationBuilder.Properties<OrganizationRole>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<OneTimeTokenPurpose>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<MonitorState>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<MonitorMethod>().HaveConversion<string>().HaveMaxLength(10);
        configurationBuilder.Properties<CheckErrorType>().HaveConversion<string>().HaveMaxLength(30);
        configurationBuilder.Properties<IncidentStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ResolvedReason>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ChannelType>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ChannelScope>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<AlertEvent>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<DeliveryStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<RollupGranularity>().HaveConversion<string>().HaveMaxLength(10);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(PingraDbContext).Assembly);
        ApplyTenantFilters(builder);

        // Every single-column Guid primary key gets a client-side UUIDv7.
        foreach (var entityType in builder.Model.GetEntityTypes())
        {
            var key = entityType.FindPrimaryKey();
            if (key is { Properties: [var property] } && property.ClrType == typeof(Guid))
            {
                builder.Entity(entityType.ClrType)
                    .Property(property.Name)
                    .ValueGeneratedOnAdd()
                    .HasValueGenerator<UuidV7ValueGenerator>();
            }
        }
    }

    private void ApplyTenantFilters(ModelBuilder builder)
    {
        // Inside a tenant: that tenant only. Outside: only what belongs to the caller personally,
        // and the one invitation whose token was presented, with its organization.
        SetFilter<Organization>(builder, o =>
            o.Id == TenantId || (TenantId == null && (o.Members.Any(m => m.UserId == UserId)
                || (PresentedHash != null && OrganizationInvitations.Any(i => i.OrganizationId == o.Id && i.TokenHash == PresentedHash)))));
        SetFilter<OrganizationMember>(builder, m =>
            m.OrganizationId == TenantId || (TenantId == null && m.UserId == UserId));
        SetFilter<OrganizationInvitation>(builder, i =>
            i.OrganizationId == TenantId || (TenantId == null && (i.NormalizedEmail == UserEmail
                || (PresentedHash != null && i.TokenHash == PresentedHash))));
        SetFilter<AuditLogEntry>(builder, a => a.OrganizationId == TenantId);
        SetFilter<Monitor>(builder, m => m.OrganizationId == TenantId);
        SetFilter<CheckResult>(builder, r => r.OrganizationId == TenantId);
        SetFilter<Incident>(builder, i => i.OrganizationId == TenantId);
        SetFilter<AlertChannel>(builder, c => c.OrganizationId == TenantId);
        SetFilter<MonitorAlertChannel>(builder, s => s.OrganizationId == TenantId);
        SetFilter<AlertDelivery>(builder, d => d.OrganizationId == TenantId);
        SetFilter<CheckRollup>(builder, r => r.OrganizationId == TenantId);
        SetFilter<StatusPage>(builder, p => p.OrganizationId == TenantId);
        SetFilter<StatusPageMonitor>(builder, m => m.OrganizationId == TenantId);
        SetFilter<ApiKey>(builder, k => k.OrganizationId == TenantId);
        SetFilter<Domain.Requests.RequestRun>(builder, r => r.OrganizationId == TenantId);

        // A new tenant entity without a filter must not go unnoticed.
        foreach (var type in builder.Model.GetEntityTypes().Where(t => typeof(ITenantEntity).IsAssignableFrom(t.ClrType)))
        {
            if (type.FindDeclaredQueryFilter(TenantFilter) is null)
            {
                throw new InvalidOperationException($"{type.ClrType.Name} is a tenant entity without a tenant query filter.");
            }
        }
    }

    private static void SetFilter<T>(ModelBuilder builder, Expression<Func<T, bool>> filter)
        where T : class =>
        builder.Entity<T>().HasQueryFilter(TenantFilter, filter);

    /// <summary>Assigns OrganizationId to new rows and refuses any write outside the current tenant.</summary>
    private void EnforceTenant()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            var property = entry.Entity switch
            {
                ITenantEntity => entry.Property(nameof(ITenantEntity.OrganizationId)),
                Organization => entry.Property(nameof(Organization.Id)),
                _ => null,
            };
            if (property is null)
            {
                continue;
            }

            if (TenantId is not { } tenantId)
            {
                throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} cannot be written without a tenant.");
            }

            if (entry.State is EntityState.Added && property.CurrentValue is Guid value && value == Guid.Empty)
            {
                property.CurrentValue = tenantId;
            }

            if (!tenantId.Equals(property.CurrentValue) || (entry.State is not EntityState.Added && !tenantId.Equals(property.OriginalValue)))
            {
                throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} belongs to another tenant.");
            }
        }
    }
}
