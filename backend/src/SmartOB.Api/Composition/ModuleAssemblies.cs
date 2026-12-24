using System.Reflection;
using SmartOB.Modules.AiProviders;
using SmartOB.Modules.Identity;
using SmartOB.Modules.Orders;
using SmartOB.Modules.Stores;
using SmartOB.Modules.Tenancy;
using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Api.Composition;

public sealed class ModuleAssemblies : IModuleAssemblies
{
    public IReadOnlyList<Assembly> Assemblies { get; } =
    [
        typeof(TenancyModule).Assembly,
        typeof(IdentityModule).Assembly,
        typeof(AiProvidersModule).Assembly,
        typeof(StoresModule).Assembly,
        typeof(OrdersModule).Assembly,
    ];
}
