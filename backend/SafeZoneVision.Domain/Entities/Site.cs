using SafeZoneVision.Domain.Common;

namespace SafeZoneVision.Domain.Entities;

/// <summary>
/// Represents a physical facility or industrial site monitored by SafeZone Vision.
/// </summary>
public class Site : IAuditableEntity, ISoftDeletable
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Operational state indicating whether this site is currently enabled for monitoring.
    /// Distinct from <see cref="IsDeleted"/>, which represents logical deletion while preserving historical archive integrity.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Logical (soft) delete flag. Hidden from active management lists while preserving referential integrity for historical archive reads.
    /// </summary>
    public bool IsDeleted { get; set; }

    public DateTime? DeletedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public ICollection<Camera> Cameras { get; set; } = new List<Camera>();
}
