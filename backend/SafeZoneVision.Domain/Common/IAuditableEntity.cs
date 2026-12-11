namespace SafeZoneVision.Domain.Common;

/// <summary>
/// Tracks UTC creation and last modification timestamps for auditable domain entities.
/// </summary>
public interface IAuditableEntity
{
    DateTime CreatedAtUtc { get; set; }
    DateTime? UpdatedAtUtc { get; set; }
}
