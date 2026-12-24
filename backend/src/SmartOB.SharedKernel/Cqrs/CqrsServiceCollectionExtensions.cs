using System.Reflection;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace SmartOB.SharedKernel.Cqrs;

public static class CqrsServiceCollectionExtensions
{
    public static IServiceCollection AddSmartObCqrs(
        this IServiceCollection services,
        IReadOnlyList<Assembly> moduleAssemblies)
    {
        services.AddScoped<ISender, Dispatcher>();

        // Outermost first: Telemetry wraps Validation so validation failures are traced/timed.
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(TelemetryPipelineBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));

        foreach (var assembly in moduleAssemblies)
        {
            var handlerRegistrations = assembly.GetTypes()
                .Where(t => t is { IsAbstract: false, IsInterface: false })
                .SelectMany(t => t.GetInterfaces()
                    .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
                    .Select(i => (Service: i, Implementation: t)));

            foreach (var (service, implementation) in handlerRegistrations)
            {
                services.AddScoped(service, implementation);
            }
        }

        services.AddValidatorsFromAssemblies(moduleAssemblies, includeInternalTypes: true);
        return services;
    }
}
