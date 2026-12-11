using SafeZoneVision.Domain.Common;

namespace SafeZoneVision.Domain.Entities;

/// <summary>
/// Represents a restricted polygonal danger zone defined on a specific <see cref="Camera"/> view.
/// </summary>
public class DangerZone : IAuditableEntity, ISoftDeletable
{
    public Guid Id { get; set; }

    public Guid CameraId { get; set; }

    public Camera Camera { get; set; } = null!;

    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Operational state indicating whether this danger zone is currently enforced during monitoring.
    /// Distinct from <see cref="IsDeleted"/>, which logically deletes the zone while keeping historical <see cref="ViolationEvent"/> references intact.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// JSON array of normalized polygon vertices in <c>{"x": double, "y": double}</c> format.
    /// Coordinate system:
    /// <list type="bullet">
    ///   <item><description>Origin is top-left <c>(0.0, 0.0)</c>.</description></item>
    ///   <item><description>X increases to the right in <c>[0.0, 1.0]</c>.</description></item>
    ///   <item><description>Y increases downward in <c>[0.0, 1.0]</c>.</description></item>
    ///   <item><description>Must contain at least 3 distinct vertices forming a closed polygon.</description></item>
    /// </list>
    /// </summary>
    public string PolygonCoordinatesJson { get; set; } = string.Empty;

    /// <summary>
    /// Logical (soft) delete flag. Soft-deleted danger zones remain readable in historical violation archives.
    /// </summary>
    public bool IsDeleted { get; set; }

    public DateTime? DeletedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public ICollection<ViolationEvent> ViolationEvents { get; set; } = new List<ViolationEvent>();
}
