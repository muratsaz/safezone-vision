using FluentValidation;

namespace SafeZoneVision.Application.Contracts.ServiceApiKeys;

public sealed record ServiceApiKeyDto(
    Guid Id,
    string Name,
    string KeyPrefix,
    bool IsActive,
    DateTime? ExpiresAtUtc,
    DateTime? LastUsedAtUtc,
    IReadOnlyList<Guid> CameraIds,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public sealed record CreateServiceApiKeyRequest(
    string Name,
    DateTime? ExpiresAtUtc = null,
    IReadOnlyList<Guid>? CameraIds = null);

public sealed record CreateServiceApiKeyResponse(
    ServiceApiKeyDto Key,
    string ApiKey);

public sealed record UpdateServiceApiKeyCamerasRequest(
    IReadOnlyList<Guid> CameraIds);

public sealed class CreateServiceApiKeyRequestValidator : AbstractValidator<CreateServiceApiKeyRequest>
{
    public CreateServiceApiKeyRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(150);

        When(x => x.ExpiresAtUtc.HasValue, () =>
        {
            RuleFor(x => x.ExpiresAtUtc!.Value)
                .GreaterThan(_ => DateTime.UtcNow)
                .WithMessage("ExpiresAtUtc must be in the future.");
        });

        When(x => x.CameraIds is not null, () =>
        {
            RuleForEach(x => x.CameraIds!)
                .NotEmpty();
        });
    }
}

public sealed class UpdateServiceApiKeyCamerasRequestValidator : AbstractValidator<UpdateServiceApiKeyCamerasRequest>
{
    public UpdateServiceApiKeyCamerasRequestValidator()
    {
        RuleFor(x => x.CameraIds)
            .NotNull();

        RuleForEach(x => x.CameraIds)
            .NotEmpty();
    }
}
