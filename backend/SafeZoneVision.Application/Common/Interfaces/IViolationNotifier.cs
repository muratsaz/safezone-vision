using SafeZoneVision.Application.Contracts.Violations;

namespace SafeZoneVision.Application.Common.Interfaces;

/// <summary>
/// Broadcasts newly persisted violation events to real-time subscribers (e.g., SignalR clients).
/// </summary>
public interface IViolationNotifier
{
    Task NotifyViolationCreatedAsync(
        ViolationEventDto violation,
        CancellationToken cancellationToken = default);
}
