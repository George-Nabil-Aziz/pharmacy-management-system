using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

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

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp => new TokenService(signingKey, Issuer, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new AuthService(ConnectionString(sp), sp.GetRequiredService<TokenService>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new UserStore(ConnectionString(sp), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new LoginRateLimiter(sp.GetRequiredService<TimeProvider>()));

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
            options.Events = new JwtBearerEvents
            {
                // 401 as RFC 9457 problem with a stable code (US-01-02-AC4).
                OnChallenge = async context =>
                {
                    context.HandleResponse();
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers.WWWAuthenticate = "Bearer";
                    context.Response.ContentType = "application/problem+json";
                    await context.Response.WriteAsync(JsonSerializer.Serialize(new
                    {
                        title = "Authentication is required.",
                        status = 401,
                        code = "IDENTITY.UNAUTHENTICATED",
                        traceId = context.HttpContext.TraceIdentifier,
                    }));
                },
            };
        });
        services.AddAuthorization();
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
