using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Hosting.WindowsServices;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Email;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Host;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.BuildingBlocks.Web.Logging;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.Modules.Identity.Infrastructure.Endpoints;
using Serilog;
using Serilog.Formatting.Compact;

// A Windows service starts in the system folder; its settings are beside the program. Both lines do nothing in a console.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null });
builder.Services.AddWindowsService();

// Structured JSON logs with a correlation id; secrets and tokens never reach the sink (NFR-G-10).
// The framework writes the whole address of every request, and a search contains names and telephone numbers of patients.
builder.Host.UseSerilog((context, services, configuration) => configuration
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.With<RedactingEnricher>()
    .WriteTo.Console(new CompactJsonFormatter()), preserveStaticLogger: true); // every host its own: the tests run several in one process

builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);

// Every problem has the correlation id as traceId; only unhandled exceptions have no code of their own (API-DESIGN §5).
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = c =>
{
    c.ProblemDetails.Extensions["traceId"] = c.HttpContext.TraceIdentifier; // the framework puts its own activity id there
    if (c.ProblemDetails.Status == StatusCodes.Status500InternalServerError && c.ProblemDetails.Extensions.TryAdd("code", "COMMON.INTERNAL_ERROR"))
    {
        c.ProblemDetails.Title = ServerTexts.Message(c.HttpContext, new Error("COMMON.INTERNAL_ERROR", "Something went wrong.", ErrorKind.Internal));
    }
});
builder.Services.AddExceptionHandler<DatabaseExceptionHandler>();
builder.Services.AddHealthChecks();
builder.Services.AddModules(builder.Configuration, builder.Environment);

// Uploaded files live in a private folder and are only served through authorized endpoints (D-06).
builder.Services.AddSingleton<IFileStorage>(_ => new LocalFileStorage(Path.Combine(builder.Environment.ContentRootPath,
    builder.Configuration["Files:RootPath"] ?? throw new InvalidOperationException("Files:RootPath is not configured."))));

// Uploaded files are scanned for malware when the address of a ClamAV daemon is configured (OD-G-01).
var scanner = builder.Configuration.GetSection("MalwareScanner").Get<ClamAvOptions>() ?? new ClamAvOptions();
scanner.Validate();
builder.Services.AddSingleton(scanner);
builder.Services.AddSingleton<IMalwareScanner, ClamAvScanner>();

// Notifications are only written for an e-mail when there is a server that could send it.
var email = builder.Configuration.GetSection("Email").Get<EmailOptions>() ?? new EmailOptions();
builder.Services.AddSingleton(email);

// Background jobs (ADR-007 amended). Not in the integration tests: they run a job themselves when they need it.
if (!builder.Environment.IsEnvironment("Testing"))
{
    if (!string.IsNullOrWhiteSpace(email.SmtpHost) && string.IsNullOrWhiteSpace(builder.Configuration["App:PublicUrl"]))
    {
        throw new InvalidOperationException("App:PublicUrl must be configured when e-mail is: the links in e-mails start with it.");
    }

    builder.Services.AddSingleton<IBackgroundJob, EmailJob>();
    builder.Services.AddSingleton<IJobRunStore>(sp => new PostgresJobRunStore(sp.GetRequiredService<Db>().ConnectionString));
    builder.Services.AddSingleton<JobScheduler>();
    builder.Services.AddHostedService<JobHostedService>();
}

var app = builder.Build();

// `dotnet Pharmacy.Host.dll migrate` applies the database migrations and exits (used by deployment, ADR-011).
var migrateOnly = args.Contains("migrate", StringComparer.OrdinalIgnoreCase);
if (migrateOnly || app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    var connectionString = app.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
    try
    {
        await Modules.MigrateAsync(connectionString);
    }
    catch (Exception ex) when (migrateOnly && (ex is InvalidOperationException or Npgsql.NpgsqlException))
    {
        await Console.Error.WriteLineAsync(ex.Message); // read by update.ps1
        Environment.ExitCode = 1;
    }

    if (migrateOnly)
    {
        return;
    }
}

