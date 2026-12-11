using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SafeZoneVision.Domain.Entities;

namespace SafeZoneVision.Infrastructure.Persistence.Configurations;

public class DangerZoneConfiguration : IEntityTypeConfiguration<DangerZone>
{
    public void Configure(EntityTypeBuilder<DangerZone> builder)
    {
        builder.ToTable("DangerZones");

        builder.HasKey(dz => dz.Id);

        // Alternate key enabling composite FK (DangerZoneId, CameraId) -> DangerZones(Id, CameraId)
        builder.HasAlternateKey(dz => new { dz.Id, dz.CameraId })
            .HasName("AK_DangerZones_Id_CameraId");

        builder.Property(dz => dz.Name)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(dz => dz.IsActive)
            .IsRequired()
            .HasDefaultValue(true);

        builder.Property(dz => dz.PolygonCoordinatesJson)
            .IsRequired();

        builder.Property(dz => dz.IsDeleted)
            .IsRequired()
            .HasDefaultValue(false);

        builder.Property(dz => dz.CreatedAtUtc)
            .IsRequired();

        builder.HasOne(dz => dz.Camera)
            .WithMany(c => c.DangerZones)
            .HasForeignKey(dz => dz.CameraId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(dz => dz.CameraId)
            .HasDatabaseName("IX_DangerZones_CameraId");
    }
}
