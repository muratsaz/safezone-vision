using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SafeZoneVision.Domain.Entities;

namespace SafeZoneVision.Infrastructure.Persistence.Configurations;

public class ServiceApiKeyConfiguration : IEntityTypeConfiguration<ServiceApiKey>
{
    public void Configure(EntityTypeBuilder<ServiceApiKey> builder)
    {
        builder.ToTable("ServiceApiKeys");

        builder.HasKey(k => k.Id);

        builder.Property(k => k.Name)
            .IsRequired()
            .HasMaxLength(150);

        builder.Property(k => k.KeyPrefix)
            .IsRequired()
            .HasMaxLength(16);

        builder.Property(k => k.KeyHash)
            .IsRequired()
            .HasMaxLength(128);

        builder.HasIndex(k => k.KeyHash)
            .IsUnique()
            .HasDatabaseName("UX_ServiceApiKeys_KeyHash");

        builder.Property(k => k.IsActive)
            .IsRequired()
            .HasDefaultValue(true);

        builder.Property(k => k.IsDeleted)
            .IsRequired()
            .HasDefaultValue(false);

        builder.Property(k => k.CreatedAtUtc)
            .IsRequired();
    }
}
