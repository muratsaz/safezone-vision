using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace SafeZoneVision.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers Application-layer services and FluentValidation validators.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly);

        return services;
    }
}
