using System.Globalization;
using System.Security.Cryptography;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SafeZoneVision.API.Mapping;
using SafeZoneVision.API.Security;
using SafeZoneVision.Application.Common.Exceptions;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Application.Contracts.Violations;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Domain.Enums;
using SafeZoneVision.Infrastructure.Options;
using SafeZoneVision.Infrastructure.Persistence;

namespace SafeZoneVision.API.Controllers;

public sealed class ViolationIngestFormRequest
{
    public Guid EventId { get; set; }
    public Guid CameraId { get; set; }
    public Guid? DangerZoneId { get; set; }
    public string? TrackId { get; set; }
    public ViolationType ViolationType { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string? ModelScore { get; set; }
    public string? ModelScoreSubject { get; set; }
    public IFormFile? EvidenceImage { get; set; }
}

[ApiController]
[Route("api/ingest/violations")]
[Authorize(Policy = PolicyNames.AiServiceIngest)]
public sealed class ViolationIngestController : ControllerBase
{
    private static readonly byte[] JpegMagic = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] RiffMagic = [(byte)'R', (byte)'I', (byte)'F', (byte)'F'];
    private static readonly byte[] WebpMagic = [(byte)'W', (byte)'E', (byte)'B', (byte)'P'];

    private readonly SafeZoneDbContext _dbContext;
    private readonly IEvidenceStorage _evidenceStorage;
    private readonly IViolationNotifier _violationNotifier;
    private readonly EvidenceStorageOptions _storageOptions;

    public ViolationIngestController(
        SafeZoneDbContext dbContext,
        IEvidenceStorage evidenceStorage,
        IViolationNotifier violationNotifier,
        IOptions<EvidenceStorageOptions> storageOptions)
    {
        _dbContext = dbContext;
        _evidenceStorage = evidenceStorage;
        _violationNotifier = violationNotifier;
        _storageOptions = storageOptions.Value;
    }

