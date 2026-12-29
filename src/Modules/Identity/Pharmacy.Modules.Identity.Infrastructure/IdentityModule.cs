using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Identity.Infrastructure.Endpoints;

namespace Pharmacy.Modules.Identity.Infrastructure;

public static class IdentityModule
{
    public const string Issuer = "pharmacy";

    /// <summary>
    /// Registers authentication (JWT bearer, ES256) and the identity services. The signing key comes from
    /// <c>Auth:SigningKeyPem</c>; in Development and Testing an ephemeral key is generated when none is configured
    /// (tokens then stop working after a restart). Production refuses to start without a key.
    /// </summary>
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var signingKey = LoadSigningKey(configuration["Auth:SigningKeyPem"], environment);
        string ConnectionString(IServiceProvider _) => configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");

        var publicUrl = configuration["App:PublicUrl"] ?? ""; // the links in e-mails start with it

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp => new TokenService(signingKey, Issuer, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(MfaKey.From(configuration, environment));
        services.AddSingleton<MfaEnrollment>();
        services.AddSingleton(sp => new AuthService(ConnectionString(sp), sp.GetRequiredService<TokenService>(), sp.GetRequiredService<MfaKey>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new UserStore(ConnectionString(sp), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new Db(ConnectionString(sp)));
        services.AddSingleton<IActorLoader, ActorLoader>();
        services.AddSingleton<IUserDirectory, UserLookup>();
        services.AddSingleton<ISignInHistory, SignInLookup>();
        services.AddSingleton<IUserContacts, UserLookup>();
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<EmailConfirmations>(sp, publicUrl));
        services.AddSingleton<AttemptLimiter>();
        services.AddSingleton(new RequestOrigins(publicUrl));
        services.AddSingleton(new RequestLimitOptions(configuration.GetValue("RateLimits:RequestsPerUserPerMinute", 300)));
        services.AddSingleton<IBackgroundJob>(sp => new SignInCleanupJob(sp.GetRequiredService<Db>(), sp.GetRequiredService<TimeProvider>(),
            TimeSpan.FromDays(configuration.GetValue("Identity:LoginAttemptRetentionDays", 180))));
        services.AddSingleton<CustomRoles>();
        services.AddSingleton<UserCreation>();
        services.AddSingleton<UserDirectory>();
        services.AddSingleton<UserAssignments>();
        services.AddSingleton<UserStatus>();
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<Invitations>(sp, publicUrl));
        services.AddSingleton<LoginHistory>();
        services.AddSingleton<SessionManagement>();
        services.AddSingleton<ManagerOverrides>();
        services.AddSingleton<IManagerOverrides>(sp => sp.GetRequiredService<ManagerOverrides>());
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<PasswordResets>(sp, publicUrl));

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = Issuer,
                ValidAudience = Issuer,
                IssuerSigningKey = new ECDsaSecurityKey(signingKey),
                ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = "sub",
            };

            // A browser cannot send headers when it opens a WebSocket, so SignalR puts the token into the address, for these addresses only (US-10-12).
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    if (context.Request.Path.StartsWithSegments("/hubs"))
                    {
                        context.Token = context.Request.Query["access_token"];
                    }

                    return Task.CompletedTask;
                },
            };
        });
        return services;
    }

    private static ECDsa LoadSigningKey(string? pem, IHostEnvironment environment)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (!string.IsNullOrWhiteSpace(pem))
        {
            key.ImportFromPem(pem);
            return key;
        }

        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return key; // ephemeral development key
        }

        key.Dispose();
        throw new InvalidOperationException("Auth:SigningKeyPem must be configured outside Development (ADR-005).");
    }
}
