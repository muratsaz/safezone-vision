using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Domain.Enums;

namespace SafeZoneVision.Infrastructure.Persistence.Configurations;

public class ViolationEventConfiguration : IEntityTypeConfiguration<ViolationEvent>
{
    public void Configure(EntityTypeBuilder<ViolationEvent> builder)
    {
        builder.ToTable("ViolationEvents", tableBuilder =>
        {
            tableBuilder.HasCheckConstraint(
                "CK_ViolationEvents_DangerZoneEntry_RequiresZone",
                "([ViolationType] <> N'DangerZoneEntry' OR [DangerZoneId] IS NOT NULL)");

            tableBuilder.HasCheckConstraint(
                "CK_ViolationEvents_ModelScore_Validity",
                "([ModelScore] IS NULL OR ([ModelScore] >= 0.0 AND [ModelScore] <= 1.0))");

            tableBuilder.HasCheckConstraint(
                "CK_ViolationEvents_DangerZoneEntry_NoArtificialScore",
                "([ViolationType] <> N'DangerZoneEntry' OR ([ModelScore] IS NULL AND [ModelScoreSubject] IS NULL))");

            tableBuilder.HasCheckConstraint(
                "CK_ViolationEvents_ModelScore_SubjectConsistency",
                "(([ModelScore] IS NULL AND [ModelScoreSubject] IS NULL) OR ([ModelScore] IS NOT NULL AND [ModelScoreSubject] IS NOT NULL AND LEN(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([ModelScoreSubject], CHAR(9), N' '), CHAR(10), N' '), CHAR(13), N' ')))) > 0))");
        });

        builder.HasKey(ve => ve.Id);

        builder.Property(ve => ve.EventId)
            .IsRequired();

        builder.HasIndex(ve => ve.EventId)
            .IsUnique()
            .HasDatabaseName("UX_ViolationEvents_EventId");

        builder.Property(ve => ve.CameraId)
            .IsRequired();

        builder.Property(ve => ve.DangerZoneId)
            .IsRequired(false);

        builder.Property(ve => ve.TrackId)
            .HasMaxLength(100);

        builder.Property(ve => ve.ViolationType)
            .HasConversion<string>()
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(ve => ve.OccurredAtUtc)
            .IsRequired();

        builder.Property(ve => ve.ReceivedAtUtc)
            .IsRequired();

        builder.Property(ve => ve.ModelScore);

        builder.Property(ve => ve.ModelScoreSubject)
            .HasMaxLength(100);

        builder.Property(ve => ve.EvidenceImagePath)
            .HasMaxLength(500);

        builder.Property(ve => ve.EvidenceContentType)
            .HasMaxLength(100);

        builder.Property(ve => ve.EvidenceSizeBytes);

        builder.Property(ve => ve.EvidenceSha256)
            .HasMaxLength(64);

        builder.Property(ve => ve.Status)
            .HasConversion<string>()
            .IsRequired()
            .HasMaxLength(50)
            .HasDefaultValue(ViolationStatus.New)
            .HasSentinel((ViolationStatus)0);

        builder.Property(ve => ve.ReviewNotes)
            .HasMaxLength(1000);

        builder.Property(ve => ve.CreatedAtUtc)
            .IsRequired();

        builder.HasOne(ve => ve.Camera)
            .WithMany(c => c.ViolationEvents)
            .HasForeignKey(ve => ve.CameraId)
            .OnDelete(DeleteBehavior.Restrict);

        // Composite FK ensures any referenced DangerZone belongs to the exact same Camera as the ViolationEvent.
        builder.HasOne(ve => ve.DangerZone)
            .WithMany(dz => dz.ViolationEvents)
            .HasForeignKey(ve => new { ve.DangerZoneId, ve.CameraId })
            .HasPrincipalKey(dz => new { dz.Id, dz.CameraId })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(ve => ve.ReviewedByUser)
            .WithMany(u => u.ReviewedViolations)
            .HasForeignKey(ve => ve.ReviewedByUserId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(ve => new { ve.CameraId, ve.OccurredAtUtc })
            .HasDatabaseName("IX_ViolationEvents_CameraId_OccurredAtUtc");

        builder.HasIndex(ve => new { ve.Status, ve.OccurredAtUtc })
            .HasDatabaseName("IX_ViolationEvents_Status_OccurredAtUtc");
    }
}
