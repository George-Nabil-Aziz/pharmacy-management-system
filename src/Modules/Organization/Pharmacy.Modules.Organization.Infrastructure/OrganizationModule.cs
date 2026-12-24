using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Organization.Infrastructure.Settings;

namespace Pharmacy.Modules.Organization.Infrastructure;

public static class OrganizationModule
{
    public static IServiceCollection AddOrganizationModule(this IServiceCollection services)
    {
        services.AddSingleton<IBranchDirectory, BranchDirectory>();
        services.AddSingleton<IOrganizationDirectory, OrganizationDirectory>();
        services.AddSingleton(sp => new SettingsService(sp.GetRequiredService<Db>().ConnectionString));
        services.AddSingleton<ISettingsReader>(sp => sp.GetRequiredService<SettingsService>());
        return services;
    }

    public static IEndpointRouteBuilder MapOrganizationEndpoints(this IEndpointRouteBuilder app) => app;
}