    [HttpPost]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(typeof(ViolationEventDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ViolationEventDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ViolationEventDto>> Ingest(
        [FromForm] ViolationIngestFormRequest form,
        [FromServices] IValidator<ViolationIngestCommand> validator,
        CancellationToken cancellationToken)
    {
        if (!User.HasCameraScope(form.CameraId))
        {
            throw new ForbiddenException(
                $"Service API key is not authorized to ingest events for camera '{form.CameraId}'.");
        }

        DateTime occurredAtUtc = form.OccurredAtUtc == default
            ? default
            : NormalizeUtc(form.OccurredAtUtc);

        double? parsedModelScore = null;
        if (!string.IsNullOrWhiteSpace(form.ModelScore))
        {
            if (!double.TryParse(
                    form.ModelScore.Trim(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double scoreValue)
                || !double.IsFinite(scoreValue))
            {
                throw new BusinessValidationException(
                    nameof(form.ModelScore),
                    "ModelScore must be a valid finite number using '.' as the decimal separator.");
            }

            parsedModelScore = scoreValue;
        }

        var command = new ViolationIngestCommand(
            EventId: form.EventId,
            CameraId: form.CameraId,
            DangerZoneId: form.DangerZoneId,
            TrackId: form.TrackId,
            ViolationType: form.ViolationType,
            OccurredAtUtc: occurredAtUtc,
            ModelScore: parsedModelScore,
            ModelScoreSubject: form.ModelScoreSubject);

        await validator.ValidateAndThrowAsync(command, cancellationToken);

        // Enforce DB-equivalent whitespace check (space, TAB, CR, LF) on ModelScoreSubject.
        if (command.ModelScore.HasValue && IsBlankAfterControlStrip(command.ModelScoreSubject))
        {
            throw new BusinessValidationException(
                nameof(command.ModelScoreSubject),
                "ModelScoreSubject must contain non-whitespace characters when ModelScore is provided.");
        }

        if (form.EvidenceImage is null || form.EvidenceImage.Length == 0)
        {
            throw new BusinessValidationException(
                "evidenceImage",
                "Evidence image file is required.");
        }

        long maxBytes = _storageOptions.MaxFileSizeBytes > 0
            ? _storageOptions.MaxFileSizeBytes
            : 5 * 1024 * 1024;

        if (form.EvidenceImage.Length > maxBytes)
        {
            throw new BusinessValidationException(
                "evidenceImage",
                $"Evidence image size ({form.EvidenceImage.Length} bytes) exceeds maximum allowed size ({maxBytes} bytes).");
        }

        Camera? camera = await _dbContext.Cameras
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == command.CameraId, cancellationToken);

        if (camera is null || camera.IsDeleted)
        {
            throw new NotFoundException($"Camera '{command.CameraId}' was not found.");
        }

        if (!camera.IsActive)
        {
            throw new BusinessValidationException(
                nameof(command.CameraId),
                $"Camera '{command.CameraId}' is inactive and cannot accept new violation events.");
        }

        DangerZone? dangerZone = null;
        if (command.DangerZoneId.HasValue)
        {
            dangerZone = await _dbContext.DangerZones
                .AsNoTracking()
                .FirstOrDefaultAsync(z => z.Id == command.DangerZoneId.Value, cancellationToken);

            if (dangerZone is null || dangerZone.IsDeleted)
            {
                throw new NotFoundException($"DangerZone '{command.DangerZoneId.Value}' was not found.");
            }

            if (dangerZone.CameraId != command.CameraId)
            {
                throw new BusinessValidationException(
                    nameof(command.DangerZoneId),
                    "Specified DangerZone does not belong to the specified Camera.");
            }
        }

        // Read image bytes, validate magic bytes + declared MIME type, and compute SHA-256 BEFORE any DB/disk write.
        byte[] imageBytes = await ReadFileBytesAsync(form.EvidenceImage, maxBytes, cancellationToken);
        ValidateImageBytes(imageBytes, form.EvidenceImage.ContentType);
        string evidenceSha256 = Convert.ToHexString(SHA256.HashData(imageBytes)).ToLowerInvariant();

        // Pre-check idempotency by EventId before writing evidence to disk.
        ViolationEvent? existing = await QueryViolationByEventIdAsync(command.EventId, cancellationToken);
        if (existing is not null)
        {
            if (PayloadMatches(existing, command, evidenceSha256))
            {
                return Ok(ViolationEventMapper.ToDto(existing));
            }

            throw new ConflictException(
                $"Violation event '{command.EventId}' already exists with a different payload.");
        }

        // Persist evidence image first; if storage fails, DB remains untouched and no SignalR broadcast is sent.
        StoredEvidenceResult stored = await _evidenceStorage.SaveAsync(
            command.EventId,
            imageBytes,
            form.EvidenceImage.ContentType ?? string.Empty,
            cancellationToken);

        DateTime utcNow = DateTime.UtcNow;
        var entity = new ViolationEvent
        {
            Id = Guid.NewGuid(),
            EventId = command.EventId,
            CameraId = command.CameraId,
            DangerZoneId = command.DangerZoneId,
            TrackId = command.TrackId,
            ViolationType = command.ViolationType,
            OccurredAtUtc = command.OccurredAtUtc,
            ReceivedAtUtc = utcNow,
            ModelScore = command.ModelScore,
            ModelScoreSubject = command.ModelScoreSubject,
            EvidenceImagePath = stored.StoragePath,
            EvidenceContentType = stored.ContentType,
            EvidenceSizeBytes = stored.SizeBytes,
            EvidenceSha256 = stored.Sha256,
            Status = ViolationStatus.New,
            CreatedAtUtc = utcNow
        };

        _dbContext.ViolationEvents.Add(entity);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // Always clean up the newly written file on any DB write failure (zero orphan files).
            await _evidenceStorage.DeleteIfExistsAsync(stored.StoragePath, CancellationToken.None);
            _dbContext.Entry(entity).State = EntityState.Detached;

            if (IsUniqueConstraintViolation(ex))
            {
                ViolationEvent? winner = await QueryViolationByEventIdAsync(command.EventId, cancellationToken);
                if (winner is not null)
                {
                    if (PayloadMatches(winner, command, evidenceSha256))
                    {
                        return Ok(ViolationEventMapper.ToDto(winner));
                    }

                    throw new ConflictException(
                        $"Violation event '{command.EventId}' already exists with a different payload.");
                }
            }

            throw;
        }

        entity.Camera = camera;
        entity.DangerZone = dangerZone;
        ViolationEventDto dto = ViolationEventMapper.ToDto(entity);

        await _violationNotifier.NotifyViolationCreatedAsync(dto, cancellationToken);

        return Created($"/api/violations/{entity.Id}", dto);
    }

    private Task<ViolationEvent?> QueryViolationByEventIdAsync(Guid eventId, CancellationToken cancellationToken)
    {
        return _dbContext.ViolationEvents
            .AsNoTracking()
            .Include(v => v.Camera)
            .Include(v => v.DangerZone)
            .Include(v => v.ReviewedByUser)
            .FirstOrDefaultAsync(v => v.EventId == eventId, cancellationToken);
    }

    private static bool PayloadMatches(
        ViolationEvent existing,
        ViolationIngestCommand command,
        string incomingEvidenceSha256)
    {
        bool scoresEqual = (!existing.ModelScore.HasValue && !command.ModelScore.HasValue)
                           || (existing.ModelScore.HasValue
                               && command.ModelScore.HasValue
                               && Math.Abs(existing.ModelScore.Value - command.ModelScore.Value) < 1e-9);

        return existing.CameraId == command.CameraId
               && existing.DangerZoneId == command.DangerZoneId
               && string.Equals(existing.TrackId, command.TrackId, StringComparison.Ordinal)
               && existing.ViolationType == command.ViolationType
               && existing.OccurredAtUtc == command.OccurredAtUtc
               && scoresEqual
               && string.Equals(existing.ModelScoreSubject, command.ModelScoreSubject, StringComparison.Ordinal)
               && string.Equals(existing.EvidenceSha256, incomingEvidenceSha256, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        Exception? inner = exception.InnerException;
        while (inner is not null)
        {
            if (inner is SqlException sqlEx && (sqlEx.Number == 2601 || sqlEx.Number == 2627))
            {
                return true;
            }

            inner = inner.InnerException;
        }

        return false;
    }

    private static async Task<byte[]> ReadFileBytesAsync(
        IFormFile file,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        await using var ms = new MemoryStream((int)Math.Min(file.Length, maxBytes));
        await file.CopyToAsync(ms, cancellationToken);
        if (ms.Length > maxBytes)
        {
            throw new BusinessValidationException(
                "evidenceImage",
                $"Evidence image size ({ms.Length} bytes) exceeds maximum allowed size ({maxBytes} bytes).");
        }

        return ms.ToArray();
    }

    private static void ValidateImageBytes(ReadOnlySpan<byte> bytes, string? declaredContentType)
    {
        string? detectedType = null;

        if (bytes.Length >= JpegMagic.Length && bytes[..JpegMagic.Length].SequenceEqual(JpegMagic))
        {
            detectedType = "image/jpeg";
        }
        else if (bytes.Length >= PngMagic.Length && bytes[..PngMagic.Length].SequenceEqual(PngMagic))
        {
            detectedType = "image/png";
        }
        else if (bytes.Length >= 12
                 && bytes[..4].SequenceEqual(RiffMagic)
                 && bytes.Slice(8, 4).SequenceEqual(WebpMagic))
        {
            detectedType = "image/webp";
        }

        if (detectedType is null)
        {
            throw new BusinessValidationException(
                "evidenceImage",
                "Unsupported evidence file format. Only JPEG, PNG, and WebP images are allowed.");
        }

        if (!string.IsNullOrWhiteSpace(declaredContentType))
        {
            string normalizedDeclared = declaredContentType.Split(';', 2)[0].Trim().ToLowerInvariant();
            if (normalizedDeclared == "image/jpg")
            {
                normalizedDeclared = "image/jpeg";
            }

            if (!string.Equals(normalizedDeclared, detectedType, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessValidationException(
                    "evidenceImage",
                    $"Declared content type '{declaredContentType}' does not match detected image type '{detectedType}'.");
            }
        }
    }

    private static bool IsBlankAfterControlStrip(string? value)
    {
        if (value is null)
        {
            return true;
        }

        string stripped = value
            .Replace('\t', ' ')
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();

        return stripped.Length == 0;
    }

    private static DateTime NormalizeUtc(DateTime value)
    {
        return value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value.ToUniversalTime();
    }
}
