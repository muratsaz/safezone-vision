using SafeZoneVision.Domain.Common;

namespace SafeZoneVision.Domain.Entities;

/// <summary>
/// Application user account with RBAC roles and review audit attribution.
/// </summary>
public class User : IAuditableEntity, ISoftDeletable
{
    public Guid Id { get; set; }

    public string Email { get; set; } = string.Empty;

    public string FullName { get; set; } = string.Empty;

    /// <summary>
    /// Salted PBKDF2 password hash. Plaintext passwords are never stored.
    /// </summary>
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>
    /// Operational state indicating whether the user is allowed to authenticate and operate in the system.
    /// Distinct from <see cref="IsDeleted"/>, which logically deletes the account while keeping historical reviewer references intact.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Logical (soft) delete flag. Soft-deleted users remain readable as <see cref="ViolationEvent.ReviewedByUser"/> in historical archives.
    /// </summary>
    public bool IsDeleted { get; set; }

    public DateTime? DeletedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();

    public ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();

    public ICollection<ViolationEvent> ReviewedViolations { get; set; } = new List<ViolationEvent>();
}
