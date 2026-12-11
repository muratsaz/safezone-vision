using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafeZoneVision.API.Security;
using SafeZoneVision.Application.Common.Exceptions;
using SafeZoneVision.Application.Common.Extensions;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Application.Contracts.Users;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Infrastructure.Persistence;

namespace SafeZoneVision.API.Controllers;

[ApiController]
[Authorize(Policy = PolicyNames.AdminOnly)]
public sealed class UsersController : ControllerBase
{
    private readonly SafeZoneDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;

    public UsersController(
        SafeZoneDbContext dbContext,
        IPasswordHasher passwordHasher)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
    }

    [HttpGet("api/roles")]
    [ProducesResponseType(typeof(IReadOnlyList<RoleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<RoleDto>>> GetRoles(CancellationToken cancellationToken)
    {
        List<RoleDto> roles = await _dbContext.Roles
            .AsNoTracking()
            .OrderBy(r => r.Name)
            .Select(r => new RoleDto(r.Id, r.Name, r.Description))
            .ToListAsync(cancellationToken);

        return Ok(roles);
    }

    [HttpGet("api/users")]
    [ProducesResponseType(typeof(IReadOnlyList<UserDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<UserDto>>> GetAll(CancellationToken cancellationToken)
    {
        List<User> users = await _dbContext.Users
            .AsNoTracking()
            .WhereNotDeleted()
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .OrderBy(u => u.Email)
            .ToListAsync(cancellationToken);

        return Ok(users.Select(MapToDto).ToList());
    }

    [HttpGet("api/users/{id:guid}")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        User? user = await _dbContext.Users
            .AsNoTracking()
            .WhereNotDeleted()
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

        if (user is null)
        {
            throw new NotFoundException($"User '{id}' was not found.");
        }

        return Ok(MapToDto(user));
    }

    [HttpPost("api/users")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserDto>> Create(
        [FromBody] CreateUserRequest request,
        [FromServices] IValidator<CreateUserRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        string normalizedEmail = request.Email.Trim().ToLowerInvariant();
        bool emailExists = await _dbContext.Users
            .AsNoTracking()
            .AnyAsync(u => u.Email == normalizedEmail, cancellationToken);

        if (emailExists)
        {
            throw new ConflictException($"A user with email '{normalizedEmail}' already exists.");
        }

        List<Role> matchedRoles = await ResolveAndValidateRolesAsync(request.Roles, cancellationToken);

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = normalizedEmail,
            FullName = request.FullName.Trim(),
            PasswordHash = _passwordHasher.HashPassword(request.Password),
            IsActive = request.IsActive
        };

        foreach (Role role in matchedRoles)
        {
            user.UserRoles.Add(new UserRole
            {
                UserId = user.Id,
                RoleId = role.Id,
                Role = role
            });
        }

        _dbContext.Users.Add(user);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = user.Id }, MapToDto(user));
    }

    [HttpPut("api/users/{id:guid}")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserDto>> Update(
        Guid id,
        [FromBody] UpdateUserRequest request,
        [FromServices] IValidator<UpdateUserRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        User? user = await _dbContext.Users
            .WhereNotDeleted()
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

        if (user is null)
        {
            throw new NotFoundException($"User '{id}' was not found.");
        }

        List<Role> matchedRoles = await ResolveAndValidateRolesAsync(request.Roles, cancellationToken);

        user.FullName = request.FullName.Trim();
        user.IsActive = request.IsActive;

        if (!string.IsNullOrEmpty(request.NewPassword))
        {
            user.PasswordHash = _passwordHasher.HashPassword(request.NewPassword);
        }

        HashSet<Guid> targetRoleIds = matchedRoles.Select(r => r.Id).ToHashSet();
        List<UserRole> toRemove = user.UserRoles.Where(ur => !targetRoleIds.Contains(ur.RoleId)).ToList();
        foreach (UserRole ur in toRemove)
        {
            user.UserRoles.Remove(ur);
        }

        HashSet<Guid> currentRoleIds = user.UserRoles.Select(ur => ur.RoleId).ToHashSet();
        foreach (Role role in matchedRoles.Where(r => !currentRoleIds.Contains(r.Id)))
        {
            user.UserRoles.Add(new UserRole
            {
                UserId = user.Id,
                RoleId = role.Id,
                Role = role
            });
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (!user.IsActive)
        {
            DateTime utcNow = DateTime.UtcNow;
            await _dbContext.RefreshTokens
                .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(t => t.RevokedAtUtc, utcNow),
                    cancellationToken);
        }

        return Ok(MapToDto(user));
    }

    [HttpDelete("api/users/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        User? user = await _dbContext.Users
            .WhereNotDeleted()
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

        if (user is null)
        {
            throw new NotFoundException($"User '{id}' was not found.");
        }

        DateTime utcNow = DateTime.UtcNow;
        user.IsDeleted = true;
        user.DeletedAtUtc = utcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);

        await _dbContext.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(t => t.RevokedAtUtc, utcNow),
                cancellationToken);

        return NoContent();
    }

    private async Task<List<Role>> ResolveAndValidateRolesAsync(
        IReadOnlyList<string> requestedRoleNames,
        CancellationToken cancellationToken)
    {
        List<string> distinctRequested = requestedRoleNames
            .Select(r => r.Trim())
            .Where(r => !string.IsNullOrEmpty(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        List<Role> allRoles = await _dbContext.Roles.ToListAsync(cancellationToken);
        var roleByName = allRoles.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);

        var matched = new List<Role>();
        var unknown = new List<string>();

        foreach (string roleName in distinctRequested)
        {
            if (roleByName.TryGetValue(roleName, out Role? role))
            {
                matched.Add(role);
            }
            else
            {
                unknown.Add(roleName);
            }
        }

        if (unknown.Count > 0)
        {
            throw new BusinessValidationException(
                "Roles",
                $"Unknown role(s): {string.Join(", ", unknown)}.");
        }

        return matched;
    }

    private static UserDto MapToDto(User user)
    {
        IReadOnlyList<string> roles = user.UserRoles
            .Select(ur => ur.Role.Name)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToArray();

        return new UserDto(
            user.Id,
            user.Email,
            user.FullName,
            user.IsActive,
            roles,
            user.CreatedAtUtc,
            user.UpdatedAtUtc);
    }
}
