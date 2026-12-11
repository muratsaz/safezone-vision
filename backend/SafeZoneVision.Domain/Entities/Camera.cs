using SafeZoneVision.Domain.Common;
using SafeZoneVision.Domain.Enums;

namespace SafeZoneVision.Domain.Entities;

/// <summary>
/// Represents a video source (RTSP stream, video file, or webcam) associated with a <see cref="Site"/>.
/// </summary>
public class Camera : IAuditableEntity, ISoftDeletable
{
    public Guid Id { get; set; }

    public Guid SiteId { get; set; }

    public Site Site { get; set; } = null!;

    public string Name { get; set; } = string.Empty;

    public CameraSourceType SourceType { get; set; }

    /// <summary>
    /// Video stream URI, local sample file path, or device identifier.
    /// Never commit real RTSP credentials into source control or seed data.
    /// </summary>
    public string SourceUri { get; set; } = string.Empty;

    /// <summary>
    /// Operational state indicating whether this camera is enabled for live monitoring.
    /// Distinct from <see cref="IsDeleted"/>, which hides the camera from management lists without breaking historical <see cref="ViolationEvent"/> records.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Logical (soft) delete flag. Soft-deleted cameras remain readable in historical violation archives.
    /// </summary>
    public bool IsDeleted { get; set; }

    public DateTime? DeletedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public ICollection<DangerZone> DangerZones { get; set; } = new List<DangerZone>();

    public ICollection<ViolationEvent> ViolationEvents { get; set; } = new List<ViolationEvent>();

    public ICollection<ServiceApiKeyCamera> ServiceApiKeyCameras { get; set; } = new List<ServiceApiKeyCamera>();
}
