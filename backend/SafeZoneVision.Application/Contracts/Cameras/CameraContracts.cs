using FluentValidation;
using SafeZoneVision.Domain.Enums;

namespace SafeZoneVision.Application.Contracts.Cameras;

public sealed record CameraDto(
    Guid Id,
    Guid SiteId,
    string SiteName,
    string Name,
    CameraSourceType SourceType,
    string MaskedSourceUri,
    bool IsActive,
    int ActiveDangerZoneCount,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public sealed record CreateCameraRequest(
    Guid SiteId,
    string Name,
    CameraSourceType SourceType,
    string SourceUri,
    bool IsActive = true);

public sealed record UpdateCameraRequest(
    Guid SiteId,
    string Name,
    CameraSourceType SourceType,
    string? SourceUri,
    bool IsActive);

public sealed class CreateCameraRequestValidator : AbstractValidator<CreateCameraRequest>
{
    public CreateCameraRequestValidator()
    {
        RuleFor(x => x.SiteId)
            .NotEmpty();

        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(200);

        RuleFor(x => x.SourceType)
            .IsInEnum();

        RuleFor(x => x.SourceUri)
            .MaximumLength(1000)
            .When(x => !string.IsNullOrWhiteSpace(x.SourceUri));
    }
}

public sealed class UpdateCameraRequestValidator : AbstractValidator<UpdateCameraRequest>
{
    public UpdateCameraRequestValidator()
    {
        RuleFor(x => x.SiteId)
            .NotEmpty();

        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(200);

        RuleFor(x => x.SourceType)
            .IsInEnum();

        RuleFor(x => x.SourceUri)
            .MaximumLength(1000)
            .When(x => !string.IsNullOrWhiteSpace(x.SourceUri));
    }
}
