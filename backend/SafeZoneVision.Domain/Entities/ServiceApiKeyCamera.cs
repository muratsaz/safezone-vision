namespace SafeZoneVision.Domain.Entities;

/// <summary>
/// Join entity scoping a <see cref="ServiceApiKey"/> to specific authorized <see cref="Camera"/> instances.
/// </summary>
public class ServiceApiKeyCamera
{
    public Guid ServiceApiKeyId { get; set; }

    public ServiceApiKey ServiceApiKey { get; set; } = null!;

    public Guid CameraId { get; set; }

    public Camera Camera { get; set; } = null!;
}
