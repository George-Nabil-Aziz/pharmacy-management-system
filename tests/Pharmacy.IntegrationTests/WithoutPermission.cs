using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.Modules.Identity.Infrastructure;

namespace Pharmacy.IntegrationTests;

/// <summary>A host in which nobody has one permission, for combinations of permissions that no system role has.</summary>
internal static class WithoutPermission
{
    public static WebApplicationFactory<Program> Without(this ApiFactory factory, string permission) => factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
    {
        var loader = services.Last(s => s.ServiceType == typeof(IActorLoader)).ImplementationType!;
        services.AddSingleton<IActorLoader>(sp => new Loader(permission, (IActorLoader)ActivatorUtilities.CreateInstance(sp, loader)));
    }));

    /// <summary>A client of this host, signed in as the owner. Every host has its own key for tokens.</summary>
    public static async Task<HttpClient> ClientAsync(this WebApplicationFactory<Program> host, TestPharmacy pharmacy)
    {
        var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u AND revoked_at IS NULL LIMIT 1", ("u", pharmacy.OwnerId));
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", host.Services.GetRequiredService<TokenService>().CreateAccessToken(pharmacy.OwnerId, pharmacy.OrganizationId, session));
        client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        return client;
    }

    private sealed class Loader(string permission, IActorLoader inner) : IActorLoader
    {
        public async Task<Actor?> LoadAsync(Guid userId, CancellationToken cancellationToken) => Less(await inner.LoadAsync(userId, cancellationToken));

        public async Task<Actor?> LoadAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken) => Less(await inner.LoadAsync(userId, sessionId, cancellationToken));

        private Actor? Less(Actor? actor) => actor is null ? null : actor with { Permissions = actor.Permissions.Where(p => p != permission).ToHashSet() };
    }
}
