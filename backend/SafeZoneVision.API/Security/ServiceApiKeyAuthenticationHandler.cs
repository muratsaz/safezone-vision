using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Infrastructure.Persistence;

namespace SafeZoneVision.API.Security;

/// <summary>
/// Authenticates machine-to-machine AI worker requests via the <c>X-API-Key</c> header.
/// Validates the SHA-256 hash against active, non-deleted, non-expired <see cref="ServiceApiKey"/> records
/// and populates camera scope claims (<c>allowed_camera_id</c>).
/// </summary>
public sealed class ServiceApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly SafeZoneDbContext _dbContext;
    private readonly ITokenService _tokenService;

    public ServiceApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        SafeZoneDbContext dbContext,
        ITokenService tokenService)
        : base(options, logger, encoder)
    {
        _dbContext = dbContext;
        _tokenService = tokenService;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(ServiceApiKeyDefaults.HeaderName, out var headerValues))
        {
            return AuthenticateResult.Fail("Missing API key.");
        }

        string? rawKey = headerValues.FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return AuthenticateResult.Fail("Missing API key.");
        }

        string keyHash = _tokenService.ComputeSha256Hash(rawKey);
        DateTime utcNow = DateTime.UtcNow;

        ServiceApiKey? apiKey = await _dbContext.ServiceApiKeys
            .AsNoTracking()
            .Include(k => k.CameraScopes)
            .FirstOrDefaultAsync(
                k => k.KeyHash == keyHash
                     && k.IsActive
                     && !k.IsDeleted
                     && (k.ExpiresAtUtc == null || k.ExpiresAtUtc > utcNow),
                Context.RequestAborted);

        if (apiKey is null)
        {
            return AuthenticateResult.Fail("Invalid, inactive, or expired API key.");
        }

        // Best-effort atomic timestamp update without tracking the entity or breaking read concurrency.
        try
        {
            await _dbContext.ServiceApiKeys
                .Where(k => k.Id == apiKey.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(k => k.LastUsedAtUtc, utcNow),
                    Context.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(
                "Failed to update LastUsedAtUtc for ServiceApiKey {ServiceKeyId} ({KeyPrefix}).",
                apiKey.Id,
                apiKey.KeyPrefix);
        }

        var claims = new List<Claim>
        {
            new(ServiceApiKeyDefaults.ServiceKeyIdClaimType, apiKey.Id.ToString()),
            new(ServiceApiKeyDefaults.ServiceKeyNameClaimType, apiKey.Name),
            new(ClaimTypes.NameIdentifier, apiKey.Id.ToString()),
            new(ClaimTypes.Name, apiKey.Name)
        };

        foreach (Guid cameraId in apiKey.CameraScopes.Select(s => s.CameraId).Distinct())
        {
            claims.Add(new Claim(ServiceApiKeyDefaults.AllowedCameraIdClaimType, cameraId.ToString()));
        }

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);

        return AuthenticateResult.Success(ticket);
    }
}
