using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Infrastructure.Options;
using SafeZoneVision.Infrastructure.Persistence;
using SafeZoneVision.Infrastructure.Security;
using SafeZoneVision.Infrastructure.Storage;

namespace SafeZoneVision.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers Infrastructure-layer persistence, security, storage, and seeding services.
    /// </summary>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        string? connectionString = configuration.GetConnectionString("DefaultConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Connection string 'ConnectionStrings:DefaultConnection' is missing. " +
                "Set environment variable 'ConnectionStrings__DefaultConnection' before starting the application.");
        }

        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.Configure<EvidenceStorageOptions>(configuration.GetSection(EvidenceStorageOptions.SectionName));

        services.AddDbContext<SafeZoneDbContext>(options =>
            options.UseSqlServer(
                connectionString,
                sqlOptions => sqlOptions.MigrationsAssembly(typeof(SafeZoneDbContext).Assembly.FullName)));

        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<SafeZoneDbContext>());
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddSingleton<IEvidenceStorage, LocalFileEvidenceStorage>();
        services.AddScoped<DatabaseSeeder>();

        return services;
    }
}
