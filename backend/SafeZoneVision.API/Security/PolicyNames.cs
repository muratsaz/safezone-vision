namespace SafeZoneVision.API.Security;

public static class PolicyNames
{
    public const string AdminOnly = "AdminOnly";
    public const string SafetyOfficerOrAdmin = "SafetyOfficerOrAdmin";
    public const string AllAuthenticatedRoles = "AllAuthenticatedRoles";
    public const string AiServiceIngest = "AiServiceIngest";
}

public static class ServiceApiKeyDefaults
{
    public const string AuthenticationScheme = "ServiceApiKey";
    public const string HeaderName = "X-API-Key";
    public const string ServiceKeyIdClaimType = "service_key_id";
    public const string ServiceKeyNameClaimType = "service_key_name";
    public const string AllowedCameraIdClaimType = "allowed_camera_id";
}
