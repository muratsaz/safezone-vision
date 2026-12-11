using System.Security.Cryptography;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using SafeZoneVision.API.Security;
using SafeZoneVision.Application.Common.Exceptions;
using SafeZoneVision.Application.Common.Extensions;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Application.Contracts.ServiceApiKeys;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Infrastructure.Persistence;

namespace SafeZoneVision.API.Controllers;

[ApiController]
[Route("api/service-api-keys")]
[Authorize(Policy = PolicyNames.AdminOnly)]
public sealed class ServiceApiKeysController : ControllerBase
{
    private const string KeyPrefixToken = "szk_";
    private const int RawKeyRandomBytes = 32;
    private const int StoredPrefixLength = 12;

    private readonly SafeZoneDbContext _dbContext;
    private readonly ITokenService _tokenService;

    public ServiceApiKeysController(
        SafeZoneDbContext dbContext,
        ITokenService tokenService)
    {
        _dbContext = dbContext;
        _tokenService = tokenService;
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<ServiceApiKeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ServiceApiKeyDto>>> GetAll(CancellationToken cancellationToken)
    {
        List<ServiceApiKey> keys = await _dbContext.ServiceApiKeys
            .AsNoTracking()
            .WhereNotDeleted()
            .Include(k => k.CameraScopes)
            .OrderByDescending(k => k.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return Ok(keys.Select(MapToDto).ToList());
    }

    [HttpPost]
    [ProducesResponseType(typeof(CreateServiceApiKeyResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CreateServiceApiKeyResponse>> Create(
        [FromBody] CreateServiceApiKeyRequest request,
        [FromServices] IValidator<CreateServiceApiKeyRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        List<Guid> cameraIds = (request.CameraIds ?? Array.Empty<Guid>())
            .Distinct()
            .ToList();

        await ValidateCamerasExistAsync(cameraIds, cancellationToken);

        string rawApiKey = GenerateRawApiKey();
        string keyPrefix = rawApiKey.Length > StoredPrefixLength
            ? rawApiKey[..StoredPrefixLength]
            : rawApiKey;
        string keyHash = _tokenService.ComputeSha256Hash(rawApiKey);

        DateTime? expiresAtUtc = request.ExpiresAtUtc.HasValue
            ? NormalizeUtc(request.ExpiresAtUtc.Value)
            : null;

        var entity = new ServiceApiKey
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            KeyPrefix = keyPrefix,
            KeyHash = keyHash,
            IsActive = true,
            ExpiresAtUtc = expiresAtUtc
        };

        foreach (Guid cameraId in cameraIds)
        {
            entity.CameraScopes.Add(new ServiceApiKeyCamera
            {
                ServiceApiKeyId = entity.Id,
                CameraId = cameraId
            });
        }

        _dbContext.ServiceApiKeys.Add(entity);
        await _dbContext.SaveChangesAsync(cancellationToken);

        var response = new CreateServiceApiKeyResponse(MapToDto(entity), rawApiKey);
        return Created($"/api/service-api-keys/{entity.Id}", response);
    }

    [HttpPut("{id:guid}/cameras")]
    [ProducesResponseType(typeof(ServiceApiKeyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ServiceApiKeyDto>> UpdateCameras(
        Guid id,
        [FromBody] UpdateServiceApiKeyCamerasRequest request,
        [FromServices] IValidator<UpdateServiceApiKeyCamerasRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        ServiceApiKey? entity = await _dbContext.ServiceApiKeys
            .WhereNotDeleted()
            .Include(k => k.CameraScopes)
            .FirstOrDefaultAsync(k => k.Id == id, cancellationToken);

        if (entity is null)
        {
            throw new NotFoundException($"Service API key '{id}' was not found.");
        }

        List<Guid> targetCameraIds = request.CameraIds.Distinct().ToList();
        await ValidateCamerasExistAsync(targetCameraIds, cancellationToken);

        HashSet<Guid> targetSet = targetCameraIds.ToHashSet();
        List<ServiceApiKeyCamera> toRemove = entity.CameraScopes
            .Where(s => !targetSet.Contains(s.CameraId))
            .ToList();

        foreach (ServiceApiKeyCamera scope in toRemove)
        {
            entity.CameraScopes.Remove(scope);
        }

        HashSet<Guid> currentSet = entity.CameraScopes.Select(s => s.CameraId).ToHashSet();
        foreach (Guid cameraId in targetCameraIds.Where(cid => !currentSet.Contains(cid)))
        {
            entity.CameraScopes.Add(new ServiceApiKeyCamera
            {
                ServiceApiKeyId = entity.Id,
                CameraId = cameraId
            });
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return Ok(MapToDto(entity));
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        ServiceApiKey? entity = await _dbContext.ServiceApiKeys
            .WhereNotDeleted()
            .FirstOrDefaultAsync(k => k.Id == id, cancellationToken);

        if (entity is null)
        {
            throw new NotFoundException($"Service API key '{id}' was not found.");
        }

        entity.IsDeleted = true;
        entity.DeletedAtUtc = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private async Task ValidateCamerasExistAsync(
        IReadOnlyList<Guid> cameraIds,
        CancellationToken cancellationToken)
    {
        if (cameraIds.Count == 0)
        {
            return;
        }

        List<Guid> existingIds = await _dbContext.Cameras
            .AsNoTracking()
            .WhereNotDeleted()
            .Where(c => cameraIds.Contains(c.Id))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        List<Guid> missingIds = cameraIds.Except(existingIds).ToList();
        if (missingIds.Count > 0)
        {
            throw new BusinessValidationException(
                "CameraIds",
                $"One or more cameras were not found: {string.Join(", ", missingIds)}.");
        }
    }

    private static string GenerateRawApiKey()
    {
        byte[] randomBytes = RandomNumberGenerator.GetBytes(RawKeyRandomBytes);
        return $"{KeyPrefixToken}{Base64UrlEncoder.Encode(randomBytes)}";
    }

    private static DateTime NormalizeUtc(DateTime value)
    {
        return value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value.ToUniversalTime();
    }

    private static ServiceApiKeyDto MapToDto(ServiceApiKey entity)
    {
        return new ServiceApiKeyDto(
            entity.Id,
            entity.Name,
            entity.KeyPrefix,
            entity.IsActive,
            entity.ExpiresAtUtc,
            entity.LastUsedAtUtc,
            entity.CameraScopes.Select(s => s.CameraId).OrderBy(id => id).ToArray(),
            entity.CreatedAtUtc,
            entity.UpdatedAtUtc);
    }
}
