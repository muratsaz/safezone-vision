using Microsoft.EntityFrameworkCore;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Domain.Common;
using SafeZoneVision.Domain.Entities;

namespace SafeZoneVision.Infrastructure.Persistence;

/// <summary>
/// Entity Framework Core database context for SafeZone Vision.
/// Intentionally defines NO global soft-delete query filters so historical <see cref="ViolationEvent"/>
/// archive queries always retain complete <see cref="Camera"/>, <see cref="DangerZone"/>, and <see cref="User"/> metadata.
/// </summary>
public class SafeZoneDbContext : DbContext, IApplicationDbContext
{
    public SafeZoneDbContext(DbContextOptions<SafeZoneDbContext> options)
        : base(options)
    {
    }

    public DbSet<Site> Sites => Set<Site>();
    public DbSet<Camera> Cameras => Set<Camera>();
    public DbSet<DangerZone> DangerZones => Set<DangerZone>();
    public DbSet<ViolationEvent> ViolationEvents => Set<ViolationEvent>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<User> Users => Set<User>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<ServiceApiKey> ServiceApiKeys => Set<ServiceApiKey>();
    public DbSet<ServiceApiKeyCamera> ServiceApiKeyCameras => Set<ServiceApiKeyCamera>();

    IQueryable<Site> IApplicationDbContext.Sites => Sites;
    IQueryable<Camera> IApplicationDbContext.Cameras => Cameras;
    IQueryable<DangerZone> IApplicationDbContext.DangerZones => DangerZones;
    IQueryable<ViolationEvent> IApplicationDbContext.ViolationEvents => ViolationEvents;
    IQueryable<Role> IApplicationDbContext.Roles => Roles;
    IQueryable<User> IApplicationDbContext.Users => Users;
    IQueryable<UserRole> IApplicationDbContext.UserRoles => UserRoles;
    IQueryable<RefreshToken> IApplicationDbContext.RefreshTokens => RefreshTokens;
    IQueryable<ServiceApiKey> IApplicationDbContext.ServiceApiKeys => ServiceApiKeys;
    IQueryable<ServiceApiKeyCamera> IApplicationDbContext.ServiceApiKeyCameras => ServiceApiKeyCameras;

    void IApplicationDbContext.Add<TEntity>(TEntity entity) => base.Add(entity);
    void IApplicationDbContext.Remove<TEntity>(TEntity entity) => base.Remove(entity);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SafeZoneDbContext).Assembly);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        DateTime utcNow = DateTime.UtcNow;

        foreach (var entry in ChangeTracker.Entries<IAuditableEntity>())
        {
            if (entry.State == EntityState.Added && entry.Entity.CreatedAtUtc == default)
            {
                entry.Entity.CreatedAtUtc = utcNow;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAtUtc = utcNow;
            }
        }

        return base.SaveChangesAsync(cancellationToken);
    }
}
