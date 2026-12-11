using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using SafeZoneVision.Application.Common.Exceptions;

namespace SafeZoneVision.API.Security;

public static class ClaimsPrincipalExtensions
{
    public static Guid GetRequiredUserId(this ClaimsPrincipal user)
    {
        string? rawId = user.FindFirstValue(ClaimTypes.NameIdentifier)
                        ?? user.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if (!Guid.TryParse(rawId, out Guid userId) || userId == Guid.Empty)
        {
            throw new UnauthorizedException("Invalid user identity token.");
        }

        return userId;
    }

    public static bool HasCameraScope(this ClaimsPrincipal user, Guid cameraId)
    {
        string expected = cameraId.ToString();
        return user.FindAll(ServiceApiKeyDefaults.AllowedCameraIdClaimType)
            .Any(c => string.Equals(c.Value, expected, StringComparison.OrdinalIgnoreCase));
    }
}
