using SafeZoneVision.Domain.Common;

namespace SafeZoneVision.Domain.Entities;

/// <summary>
/// Represents a scoped service API key issued for machine-to-machine integrations (e.g., AI vision workers).
/// Only the non-sensitive prefix and cryptographic hash are persisted; the raw key is returned once upon creation.
/// </summary>
public class ServiceApiKey : IAuditableEntity, ISoftDeletable
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Short non-sensitive prefix of the API key used for identification in logs and management UIs.
    /// </summary>
    public string KeyPrefix { get; set; } = string.Empty;

    /// <summary>
    /// Lowercase SHA-256 hex digest of the raw API key.
    /// </summary>
    public string KeyHash { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTime? ExpiresAtUtc { get; set; }

    public DateTime? LastUsedAtUtc { get; set; }

    public bool IsDeleted { get; set; }

    public DateTime? DeletedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public ICollection<ServiceApiKeyCamera> CameraScopes { get; set; } = new List<ServiceApiKeyCamera>();
}
