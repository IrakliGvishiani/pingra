using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Pingra.Infrastructure.Persistence.Configurations;

internal sealed class SchemaInfoConfiguration : IEntityTypeConfiguration<SchemaInfo>
{
    public void Configure(EntityTypeBuilder<SchemaInfo> builder)
    {
        builder.ToTable("schema_info");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Key).HasMaxLength(100);
        builder.Property(x => x.Value).HasMaxLength(500);
        builder.HasIndex(x => x.Key).IsUnique();

        builder.HasData(new SchemaInfo
        {
            Id = new Guid("019ad0a8-0000-7000-8000-000000000001"),
            Key = "schema.created_by",
            Value = "phase-0",
            UpdatedAt = new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero),
        });
    }
}
