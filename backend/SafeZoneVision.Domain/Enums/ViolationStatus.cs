namespace SafeZoneVision.Domain.Enums;

/// <summary>
/// Review lifecycle status of a recorded violation event.
/// </summary>
public enum ViolationStatus
{
    New = 1,
    Reviewed = 2,
    Resolved = 3,
    FalsePositive = 4
}
