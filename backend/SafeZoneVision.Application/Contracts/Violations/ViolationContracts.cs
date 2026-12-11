using FluentValidation;
using SafeZoneVision.Domain.Enums;

namespace SafeZoneVision.Application.Contracts.Violations;

public sealed record ViolationEventDto(
    Guid Id,
    Guid EventId,
    Guid CameraId,
    string CameraName,
    bool CameraIsDeleted,
    Guid? DangerZoneId,
    string? DangerZoneName,
    bool DangerZoneIsDeleted,
    string? TrackId,
    ViolationType ViolationType,
    DateTime OccurredAtUtc,
    DateTime ReceivedAtUtc,
    double? ModelScore,
    string? ModelScoreSubject,
    bool HasEvidence,
    string? EvidenceContentType,
    long? EvidenceSizeBytes,
    ViolationStatus Status,
    Guid? ReviewedByUserId,
    string? ReviewedByUserName,
    DateTime? ReviewedAtUtc,
    string? ReviewNotes,
    DateTime CreatedAtUtc);

public sealed record ViolationIngestCommand(
    Guid EventId,
    Guid CameraId,
    Guid? DangerZoneId,
    string? TrackId,
    ViolationType ViolationType,
    DateTime OccurredAtUtc,
    double? ModelScore,
    string? ModelScoreSubject);

public sealed record ReviewViolationRequest(
    ViolationStatus Status,
    string? ReviewNotes);

public sealed record ViolationFilterQuery(
    Guid? SiteId = null,
    Guid? CameraId = null,
    Guid? DangerZoneId = null,
    ViolationType? ViolationType = null,
    ViolationStatus? Status = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    int Page = 1,
    int PageSize = 25);

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int Page,
    int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling((double)TotalCount / PageSize);
}

public sealed record CameraViolationSummaryDto(
    Guid CameraId,
    string CameraName,
    bool CameraIsDeleted,
    int TotalCount,
    int NewCount,
    int ReviewedCount,
    int ResolvedCount,
    int FalsePositiveCount);

public sealed record ViolationTrendBucketDto(
    DateTime BucketStartUtc,
    int TotalCount,
    int NoHelmetCount,
    int NoVestCount,
    int DangerZoneEntryCount);

public sealed class ViolationIngestCommandValidator : AbstractValidator<ViolationIngestCommand>
{
    public ViolationIngestCommandValidator()
    {
        RuleFor(x => x.EventId)
            .NotEmpty();

        RuleFor(x => x.CameraId)
            .NotEmpty();

        RuleFor(x => x.TrackId)
            .MaximumLength(100);

        RuleFor(x => x.ViolationType)
            .IsInEnum();

        RuleFor(x => x.OccurredAtUtc)
            .NotEmpty();

        RuleFor(x => x.ModelScoreSubject)
            .MaximumLength(100);

        When(x => x.ViolationType == ViolationType.DangerZoneEntry, () =>
        {
            RuleFor(x => x.DangerZoneId)
                .NotNull()
                .Must(id => id != Guid.Empty)
                .WithMessage("DangerZoneId is required for DangerZoneEntry violations.");

            RuleFor(x => x.ModelScore)
                .Null()
                .WithMessage("ModelScore must be null for geometric DangerZoneEntry violations.");

            RuleFor(x => x.ModelScoreSubject)
                .Null()
                .WithMessage("ModelScoreSubject must be null for geometric DangerZoneEntry violations.");
        });

        When(x => x.ModelScore.HasValue, () =>
        {
            RuleFor(x => x.ModelScore!.Value)
                .Must(double.IsFinite)
                .InclusiveBetween(0.0, 1.0);

            RuleFor(x => x.ModelScoreSubject)
                .Must(s => !string.IsNullOrWhiteSpace(s))
                .WithMessage("ModelScoreSubject is required when ModelScore is provided.");
        });

        When(x => !x.ModelScore.HasValue, () =>
        {
            RuleFor(x => x.ModelScoreSubject)
                .Null()
                .WithMessage("ModelScoreSubject must be null when ModelScore is null.");
        });
    }
}

public sealed class ReviewViolationRequestValidator : AbstractValidator<ReviewViolationRequest>
{
    public ReviewViolationRequestValidator()
    {
        RuleFor(x => x.Status)
            .IsInEnum();

        RuleFor(x => x.ReviewNotes)
            .MaximumLength(1000);
    }
}

public sealed class ViolationFilterQueryValidator : AbstractValidator<ViolationFilterQuery>
{
    public ViolationFilterQueryValidator()
    {
        RuleFor(x => x.Page)
            .GreaterThanOrEqualTo(1);

        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, 200);

        When(x => x.ViolationType.HasValue, () =>
        {
            RuleFor(x => x.ViolationType!.Value)
                .IsInEnum();
        });

        When(x => x.Status.HasValue, () =>
        {
            RuleFor(x => x.Status!.Value)
                .IsInEnum();
        });

        When(x => x.FromUtc.HasValue && x.ToUtc.HasValue, () =>
        {
            RuleFor(x => x.ToUtc!.Value)
                .GreaterThanOrEqualTo(x => x.FromUtc!.Value)
                .WithMessage("ToUtc must be greater than or equal to FromUtc.");
        });
    }
}