// `dotnet Pharmacy.Host.dll provision <definition.json> [--add-organization]` creates the pharmacy, its branch and the
// Owner account (US-02-04-AC8). See tools/provision.sample.json.
if (args.Length >= 2 && string.Equals(args[0], "provision", StringComparison.OrdinalIgnoreCase))
{
    var connectionString = app.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
    await Modules.MigrateAsync(connectionString);
    var definition = System.Text.Json.JsonSerializer.Deserialize<Pharmacy.Host.Bootstrap.ProvisioningDefinition>(
        await File.ReadAllTextAsync(args[1]), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
        ?? throw new InvalidOperationException("The provisioning file is empty.");
    var result = await new Pharmacy.Host.Bootstrap.OrganizationProvisioner(connectionString, TimeProvider.System)
        .ProvisionAsync(definition, args.Contains("--add-organization", StringComparer.OrdinalIgnoreCase));
    if (!result.IsSuccess)
    {
        await Console.Error.WriteLineAsync($"Provisioning failed: {result.Error!.Code} {result.Error.Message} " +
            string.Join("; ", (result.Error.FieldErrors ?? new Dictionary<string, string[]>()).Select(e => $"{e.Key}: {string.Join(",", e.Value)}")));
        Environment.ExitCode = 1;
        return;
    }

    Console.WriteLine($"Provisioned organization {result.Value!.OrganizationId}, branch {result.Value.BranchId}, owner {result.Value.OwnerUserId}. The owner must change the temporary password at first sign-in.");
    return;
}

// `Pharmacy.Host reset-owner-password <e-mail>` gives an Owner a temporary password and removes the second factor, for the case that nobody can sign in any
// more (docs/operations). Whoever may start it on the server could change the database anyway; the audit log names the operator.
if (args.Length >= 1 && string.Equals(args[0], "reset-owner-password", StringComparison.OrdinalIgnoreCase))
{
    var reset = args.Length == 2 ? await app.Services.GetRequiredService<PasswordResets>().ResetOwnerByOperatorAsync(args[1], CancellationToken.None) : null;
    if (reset is not { IsSuccess: true })
    {
        await Console.Error.WriteLineAsync(reset?.Error!.Message ?? "Usage: Pharmacy.Host reset-owner-password <e-mail>");
        Environment.ExitCode = 1;
        return;
    }

    Console.WriteLine($"Temporary password: {reset.Value}");
    Console.WriteLine("It must be changed at the next sign-in. It is not stored anywhere; all sessions of the owner have ended, and two-step sign-in is off for this account.");
    return;
}

if (!app.Environment.IsEnvironment("Testing"))
{
    app.Services.GetRequiredService<IFileStorage>(); // a missing folder setting stops the start, not the first upload
    new ClamAvScanner(scanner).LogState(app.Logger, app.Environment.IsProduction());
    app.Services.GetRequiredService<MfaKey>().LogState(app.Logger);
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<ActionLogMiddleware>();

// Unhandled exceptions become RFC 9457 problem responses without stack traces (API-DESIGN §5).
app.UseExceptionHandler();

// Failures produced by the framework itself (unknown route, malformed JSON) get a problem body with a stable code too.
app.UseStatusCodePages(async context =>
{
    var http = context.HttpContext;
    var error = http.Response.StatusCode switch
    {
        StatusCodes.Status400BadRequest => new Error("COMMON.VALIDATION_FAILED", "The request is not valid.", ErrorKind.Validation),
        StatusCodes.Status404NotFound => new Error("COMMON.NOT_FOUND", "The resource was not found.", ErrorKind.NotFound),
        StatusCodes.Status405MethodNotAllowed => new Error("COMMON.METHOD_NOT_ALLOWED", "This is not possible here.", ErrorKind.MethodNotAllowed),
        StatusCodes.Status413PayloadTooLarge => new Error("COMMON.PAYLOAD_TOO_LARGE", "The request is too large.", ErrorKind.PayloadTooLarge),
        StatusCodes.Status415UnsupportedMediaType => new Error("COMMON.UNSUPPORTED_MEDIA_TYPE", "The server does not accept this kind of content.", ErrorKind.UnsupportedMediaType),
        _ => null,
    };
    if (error is not null)
    {
        await ProblemDetailsMapping.ToHttpResult(error, http).ExecuteAsync(http);
    }
});

// A web server on the same computer passes the address of the client on. Only the loopback address is trusted as such a proxy.
app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto });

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
    app.MapGet("/test/throw", (Func<IResult>)(() => throw new InvalidOperationException("secret-internal-detail"))).AllowAnonymous();
    app.MapGet("/test/unprotected", () => "reached");
    app.MapGet("/test/branches/{branchId}", (Guid branchId) => branchId).RequireSignedIn();
}

app.UseMiddleware<RequestSourceMiddleware>();
app.UseAuthentication();
app.UseMiddleware<UserRateLimitMiddleware>();
app.UseMiddleware<AuthorizationMiddleware>();

app.MapHealthChecks("/health/live").AllowAnonymous();
app.MapModules();

await app.RunAsync();


// Required so WebApplicationFactory<Program> can reference the entry point from the integration tests.
public partial class Program;
