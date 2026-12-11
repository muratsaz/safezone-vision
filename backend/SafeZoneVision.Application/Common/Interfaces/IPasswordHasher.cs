namespace SafeZoneVision.Application.Common.Interfaces;

/// <summary>
/// Cryptographic password hashing contract using salted key derivation.
/// </summary>
public interface IPasswordHasher
{
    string HashPassword(string password);
    bool VerifyPassword(string password, string passwordHash);
}
