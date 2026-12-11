using Microsoft.Extensions.DependencyInjection;

namespace SafeZoneVision.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers Application-layer services.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        return services;
    }
}
