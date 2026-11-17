using System.Net;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web.Logging;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.Modules.Identity.Infrastructure.Endpoints;
using Pharmacy.Modules.Organization.Infrastructure.DocumentNumbers;
using Serilog;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);

// Structured JSON logs with a correlation id; secrets and tokens never reach the sink (NFR-G-10).
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .Enrich.With<RedactingEnricher>()
    .WriteTo.Console(new CompactJsonFormatter()));

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();
builder.Services.AddIdentityModule(builder.Configuration, builder.Environment);

var app = builder.Build();

// `dotnet Pharmacy.Host.dll migrate` applies the database migrations and exits (used by deployment, ADR-011).
var migrateOnly = args.Contains("migrate", StringComparer.OrdinalIgnoreCase);
if (migrateOnly || app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    var connectionString = app.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
    await MigrateAsync(connectionString);
    if (migrateOnly)
    {
        return;
    }
}

app.UseMiddleware<CorrelationIdMiddleware>();

// Unhandled exceptions become RFC 9457 problem responses without stack traces (API-DESIGN §5).
app.UseExceptionHandler();

if (app.Environment.IsEnvironment("Testing"))
{
    // Integration tests simulate client IP addresses (rate limiting) with a header; only in the Testing environment.
    app.Use(async (context, next) =>
    {
        if (IPAddress.TryParse(context.Request.Headers["X-Test-Remote-Ip"], out var ip))
        {
            context.Connection.RemoteIpAddress = ip;
        }

        await next(context);
    });
    app.MapGet("/test/throw", (Func<IResult>)(() => throw new InvalidOperationException("secret-internal-detail")));
}

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health/live");
app.MapIdentityEndpoints();

await app.RunAsync();

static async Task MigrateAsync(string connectionString)
{
    // Order: platform first (audit, jobs), then modules.
    await SqlMigrator.ApplyAsync(connectionString, SqlMigrator.FromAssembly(typeof(SqlMigrator).Assembly));
    await SqlMigrator.ApplyAsync(connectionString, SqlMigrator.FromAssembly(typeof(DocumentNumberService).Assembly));
    await SqlMigrator.ApplyAsync(connectionString, SqlMigrator.FromAssembly(typeof(AuthService).Assembly));
}

// Required so WebApplicationFactory<Program> can reference the entry point from the integration tests.
public partial class Program;
