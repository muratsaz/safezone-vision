using SafeZoneVision.Domain.Entities;

namespace SafeZoneVision.Application.Common.Interfaces;

/// <summary>
/// Application-layer persistence abstraction implemented by <c>SafeZoneDbContext</c> in Infrastructure.
/// </summary>
public interface IApplicationDbContext
{
    IQueryable<Site> Sites { get; }
    IQueryable<Camera> Cameras { get; }
    IQueryable<DangerZone> DangerZones { get; }
    IQueryable<ViolationEvent> ViolationEvents { get; }
    IQueryable<Role> Roles { get; }
    IQueryable<User> Users { get; }
    IQueryable<UserRole> UserRoles { get; }
    IQueryable<RefreshToken> RefreshTokens { get; }
    IQueryable<ServiceApiKey> ServiceApiKeys { get; }
    IQueryable<ServiceApiKeyCamera> ServiceApiKeyCameras { get; }

    void Add<TEntity>(TEntity entity) where TEntity : class;
    void Remove<TEntity>(TEntity entity) where TEntity : class;

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
