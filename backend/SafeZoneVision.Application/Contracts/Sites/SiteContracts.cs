using FluentValidation;

namespace SafeZoneVision.Application.Contracts.Sites;

public sealed record SiteDto(
    Guid Id,
    string Name,
    bool IsActive,
    int ActiveCameraCount,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public sealed record CreateSiteRequest(string Name, bool IsActive = true);

public sealed record UpdateSiteRequest(string Name, bool IsActive);

public sealed class CreateSiteRequestValidator : AbstractValidator<CreateSiteRequest>
{
    public CreateSiteRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(200);
    }
}

public sealed class UpdateSiteRequestValidator : AbstractValidator<UpdateSiteRequest>
{
    public UpdateSiteRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(200);
    }
}
