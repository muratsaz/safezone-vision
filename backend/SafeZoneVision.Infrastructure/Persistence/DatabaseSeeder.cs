using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Domain.Enums;

namespace SafeZoneVision.Infrastructure.Persistence;

public sealed record SeedResult(
    int RolesCount,
    int SitesCount,
    int CamerasCount,
    int DangerZonesCount,
    int UsersCount);

/// <summary>
/// Idempotent database seeder for baseline roles, sample site/camera/danger zone,
/// and optional environment-configured initial Admin user.
/// </summary>
public sealed class DatabaseSeeder
{
    private const string DefaultSiteName = "Ana Üretim Tesisi";
    private const string DefaultCameraName = "Hat-1 Forklift Geçiş Kamerası";
    private const string DefaultCameraSourceUri = "samples/forklift-corridor.mp4";
    private const string DefaultDangerZoneName = "Forklift Yasak Bölgesi";
    private const string DefaultDangerZonePolygonJson =
        "[{\"x\":0.15,\"y\":0.55},{\"x\":0.85,\"y\":0.55},{\"x\":0.92,\"y\":0.95},{\"x\":0.08,\"y\":0.95}]";

    private const string SeedAdminPasswordEnvVar = "SAFEZONE_SEED_ADMIN_PASSWORD";
    private const string SeedAdminEmailEnvVar = "SAFEZONE_SEED_ADMIN_EMAIL";
    private const string DefaultAdminEmail = "admin@safezone.local";

    private readonly SafeZoneDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ILogger<DatabaseSeeder> _logger;

