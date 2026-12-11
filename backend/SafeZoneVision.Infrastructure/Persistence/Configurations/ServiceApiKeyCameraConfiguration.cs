using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SafeZoneVision.Domain.Entities;

namespace SafeZoneVision.Infrastructure.Persistence.Configurations;

public class ServiceApiKeyCameraConfiguration : IEntityTypeConfiguration<ServiceApiKeyCamera>
{
    public void Configure(EntityTypeBuilder<ServiceApiKeyCamera> builder)
    {
        builder.ToTable("ServiceApiKeyCameras");

        builder.HasKey(sc => new { sc.ServiceApiKeyId, sc.CameraId });

        builder.HasOne(sc => sc.ServiceApiKey)
            .WithMany(k => k.CameraScopes)
            .HasForeignKey(sc => sc.ServiceApiKeyId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(sc => sc.Camera)
            .WithMany(c => c.ServiceApiKeyCameras)
            .HasForeignKey(sc => sc.CameraId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(sc => sc.CameraId)
            .HasDatabaseName("IX_ServiceApiKeyCameras_CameraId");
    }
}
