namespace SafeZoneVision.Application.Common.Security;

/// <summary>
/// Masks embedded userinfo credentials (e.g., RTSP username/password) in URIs
/// before returning them in API responses or writing them to logs.
/// </summary>
public static class UriCredentialMasker
{
    private const string MaskedUserInfo = "***:***";

    public static string MaskCredentials(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return uri ?? string.Empty;
        }

        string trimmed = uri.Trim();
        int schemeSeparatorIndex = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparatorIndex < 0)
        {
            return trimmed;
        }

        int authorityStart = schemeSeparatorIndex + 3;
        int authorityEnd = trimmed.IndexOfAny(['/', '?', '#'], authorityStart);
        if (authorityEnd < 0)
        {
            authorityEnd = trimmed.Length;
        }

        int authorityLength = authorityEnd - authorityStart;
        if (authorityLength <= 0)
        {
            return trimmed;
        }

        int atIndex = trimmed.LastIndexOf('@', authorityEnd - 1, authorityLength);
        if (atIndex < authorityStart)
        {
            return trimmed;
        }

        return string.Concat(
            trimmed.AsSpan(0, authorityStart),
            MaskedUserInfo,
            trimmed.AsSpan(atIndex));
    }
}
