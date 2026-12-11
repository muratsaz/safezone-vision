using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SafeZoneVision.API.Security;

namespace SafeZoneVision.API.Hubs;

[Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
public sealed class ViolationsHub : Hub
{
}
