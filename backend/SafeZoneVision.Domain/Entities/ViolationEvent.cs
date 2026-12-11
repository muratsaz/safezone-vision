using SafeZoneVision.Domain.Enums;

namespace SafeZoneVision.Domain.Entities;

/// <summary>
/// Immutable-history audit record of a workplace safety violation detected by the AI service.
/// Intentionally NOT soft-deletable so violation audit trails can never be erased or hidden.
/// </summary>
public class ViolationEvent
{
    public Guid Id { get; set; }

    /// <summary>
    /// Unique AI-generated idempotency key enforced by a unique database index.
    /// </summary>
    public Guid EventId { get; set; }

    public Guid CameraId { get; set; }

    public Camera Camera { get; set; } = null!;

    /// <summary>
    /// Optional reference to the <see cref="DangerZone"/> where the violation occurred.
    /// Required when <see cref="ViolationType"/> is <see cref="ViolationType.DangerZoneEntry"/>.
    /// Database-level composite FK guarantees that any referenced zone belongs to <see cref="CameraId"/>.
    /// </summary>
    public Guid? DangerZoneId { get; set; }

    public DangerZone? DangerZone { get; set; }

    public string? TrackId { get; set; }

    public ViolationType ViolationType { get; set; }

    public DateTime OccurredAtUtc { get; set; }

    public DateTime ReceivedAtUtc { get; set; }

    /// <summary>
    /// Optional detector confidence score in <c>[0.0, 1.0]</c>.
    /// Must be <c>null</c> for geometric <see cref="ViolationType.DangerZoneEntry"/> violations
    /// (never assign an artificial probability to a geometric polygon containment check).
    /// </summary>
    public double? ModelScore { get; set; }

    /// <summary>
    /// Describes which model detection <see cref="ModelScore"/> refers to
    /// (e.g., <c>"person_head_no_helmet"</c>, <c>"person_torso_no_vest"</c>).
    /// Must be <c>null</c> when <see cref="ModelScore"/> is <c>null</c>.
    /// </summary>
    public string? ModelScoreSubject { get; set; }

    public string? EvidenceImagePath { get; set; }

    public string? EvidenceContentType { get; set; }

    public long? EvidenceSizeBytes { get; set; }

    public string? EvidenceSha256 { get; set; }

    public ViolationStatus Status { get; set; } = ViolationStatus.New;

    public Guid? ReviewedByUserId { get; set; }

    public User? ReviewedByUser { get; set; }

    public DateTime? ReviewedAtUtc { get; set; }

    public string? ReviewNotes { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
