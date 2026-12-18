using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafeZoneVision.API.Mapping;
using SafeZoneVision.API.Security;
using SafeZoneVision.Application.Common.Exceptions;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Application.Contracts.Violations;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Domain.Enums;
using SafeZoneVision.Infrastructure.Persistence;

namespace SafeZoneVision.API.Controllers;

[ApiController]
[Route("api/violations")]
public sealed class ViolationsController : ControllerBase
{
    private readonly SafeZoneDbContext _dbContext;
    private readonly IEvidenceStorage _evidenceStorage;

    public ViolationsController(
        SafeZoneDbContext dbContext,
        IEvidenceStorage evidenceStorage)
    {
        _dbContext = dbContext;
        _evidenceStorage = evidenceStorage;
    }

    [HttpGet]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(PagedResult<ViolationEventDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<ViolationEventDto>>> GetPaged(
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] Guid? siteId = null,
        [FromQuery] Guid? cameraId = null,
        [FromQuery] Guid? dangerZoneId = null,
        [FromQuery] ViolationType? violationType = null,
        [FromQuery] ViolationStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromServices] IValidator<ViolationFilterQuery> validator = null!,
        CancellationToken cancellationToken = default)
    {
        if (pageSize > 100)
        {
            throw new BusinessValidationException(
                nameof(pageSize),
                "PageSize must be between 1 and 100.");
        }

        var filter = new ViolationFilterQuery(
            SiteId: siteId,
            CameraId: cameraId,
            DangerZoneId: dangerZoneId,
            ViolationType: violationType,
            Status: status,
            FromUtc: fromUtc,
            ToUtc: toUtc,
            Page: page,
            PageSize: pageSize);

        await validator.ValidateAndThrowAsync(filter, cancellationToken);

        // Intentionally NO soft-delete filtering on Camera, DangerZone, or ReviewedByUser
        // so historical violation archives always retain complete audit metadata.
        IQueryable<ViolationEvent> query = _dbContext.ViolationEvents
            .AsNoTracking()
            .Include(v => v.Camera)
            .Include(v => v.DangerZone)
            .Include(v => v.ReviewedByUser);

        if (siteId.HasValue)
        {
            query = query.Where(v => v.Camera.SiteId == siteId.Value);
        }

        if (cameraId.HasValue)
        {
            query = query.Where(v => v.CameraId == cameraId.Value);
        }

        if (dangerZoneId.HasValue)
        {
            query = query.Where(v => v.DangerZoneId == dangerZoneId.Value);
        }

        if (violationType.HasValue)
        {
            query = query.Where(v => v.ViolationType == violationType.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(v => v.Status == status.Value);
        }

        if (fromUtc.HasValue)
        {
            DateTime from = NormalizeUtc(fromUtc.Value);
            query = query.Where(v => v.OccurredAtUtc >= from);
        }

        if (toUtc.HasValue)
        {
            DateTime to = NormalizeUtc(toUtc.Value);
            query = query.Where(v => v.OccurredAtUtc <= to);
        }

        int totalCount = await query.CountAsync(cancellationToken);

        List<ViolationEvent> entities = await query
            .OrderByDescending(v => v.OccurredAtUtc)
            .ThenByDescending(v => v.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = entities.Select(ViolationEventMapper.ToDto).ToList();
        return Ok(new PagedResult<ViolationEventDto>(items, totalCount, page, pageSize));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(ViolationEventDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ViolationEventDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        ViolationEvent? entity = await _dbContext.ViolationEvents
            .AsNoTracking()
            .Include(v => v.Camera)
            .Include(v => v.DangerZone)
            .Include(v => v.ReviewedByUser)
            .FirstOrDefaultAsync(v => v.Id == id, cancellationToken);

        if (entity is null)
        {
            throw new NotFoundException($"ViolationEvent '{id}' was not found.");
        }

        return Ok(ViolationEventMapper.ToDto(entity));
    }

    [HttpGet("{id:guid}/evidence")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEvidence(Guid id, CancellationToken cancellationToken)
    {
        string? storagePath = await _dbContext.ViolationEvents
            .AsNoTracking()
            .Where(v => v.Id == id)
            .Select(v => v.EvidenceImagePath)
            .FirstOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(storagePath))
        {
            throw new NotFoundException($"Evidence for violation '{id}' was not found.");
        }

        EvidenceFileStream? evidenceStream = await _evidenceStorage.OpenReadAsync(storagePath, cancellationToken);
        if (evidenceStream is null)
        {
            throw new NotFoundException($"Evidence file for violation '{id}' was not found.");
        }

        Response.Headers.CacheControl = "private, max-age=3600";
        return File(evidenceStream.Content, evidenceStream.ContentType);
    }

    [HttpPatch("{id:guid}/review")]
    [Authorize(Policy = PolicyNames.SafetyOfficerOrAdmin)]
    [ProducesResponseType(typeof(ViolationEventDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ViolationEventDto>> Review(
        Guid id,
        [FromBody] ReviewViolationRequest request,
        [FromServices] IValidator<ReviewViolationRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        ViolationEvent? entity = await _dbContext.ViolationEvents
            .Include(v => v.Camera)
            .Include(v => v.DangerZone)
            .FirstOrDefaultAsync(v => v.Id == id, cancellationToken);

        if (entity is null)
        {
            throw new NotFoundException($"ViolationEvent '{id}' was not found.");
        }

        Guid reviewerId = User.GetRequiredUserId();
        User? reviewer = await _dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == reviewerId, cancellationToken);

        if (reviewer is null || reviewer.IsDeleted || !reviewer.IsActive)
        {
            throw new UnauthorizedException("Reviewer account is inactive or no longer available.");
        }

        entity.Status = request.Status;
        entity.ReviewNotes = request.ReviewNotes?.Trim();
        entity.ReviewedByUserId = reviewer.Id;
        entity.ReviewedAtUtc = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);

        entity.ReviewedByUser = reviewer;
        return Ok(ViolationEventMapper.ToDto(entity));
    }

    [HttpGet("summary/by-camera")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(IReadOnlyList<CameraViolationSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<CameraViolationSummaryDto>>> GetSummaryByCamera(
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] Guid? siteId = null,
        [FromQuery] Guid? cameraId = null,
        [FromQuery] ViolationType? violationType = null,
        [FromQuery] ViolationStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        ValidateDateRange(fromUtc, toUtc);

        IQueryable<ViolationEvent> query = _dbContext.ViolationEvents.AsNoTracking();

        if (siteId.HasValue)
        {
            query = query.Where(v => v.Camera.SiteId == siteId.Value);
        }

        if (cameraId.HasValue)
        {
            query = query.Where(v => v.CameraId == cameraId.Value);
        }

        if (violationType.HasValue)
        {
            query = query.Where(v => v.ViolationType == violationType.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(v => v.Status == status.Value);
        }

        if (fromUtc.HasValue)
        {
            DateTime from = NormalizeUtc(fromUtc.Value);
            query = query.Where(v => v.OccurredAtUtc >= from);
        }

        if (toUtc.HasValue)
        {
            DateTime to = NormalizeUtc(toUtc.Value);
            query = query.Where(v => v.OccurredAtUtc <= to);
        }

        var rows = await query
            .GroupBy(v => new { v.CameraId, v.Camera.Name, v.Camera.IsDeleted })
            .Select(g => new
            {
                g.Key.CameraId,
                CameraName = g.Key.Name,
                CameraIsDeleted = g.Key.IsDeleted,
                TotalCount = g.Count(),
                NewCount = g.Sum(v => v.Status == ViolationStatus.New ? 1 : 0),
                ReviewedCount = g.Sum(v => v.Status == ViolationStatus.Reviewed ? 1 : 0),
                ResolvedCount = g.Sum(v => v.Status == ViolationStatus.Resolved ? 1 : 0),
                FalsePositiveCount = g.Sum(v => v.Status == ViolationStatus.FalsePositive ? 1 : 0)
            })
            .ToListAsync(cancellationToken);

        List<CameraViolationSummaryDto> summaries = rows
            .OrderByDescending(s => s.TotalCount)
            .ThenBy(s => s.CameraName, StringComparer.Ordinal)
            .Select(s => new CameraViolationSummaryDto(
                s.CameraId,
                s.CameraName,
                s.CameraIsDeleted,
                s.TotalCount,
                s.NewCount,
                s.ReviewedCount,
                s.ResolvedCount,
                s.FalsePositiveCount))
            .ToList();

        return Ok(summaries);
    }

    [HttpGet("summary/trends")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(IReadOnlyList<ViolationTrendBucketDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<ViolationTrendBucketDto>>> GetTrends(
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] Guid? siteId = null,
        [FromQuery] Guid? cameraId = null,
        [FromQuery] ViolationType? violationType = null,
        [FromQuery] ViolationStatus? status = null,
        [FromQuery] string granularity = "daily",
        CancellationToken cancellationToken = default)
    {
        ValidateDateRange(fromUtc, toUtc);

        bool isDaily = string.Equals(granularity, "daily", StringComparison.OrdinalIgnoreCase);
        bool isWeekly = string.Equals(granularity, "weekly", StringComparison.OrdinalIgnoreCase);

        if (!isDaily && !isWeekly)
        {
            throw new BusinessValidationException(
                nameof(granularity),
                "Granularity must be either 'daily' or 'weekly'.");
        }

        IQueryable<ViolationEvent> query = _dbContext.ViolationEvents.AsNoTracking();

        if (siteId.HasValue)
        {
            query = query.Where(v => v.Camera.SiteId == siteId.Value);
        }

        if (cameraId.HasValue)
        {
            query = query.Where(v => v.CameraId == cameraId.Value);
        }

        if (violationType.HasValue)
        {
            query = query.Where(v => v.ViolationType == violationType.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(v => v.Status == status.Value);
        }

        if (fromUtc.HasValue)
        {
            DateTime from = NormalizeUtc(fromUtc.Value);
            query = query.Where(v => v.OccurredAtUtc >= from);
        }

        if (toUtc.HasValue)
        {
            DateTime to = NormalizeUtc(toUtc.Value);
            query = query.Where(v => v.OccurredAtUtc <= to);
        }

        var rows = await query
            .Select(v => new { v.OccurredAtUtc, v.ViolationType })
            .ToListAsync(cancellationToken);

        List<ViolationTrendBucketDto> buckets = rows
            .GroupBy(r => isDaily
                ? DateTime.SpecifyKind(r.OccurredAtUtc.Date, DateTimeKind.Utc)
                : StartOfIsoWeekUtc(r.OccurredAtUtc))
            .OrderBy(g => g.Key)
            .Select(g => new ViolationTrendBucketDto(
                BucketStartUtc: g.Key,
                TotalCount: g.Count(),
                NoHelmetCount: g.Count(x => x.ViolationType == ViolationType.NoHelmet),
                NoVestCount: g.Count(x => x.ViolationType == ViolationType.NoVest),
                DangerZoneEntryCount: g.Count(x => x.ViolationType == ViolationType.DangerZoneEntry)))
            .ToList();

        return Ok(buckets);
    }

    private static void ValidateDateRange(DateTime? fromUtc, DateTime? toUtc)
    {
        if (fromUtc.HasValue && toUtc.HasValue && NormalizeUtc(toUtc.Value) < NormalizeUtc(fromUtc.Value))
        {
            throw new BusinessValidationException(
                nameof(toUtc),
                "ToUtc must be greater than or equal to FromUtc.");
        }
    }

    private static DateTime StartOfIsoWeekUtc(DateTime utcDateTime)
    {
        DateTime date = DateTime.SpecifyKind(utcDateTime.Date, DateTimeKind.Utc);
        int diff = (7 + (date.DayOfWeek - DayOfWeek.Monday)) % 7;
        return date.AddDays(-diff);
    }

    private static DateTime NormalizeUtc(DateTime value)
    {
        return value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value.ToUniversalTime();
    }
}
