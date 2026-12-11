using SafeZoneVision.Application.Contracts.Violations;
using SafeZoneVision.Domain.Entities;

namespace SafeZoneVision.API.Mapping;

public static class ViolationEventMapper
{
    public static ViolationEventDto ToDto(ViolationEvent entity)
    {
        return new ViolationEventDto(
            Id: entity.Id,
            EventId: entity.EventId,
            CameraId: entity.CameraId,
            CameraName: entity.Camera?.Name ?? string.Empty,
            CameraIsDeleted: entity.Camera?.IsDeleted ?? false,
            DangerZoneId: entity.DangerZoneId,
            DangerZoneName: entity.DangerZone?.Name,
            DangerZoneIsDeleted: entity.DangerZone?.IsDeleted ?? false,
            TrackId: entity.TrackId,
            ViolationType: entity.ViolationType,
            OccurredAtUtc: entity.OccurredAtUtc,
            ReceivedAtUtc: entity.ReceivedAtUtc,
            ModelScore: entity.ModelScore,
            ModelScoreSubject: entity.ModelScoreSubject,
            HasEvidence: !string.IsNullOrWhiteSpace(entity.EvidenceImagePath),
            EvidenceContentType: entity.EvidenceContentType,
            EvidenceSizeBytes: entity.EvidenceSizeBytes,
            Status: entity.Status,
            ReviewedByUserId: entity.ReviewedByUserId,
            ReviewedByUserName: entity.ReviewedByUser?.FullName,
            ReviewedAtUtc: entity.ReviewedAtUtc,
            ReviewNotes: entity.ReviewNotes,
            CreatedAtUtc: entity.CreatedAtUtc);
    }
}
