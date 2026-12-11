using Microsoft.AspNetCore.SignalR;
using SafeZoneVision.API.Hubs;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Application.Contracts.Violations;

namespace SafeZoneVision.API.Services;

public sealed class SignalRViolationNotifier : IViolationNotifier
{
    public const string ViolationCreatedMethod = "ViolationCreated";

    private readonly IHubContext<ViolationsHub> _hubContext;

    public SignalRViolationNotifier(IHubContext<ViolationsHub> hubContext)
    {
        _hubContext = hubContext;
    }

    public Task NotifyViolationCreatedAsync(
        ViolationEventDto violation,
        CancellationToken cancellationToken = default)
    {
        return _hubContext.Clients.All.SendAsync(
            ViolationCreatedMethod,
            violation,
            cancellationToken);
    }
}
