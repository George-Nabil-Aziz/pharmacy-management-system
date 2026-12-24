using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Organization.Infrastructure.DocumentNumbers;
using Pharmacy.Modules.Organization.Infrastructure.Settings;

namespace Pharmacy.Modules.Organization.Infrastructure;

public static class OrganizationModule
{
    public static IServiceCollection AddOrganizationModule(this IServiceCollection services)
    {
        services.AddSingleton<IBranchDirectory, BranchDirectory>();
        services.AddSingleton<OrganizationService>();
        services.AddSingleton<BranchService>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<IOrganizationDirectory, OrganizationDirectory>();
        services.AddSingleton<ISettingsReader>(sp => sp.GetRequiredService<SettingsService>());
        services.AddSingleton<IDocumentNumbers, DocumentNumbers.DocumentNumbers>();
        return services;
    }

    public static IEndpointRouteBuilder MapOrganizationEndpoints(this IEndpointRouteBuilder app)
    {
        OrganizationEndpoints.Map(app);
        return app;
    }
}
