using SafeZoneVision.Domain.Entities;

namespace SafeZoneVision.Application.Common.Interfaces;

/// <summary>
/// Issues JWT access tokens, cryptographic refresh tokens, and deterministic SHA-256 hashes.
/// </summary>
public interface ITokenService
{
    string GenerateAccessToken(User user, IEnumerable<string> roles, out DateTime expiresAtUtc);

    string GenerateRefreshToken();

    string ComputeSha256Hash(string input);
}
