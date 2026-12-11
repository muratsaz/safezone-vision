using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SafeZoneVision.API.Security;
using SafeZoneVision.Application.Common.Exceptions;
using SafeZoneVision.Application.Common.Extensions;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Application.Contracts.Auth;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Infrastructure.Options;
using SafeZoneVision.Infrastructure.Persistence;

namespace SafeZoneVision.API.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly SafeZoneDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ITokenService _tokenService;
    private readonly JwtOptions _jwtOptions;

    public AuthController(
        SafeZoneDbContext dbContext,
        IPasswordHasher passwordHasher,
        ITokenService tokenService,
        IOptions<JwtOptions> jwtOptions)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _jwtOptions = jwtOptions.Value;
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthResponse>> Login(
        [FromBody] LoginRequest request,
        [FromServices] IValidator<LoginRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        string normalizedEmail = request.Email.Trim().ToLowerInvariant();

        User? user = await _dbContext.Users
            .AsNoTracking()
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Email == normalizedEmail, cancellationToken);

        if (user is null
            || user.IsDeleted
            || !user.IsActive
            || !_passwordHasher.VerifyPassword(request.Password, user.PasswordHash))
        {
            throw new UnauthorizedException("Invalid email or password.");
        }

        IReadOnlyList<string> roles = user.UserRoles
            .Select(ur => ur.Role.Name)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToArray();

        DateTime utcNow = DateTime.UtcNow;
        string accessToken = _tokenService.GenerateAccessToken(user, roles, out DateTime accessExpiresAtUtc);
        string rawRefreshToken = _tokenService.GenerateRefreshToken();
        string refreshTokenHash = _tokenService.ComputeSha256Hash(rawRefreshToken);

        int refreshDays = _jwtOptions.RefreshTokenDays > 0 ? _jwtOptions.RefreshTokenDays : 7;
        DateTime refreshExpiresAtUtc = utcNow.AddDays(refreshDays);

        var refreshTokenEntity = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = refreshTokenHash,
            CreatedAtUtc = utcNow,
            ExpiresAtUtc = refreshExpiresAtUtc
        };

        _dbContext.RefreshTokens.Add(refreshTokenEntity);
        await _dbContext.SaveChangesAsync(cancellationToken);

        var response = new AuthResponse(
            AccessToken: accessToken,
            AccessTokenExpiresAtUtc: accessExpiresAtUtc,
            RefreshToken: rawRefreshToken,
            RefreshTokenExpiresAtUtc: refreshExpiresAtUtc,
            User: new UserProfileDto(user.Id, user.Email, user.FullName, roles));

        return Ok(response);
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthResponse>> Refresh(
        [FromBody] RefreshRequest request,
        [FromServices] IValidator<RefreshRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        string incomingHash = _tokenService.ComputeSha256Hash(request.RefreshToken);
        DateTime utcNow = DateTime.UtcNow;

        RefreshToken? existingToken = await _dbContext.RefreshTokens
            .AsNoTracking()
            .Include(t => t.User)
                .ThenInclude(u => u.UserRoles)
                    .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(t => t.TokenHash == incomingHash, cancellationToken);

        if (existingToken is null
            || existingToken.RevokedAtUtc is not null
            || existingToken.ExpiresAtUtc <= utcNow
            || existingToken.User.IsDeleted
            || !existingToken.User.IsActive)
        {
            throw new UnauthorizedException("Invalid, expired, or revoked refresh token.");
        }

        User user = existingToken.User;
        IReadOnlyList<string> roles = user.UserRoles
            .Select(ur => ur.Role.Name)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToArray();

        string newAccessToken = _tokenService.GenerateAccessToken(user, roles, out DateTime accessExpiresAtUtc);
        string newRawRefreshToken = _tokenService.GenerateRefreshToken();
        string newRefreshHash = _tokenService.ComputeSha256Hash(newRawRefreshToken);

        int refreshDays = _jwtOptions.RefreshTokenDays > 0 ? _jwtOptions.RefreshTokenDays : 7;
        DateTime newRefreshExpiresAtUtc = utcNow.AddDays(refreshDays);

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        // Atomic single-use revocation prevents concurrent replay of the same refresh token.
        int revokedRows = await _dbContext.RefreshTokens
            .Where(t => t.Id == existingToken.Id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.RevokedAtUtc, utcNow)
                    .SetProperty(t => t.ReplacedByTokenHash, newRefreshHash),
                cancellationToken);

        if (revokedRows == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new UnauthorizedException("Refresh token has already been used or revoked.");
        }

        _dbContext.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = newRefreshHash,
            CreatedAtUtc = utcNow,
            ExpiresAtUtc = newRefreshExpiresAtUtc
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var response = new AuthResponse(
            AccessToken: newAccessToken,
            AccessTokenExpiresAtUtc: accessExpiresAtUtc,
            RefreshToken: newRawRefreshToken,
            RefreshTokenExpiresAtUtc: newRefreshExpiresAtUtc,
            User: new UserProfileDto(user.Id, user.Email, user.FullName, roles));

        return Ok(response);
    }

    [HttpPost("logout")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Logout(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] LogoutRequest? request,
        [FromServices] IValidator<LogoutRequest> validator,
        CancellationToken cancellationToken)
    {
        Guid userId = User.GetRequiredUserId();
        DateTime utcNow = DateTime.UtcNow;

        if (request is not null && !string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            await validator.ValidateAndThrowAsync(request, cancellationToken);

            string tokenHash = _tokenService.ComputeSha256Hash(request.RefreshToken);
            await _dbContext.RefreshTokens
                .Where(t => t.UserId == userId && t.TokenHash == tokenHash && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(t => t.RevokedAtUtc, utcNow),
                    cancellationToken);
        }
        else
        {
            await _dbContext.RefreshTokens
                .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(t => t.RevokedAtUtc, utcNow),
                    cancellationToken);
        }

        return NoContent();
    }

    [HttpGet("me")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(UserProfileDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<UserProfileDto>> Me(CancellationToken cancellationToken)
    {
        Guid userId = User.GetRequiredUserId();

        User? user = await _dbContext.Users
            .AsNoTracking()
            .WhereNotDeleted()
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user is null || !user.IsActive)
        {
            throw new UnauthorizedException("User account is inactive or no longer available.");
        }

        IReadOnlyList<string> roles = user.UserRoles
            .Select(ur => ur.Role.Name)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToArray();

        return Ok(new UserProfileDto(user.Id, user.Email, user.FullName, roles));
    }
}
