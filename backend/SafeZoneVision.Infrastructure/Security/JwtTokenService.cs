using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Infrastructure.Options;

namespace SafeZoneVision.Infrastructure.Security;

/// <summary>
/// HS256 JWT access token generator, cryptographic refresh token generator, and SHA-256 hasher.
/// </summary>
public sealed class JwtTokenService : ITokenService
{
    private const int MinimumSigningKeyBytes = 32;
    private const int RefreshTokenByteLength = 64;

    private readonly JwtOptions _options;

    public JwtTokenService(IOptions<JwtOptions> options)
    {
        _options = options.Value;
    }

    public string GenerateAccessToken(User user, IEnumerable<string> roles, out DateTime expiresAtUtc)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(roles);

        if (string.IsNullOrWhiteSpace(_options.SigningKey))
        {
            throw new InvalidOperationException(
                "JWT signing key 'Jwt:SigningKey' is missing. Configure a 256-bit+ secret via environment variable 'Jwt__SigningKey'.");
        }

        byte[] keyBytes = Encoding.UTF8.GetBytes(_options.SigningKey);
        if (keyBytes.Length < MinimumSigningKeyBytes)
        {
            throw new InvalidOperationException(
                $"JWT signing key 'Jwt:SigningKey' must be at least {MinimumSigningKeyBytes} bytes for HS256.");
        }

        int lifetimeMinutes = _options.AccessTokenMinutes > 0 ? _options.AccessTokenMinutes : 15;
        DateTime utcNow = DateTime.UtcNow;
        expiresAtUtc = utcNow.AddMinutes(lifetimeMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Name, user.FullName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        foreach (string role in roles.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        var signingKey = new SymmetricSecurityKey(keyBytes);
        var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: utcNow,
            expires: expiresAtUtc,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public string GenerateRefreshToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(RefreshTokenByteLength);
        return Base64UrlEncoder.Encode(bytes);
    }

    public string ComputeSha256Hash(string input)
    {
        ArgumentException.ThrowIfNullOrEmpty(input);

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
