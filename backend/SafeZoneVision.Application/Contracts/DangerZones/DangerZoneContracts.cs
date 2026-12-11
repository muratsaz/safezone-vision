using FluentValidation;
using SafeZoneVision.Application.Common.Validation;

namespace SafeZoneVision.Application.Contracts.DangerZones;

public sealed record PolygonPointDto(double X, double Y);

public sealed record DangerZoneDto(
    Guid Id,
    Guid CameraId,
    string CameraName,
    string Name,
    bool IsActive,
    IReadOnlyList<PolygonPointDto> Polygon,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public sealed record CreateDangerZoneRequest(
    Guid CameraId,
    string Name,
    IReadOnlyList<PolygonPointDto> Polygon,
    bool IsActive = true);

public sealed record UpdateDangerZoneRequest(
    string Name,
    IReadOnlyList<PolygonPointDto> Polygon,
    bool IsActive);

public sealed class CreateDangerZoneRequestValidator : AbstractValidator<CreateDangerZoneRequest>
{
    public CreateDangerZoneRequestValidator()
    {
        RuleFor(x => x.CameraId)
            .NotEmpty();

        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(200);

        RuleFor(x => x.Polygon)
            .NotNull()
            .Custom((polygon, context) =>
            {
                PolygonValidationResult result = PolygonGeometryValidator.Validate(polygon);
                if (!result.IsValid)
                {
                    context.AddFailure(nameof(CreateDangerZoneRequest.Polygon), result.ErrorMessage ?? "Invalid polygon geometry.");
                }
            });
    }
}

public sealed class UpdateDangerZoneRequestValidator : AbstractValidator<UpdateDangerZoneRequest>
{
    public UpdateDangerZoneRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(200);

        RuleFor(x => x.Polygon)
            .NotNull()
            .Custom((polygon, context) =>
            {
                PolygonValidationResult result = PolygonGeometryValidator.Validate(polygon);
                if (!result.IsValid)
                {
                    context.AddFailure(nameof(UpdateDangerZoneRequest.Polygon), result.ErrorMessage ?? "Invalid polygon geometry.");
                }
            });
    }
}