    public DatabaseSeeder(
        SafeZoneDbContext dbContext,
        IPasswordHasher passwordHasher,
        ILogger<DatabaseSeeder> logger)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _logger = logger;
    }

    public async Task<SeedResult> SeedAsync(CancellationToken cancellationToken = default)
    {
        DateTime utcNow = DateTime.UtcNow;

        // 1. Roles (Admin, SafetyOfficer, Viewer)
        Role adminRole = await EnsureRoleAsync(
            "Admin",
            "System administrator with full configuration and user management permissions.",
            cancellationToken);

        await EnsureRoleAsync(
            "SafetyOfficer",
            "Occupational safety officer who reviews and resolves violation events.",
            cancellationToken);

        await EnsureRoleAsync(
            "Viewer",
            "Read-only observer for dashboards and historical violation reports.",
            cancellationToken);

        // 2. Sample Site
        Site site = await EnsureSiteAsync(DefaultSiteName, utcNow, cancellationToken);

        // 3. Sample Camera (VideoFile placeholder; never real RTSP credentials)
        Camera camera = await EnsureCameraAsync(site.Id, DefaultCameraName, utcNow, cancellationToken);

        // 4. Sample DangerZone (normalized [0..1] top-left origin polygon with 4 distinct vertices)
        await EnsureDangerZoneAsync(camera.Id, DefaultDangerZoneName, utcNow, cancellationToken);

        // 5. Optional Admin user (ONLY when SAFEZONE_SEED_ADMIN_PASSWORD env var is provided)
        string? seedAdminPassword = Environment.GetEnvironmentVariable(SeedAdminPasswordEnvVar);
        if (!string.IsNullOrWhiteSpace(seedAdminPassword))
        {
            string? configuredAdminEmail = Environment.GetEnvironmentVariable(SeedAdminEmailEnvVar);
            string adminEmail = string.IsNullOrWhiteSpace(configuredAdminEmail)
                ? DefaultAdminEmail
                : configuredAdminEmail;

            adminEmail = adminEmail.Trim().ToLowerInvariant();
            await EnsureAdminUserAsync(adminEmail, seedAdminPassword, adminRole.Id, utcNow, cancellationToken);
        }
        else
        {
            _logger.LogInformation(
                "Skipping optional Admin user seed because environment variable '{EnvVar}' is not set.",
                SeedAdminPasswordEnvVar);
        }

        var result = new SeedResult(
            RolesCount: await _dbContext.Roles.CountAsync(cancellationToken),
            SitesCount: await _dbContext.Sites.CountAsync(cancellationToken),
            CamerasCount: await _dbContext.Cameras.CountAsync(cancellationToken),
            DangerZonesCount: await _dbContext.DangerZones.CountAsync(cancellationToken),
            UsersCount: await _dbContext.Users.CountAsync(cancellationToken));

        _logger.LogInformation(
            "Database seed completed. Counts => Roles: {Roles}, Sites: {Sites}, Cameras: {Cameras}, DangerZones: {DangerZones}, Users: {Users}",
            result.RolesCount,
            result.SitesCount,
            result.CamerasCount,
            result.DangerZonesCount,
            result.UsersCount);

        return result;
    }

    private async Task<Role> EnsureRoleAsync(string name, string description, CancellationToken cancellationToken)
    {
        Role? existing = await _dbContext.Roles
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

        if (existing is not null)
        {
            return existing;
        }

        var role = new Role
        {
            Id = Guid.NewGuid(),
            Name = name,
            Description = description
        };

        _dbContext.Roles.Add(role);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return role;
    }

    private async Task<Site> EnsureSiteAsync(string name, DateTime utcNow, CancellationToken cancellationToken)
    {
        Site? existing = await _dbContext.Sites
            .FirstOrDefaultAsync(s => s.Name == name, cancellationToken);

        if (existing is not null)
        {
            return existing;
        }

        var site = new Site
        {
            Id = Guid.NewGuid(),
            Name = name,
            IsActive = true,
            IsDeleted = false,
            CreatedAtUtc = utcNow
        };

        _dbContext.Sites.Add(site);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return site;
    }

    private async Task<Camera> EnsureCameraAsync(Guid siteId, string name, DateTime utcNow, CancellationToken cancellationToken)
    {
        Camera? existing = await _dbContext.Cameras
            .FirstOrDefaultAsync(c => c.SiteId == siteId && c.Name == name, cancellationToken);

        if (existing is not null)
        {
            return existing;
        }

        var camera = new Camera
        {
            Id = Guid.NewGuid(),
            SiteId = siteId,
            Name = name,
            SourceType = CameraSourceType.VideoFile,
            SourceUri = DefaultCameraSourceUri,
            IsActive = true,
            IsDeleted = false,
            CreatedAtUtc = utcNow
        };

        _dbContext.Cameras.Add(camera);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return camera;
    }

    private async Task EnsureDangerZoneAsync(Guid cameraId, string name, DateTime utcNow, CancellationToken cancellationToken)
    {
        bool exists = await _dbContext.DangerZones
            .AnyAsync(dz => dz.CameraId == cameraId && dz.Name == name, cancellationToken);

        if (exists)
        {
            return;
        }

        var dangerZone = new DangerZone
        {
            Id = Guid.NewGuid(),
            CameraId = cameraId,
            Name = name,
            IsActive = true,
            PolygonCoordinatesJson = DefaultDangerZonePolygonJson,
            IsDeleted = false,
            CreatedAtUtc = utcNow
        };

        _dbContext.DangerZones.Add(dangerZone);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task EnsureAdminUserAsync(
        string email,
        string password,
        Guid adminRoleId,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        User? user = await _dbContext.Users
            .FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

        if (user is null)
        {
            user = new User
            {
                Id = Guid.NewGuid(),
                Email = email,
                FullName = "System Administrator",
                PasswordHash = _passwordHasher.HashPassword(password),
                IsActive = true,
                IsDeleted = false,
                CreatedAtUtc = utcNow
            };

            _dbContext.Users.Add(user);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        bool hasAdminRole = await _dbContext.UserRoles
            .AnyAsync(ur => ur.UserId == user.Id && ur.RoleId == adminRoleId, cancellationToken);

        if (!hasAdminRole)
        {
            _dbContext.UserRoles.Add(new UserRole
            {
                UserId = user.Id,
                RoleId = adminRoleId
            });

            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }
}
