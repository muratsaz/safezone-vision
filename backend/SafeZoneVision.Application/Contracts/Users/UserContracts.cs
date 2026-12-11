using FluentValidation;

namespace SafeZoneVision.Application.Contracts.Users;

public sealed record RoleDto(Guid Id, string Name, string? Description);

public sealed record UserDto(
    Guid Id,
    string Email,
    string FullName,
    bool IsActive,
    IReadOnlyList<string> Roles,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public sealed record CreateUserRequest(
    string Email,
    string FullName,
    string Password,
    IReadOnlyList<string> Roles,
    bool IsActive = true);

public sealed record UpdateUserRequest(
    string FullName,
    bool IsActive,
    IReadOnlyList<string> Roles,
    string? NewPassword = null);

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(256);

        RuleFor(x => x.FullName)
            .NotEmpty()
            .MaximumLength(200);

        RuleFor(x => x.Password)
            .NotEmpty()
            .MinimumLength(10)
            .MaximumLength(128);

        RuleFor(x => x.Roles)
            .NotNull()
            .Must(r => r.Count > 0)
            .WithMessage("At least one role must be assigned.");

        RuleForEach(x => x.Roles)
            .NotEmpty()
            .MaximumLength(100);
    }
}

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator()
    {
        RuleFor(x => x.FullName)
            .NotEmpty()
            .MaximumLength(200);

        RuleFor(x => x.Roles)
            .NotNull()
            .Must(r => r.Count > 0)
            .WithMessage("At least one role must be assigned.");

        RuleForEach(x => x.Roles)
            .NotEmpty()
            .MaximumLength(100);

        When(x => !string.IsNullOrEmpty(x.NewPassword), () =>
        {
            RuleFor(x => x.NewPassword!)
                .MinimumLength(10)
                .MaximumLength(128);
        });
    }
}
