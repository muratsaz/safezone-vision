namespace SafeZoneVision.Domain.Entities;

/// <summary>
/// Join entity linking <see cref="User"/> and <see cref="Role"/> with composite key (UserId, RoleId).
/// </summary>
public class UserRole
{
    public Guid UserId { get; set; }

    public User User { get; set; } = null!;

    public Guid RoleId { get; set; }

    public Role Role { get; set; } = null!;
}
