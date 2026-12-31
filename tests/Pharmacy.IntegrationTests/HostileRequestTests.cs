using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;

namespace Pharmacy.IntegrationTests;

/// <summary>The parts of the security suites S1, S3, S4 and S5 that run over every endpoint (SECURITY-TEST-PLAN). Only against this host in memory.</summary>
public sealed partial class HostileRequestTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Injection = "' OR 1=1; DROP TABLE org.branches; --";

    [GeneratedRegex(@"\{(\w+)[^}]*\}")]
    private static partial Regex RouteParameter();

    private List<RouteEndpoint> Endpoints()
    {
        using var client = pharmacy.Client();
        return [.. pharmacy.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/", StringComparison.Ordinal) || e.RoutePattern.RawText.StartsWith("api/", StringComparison.Ordinal))];
    }

    private static string Path(RouteEndpoint e) => "/" + e.RoutePattern.RawText!.Trim('/');

    private static HttpMethod Method(RouteEndpoint e) => new(e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods[0] ?? "GET");

    private string Url(RouteEndpoint e) => RouteParameter().Replace(Path(e), m => m.Groups[1].Value switch
    {
        "branchId" => pharmacy.BranchId.ToString(),
        "code" or "key" => Uri.EscapeDataString(Injection),
        _ => Guid.NewGuid().ToString(),
    });

    /// <summary>Never a server error, and nothing about the inside of the server.</summary>
    private static string? Leak(ApiResponse answer)
        => answer.Status >= 500 ? $"{answer.Status} {answer.Code}"
            : LeakPattern().Match(answer.Text) is { Success: true } leak ? $"shows '{leak.Value}'" : null;

    [GeneratedRegex(@"\bat Pharmacy\.|Npgsql|PostgresException|SELECT |syntax error|System\.\w+Exception|\.cs:line")]
    private static partial Regex LeakPattern();

    private async Task<string> SendAllAsync(IEnumerable<RouteEndpoint> endpoints, Func<RouteEndpoint, IEnumerable<(string Name, string Url, HttpContent? Body)>> requests)
    {
        var wrong = new List<string>();
        await Parallel.ForEachAsync(endpoints, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (endpoint, ct) =>
        {
            using var client = pharmacy.Client();
            foreach (var (name, url, body) in requests(endpoint))
            {
                using var request = new HttpRequestMessage(Method(endpoint), url) { Content = body };
                request.Headers.Authorization = new("Bearer", pharmacy.Owner.Token);
                request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
                request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
                request.Headers.Add("X-Test-Remote-Ip", $"10.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}.9");
                using var response = await client.SendAsync(request, ct);
                if (Leak(await TestUser.ReadAsync(response)) is { } leak)
                {
                    lock (wrong)
                    {
                        wrong.Add($"{Method(endpoint)} {Path(endpoint)} [{name}]: {leak}");
                    }
                }
            }
        });
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM org.branches")).Should().Be(2, "nothing was dropped or added");
        return string.Join('\n', wrong.Order());
    }

    [Fact] // SEC-I-01, SEC-I-09: every parameter of every list
    public async Task Hostile_parameters_never_reach_the_database_as_code_and_never_break_a_list()
    {
        string[] values = [Injection, "\u202Eevil", "9999999999999999999", "-1", "1e400", "%00", new string('x', 5000), "0001-01-01", "9999-12-31", "[]"];
        var names = "q search sort page pageSize limit cursor from to status type code name phone medicineId categoryId supplierId batchId patientId cashierId actorUserId eventCodes entityId role roleId period date asOf lang format isActive scope".Split(' ');

        var wrong = await SendAllAsync(Endpoints().Where(e => Method(e) == HttpMethod.Get), e =>
            values.Select(v => (v[..Math.Min(20, v.Length)], $"{Url(e)}?{string.Join('&', names.Select(n => $"{n}={(v == "%00" ? v : Uri.EscapeDataString(v))}"))}", (HttpContent?)null))
                .Concat(names.Select(n => (n, $"{Url(e)}?{n}={Uri.EscapeDataString(Injection)}", (HttpContent?)null)))
                .Append(("page", $"{Url(e)}?page=2147483647&pageSize=100", null)));

        wrong.Should().BeEmpty();
    }

    [Fact] // SEC-I-08, SEC-D-05: bodies that no screen sends
    public async Task Hostile_bodies_are_refused_without_a_server_error()
    {
        string[] bodies =
        [
            "", "null", "[]", "[null]", "{", "\"text\"", "123", "{}", """{"lines":null}""", """{"lines":[null]}""", """{"lines":[{}]}""", """{"items":[null],"payments":[null],"branches":[null],"roleIds":[null],"values":null}""",
            """{"values":{"NearExpiryThresholdDays":null,"Unknown":{}}}""", """{"reason":null,"name":{"a":1}}""", """{"email":[],"password":{}}""",
            $$"""{"reason":"{{new string('x', 20000)}}","note":"{{new string('x', 20000)}}","fullName":"{{new string('x', 20000)}}","nameEn":"{{new string('x', 20000)}}"}""",
            """{"lines":[{"medicineId":"00000000-0000-0000-0000-000000000000","quantity":2147483647,"unit":"Pack","unitCost":1e28,"packs":2147483647,"units":2147483647}],"expectedTotal":1e28,"payments":[{"method":"Cash","tenderedAmount":-1e28}]}""",
        ];

        var wrong = await SendAllAsync(Endpoints().Where(e => Method(e) != HttpMethod.Get && !Path(e).EndsWith("/logout-all", StringComparison.Ordinal) && !Path(e).EndsWith("/auth/logout", StringComparison.Ordinal)),
            e => bodies.Select((b, i) => ($"body {i}", Url(e), (HttpContent?)new StringContent(b, Encoding.UTF8, "application/json"))));

        wrong.Should().BeEmpty();
    }

    [Fact] // SEC-I-02: fields that a client may not choose
    public async Task Fields_that_the_server_decides_are_not_taken_from_the_request()
    {
        var (id, other) = (Guid.NewGuid(), Guid.NewGuid());
        var medicine = await pharmacy.MedicineAsync(new { id, organizationId = other, status = "Inactive", lastPurchaseCost = 0.01, createdBy = other });
        medicine.Id.Should().NotBe(id);
        medicine["status"].GetString().Should().Be("Active");
        (await pharmacy.ScalarAsync<bool>("SELECT organization_id = @o AND last_purchase_cost IS NULL AND created_by = @u FROM catalog.medicines WHERE id = @m",
            ("m", medicine.Id), ("o", pharmacy.OrganizationId), ("u", pharmacy.OwnerId))).Should().BeTrue();

        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await user.PutAsync("/api/v1/me/preferences", new { language = "en", theme = "Dark", userId = pharmacy.OwnerId, organizationId = other })).Status.Should().Be(200);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.user_preferences WHERE user_id = @u", ("u", pharmacy.OwnerId))).Should().Be(0);
    }

    [Theory] // SEC-A-06
    [InlineData("alg none")]
    [InlineData("no signature")]
    [InlineData("other user")]
    [InlineData("hmac with the public key")]
    public async Task A_forged_access_token_is_refused(string attack)
    {
        static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var parts = cashier.Token.Split('.');
        var payload = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1].Replace('-', '+').Replace('_', '/').PadRight((parts[1].Length + 3) / 4 * 4, '=')));
        payload.Should().Contain(cashier.Id.ToString());
        var owner = Encode(payload.Replace(cashier.Id.ToString(), pharmacy.OwnerId.ToString(), StringComparison.Ordinal));
        var hmac = $"{Encode("""{"alg":"HS256","typ":"JWT"}""")}.{owner}";
        var token = attack switch
        {
            "alg none" => $"{Encode("""{"alg":"none","typ":"JWT"}""")}.{owner}.",
            "no signature" => $"{parts[0]}.{owner}.",
            "other user" => $"{parts[0]}.{owner}.{parts[2]}",
            _ => $"{hmac}.{Encode(Encoding.UTF8.GetString(System.Security.Cryptography.HMACSHA256.HashData(Encoding.UTF8.GetBytes("public"), Encoding.UTF8.GetBytes(hmac))))}",
        };

        var answer = await (cashier with { Token = token }).GetAsync("/api/v1/auth/me");

        (answer.Status, answer.Code).Should().Be((401, "IDENTITY.UNAUTHENTICATED"));
    }

    [Fact] // SEC-A-02, TS-01-010: the median, because single times depend on what else the computer does
    public async Task An_unknown_address_takes_as_long_as_a_wrong_password()
    {
        var users = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => pharmacy.UserAsync(SystemRoles.Cashier)));
        var (known, unknown) = (new List<double>(), new List<double>());
        async Task MeasureAsync(List<double> times, string email)
        {
            var clock = Stopwatch.StartNew();
            (await pharmacy.LoginAsync(email, "Wrong-Pass-123")).Status.Should().Be(401);
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        await pharmacy.LoginAsync("warm-up@example.eg", "Wrong-Pass-123");
        for (var round = 0; round < 4; round++) // four each: the fifth locks
        {
            foreach (var user in users)
            {
                await MeasureAsync(known, user.Email);
                await MeasureAsync(unknown, $"nobody{Guid.NewGuid():N}@example.eg");
            }
        }

        static double Median(List<double> times) => times.Order().ElementAt(times.Count / 2);
        Math.Abs(Median(known) - Median(unknown)).Should().BeLessThan(50, $"known {Median(known):F0} ms, unknown {Median(unknown):F0} ms");
    }

    [Theory] // S1: the other half of the matrix in AuthorizationTests: whoever holds the permission is let in
    [InlineData(SystemRoles.Owner)]
    [InlineData(SystemRoles.Manager)]
    [InlineData(SystemRoles.Pharmacist)]
    [InlineData(SystemRoles.Cashier)]
    [InlineData(SystemRoles.Inventory)]
    [InlineData(SystemRoles.Accountant)]
    public async Task A_role_with_the_permission_is_let_in_to_the_own_branch(string role)
    {
        var user = role == SystemRoles.Owner ? pharmacy.Owner : await pharmacy.UserAsync(role, allBranches: true); // some lists of the whole organization need all branches
        var allowed = Endpoints().Where(e => Method(e) == HttpMethod.Get
            && e.Metadata.GetMetadata<AccessPolicy>()?.Permission is { } permission && SystemRoles.PermissionsOf(role).Contains(permission)).ToList();
        allowed.Should().HaveCountGreaterThan(10);
        var refused = new List<string>();
        foreach (var endpoint in allowed)
        {
            var answer = await user.GetAsync(Url(endpoint));
            if (answer.Status == 401 || answer.Code is "IDENTITY.PERMISSION_DENIED" or "IDENTITY.BRANCH_ACCESS_DENIED")
            {
                refused.Add($"{Path(endpoint)}: {answer.Status} {answer.Code}");
            }
        }

        string.Join('\n', refused).Should().BeEmpty();
    }

    [Fact] // SEC-D-01, NFR-G-10: the real log of a host with everything switched on that production writes
    public async Task The_log_has_no_secrets_and_no_data_of_patients()
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"pms-log-{Guid.NewGuid():N}.txt");
        var token = "";
        try
        {
            await using (var factory = pharmacy.Factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Serilog:MinimumLevel"] = "Information", ["Serilog:WriteTo:0:Name"] = "File", ["Serilog:WriteTo:0:Args:path"] = file, ["Serilog:Using:0"] = "Serilog.Sinks.File",
            }))))
            {
                using var client = factory.CreateClient();
                var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u AND revoked_at IS NULL LIMIT 1", ("u", pharmacy.OwnerId));
                token = factory.Services.GetRequiredService<TokenService>().CreateAccessToken(pharmacy.OwnerId, pharmacy.OrganizationId, session);
                async Task<ApiResponse> Send(HttpMethod method, string url, object? body = null)
                {
                    using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : System.Net.Http.Json.JsonContent.Create(body) };
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Headers.Add("X-Requested-With", "XMLHttpRequest");
                    return await TestUser.ReadAsync(await client.SendAsync(request));
                }

                await Send(HttpMethod.Post, "/api/v1/auth/login", new { email = "secret.person@example.eg", password = "Secret-Pass-99" });
                var patient = await Send(HttpMethod.Post, "/api/v1/patients", new { fullName = "Hidden Zaghloul", mobilePhone = "01099887766", confirmNotDuplicate = true });
                await Send(HttpMethod.Post, $"/api/v1/patients/{patient.Id}/consents", new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" });
                (await Send(HttpMethod.Post, $"/api/v1/patients/{patient.Id}/allergies", new { substanceText = "Zanthoxylum", severity = "Unknown", source = "PatientReported" })).Status.Should().Be(201);
                (await Send(HttpMethod.Post, $"/api/v1/patients/{patient.Id}/conditions", new { name = "Zanthoxylum" })).Status.Should().Be(201);
                (await Send(HttpMethod.Post, $"/api/v1/patients/{patient.Id}/notes", new { text = "Zanthoxylum" })).Status.Should().Be(201);
                await Send(HttpMethod.Post, "/api/v1/patients", new { fullName = "Hidden Zaghloul", mobilePhone = "01099887766", nationalId = "29001011234567", confirmNotDuplicate = true });
                foreach (var search in new[] { "q=Hidden Zaghloul", "phone=01099887766", "search=01099887766" })
                {
                    await Send(HttpMethod.Get, "/api/v1/patients?" + search);
                }

                (await Send(HttpMethod.Get, "/test/throw")).Status.Should().Be(500); // so that the log is certainly not empty
            }

            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var log = await new StreamReader(stream).ReadToEndAsync();
            log.Should().Contain("secret-internal-detail", "the failure is in the log");
            foreach (var secret in new[] { "Secret-Pass-99", "Zaghloul", "1099887766", "Zanthoxylum", "29001011234567", token, token.Split('.')[2] })
            {
                log.Should().NotContain(secret);
            }
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
                // The host may hold its log a moment longer; the folder is a temporary one.
            }
        }
    }

    [Theory] // SEC-I-03, VR-03-016: at most four decimals and no surprises
    [InlineData("1.00005")]
    [InlineData("-1")]
    [InlineData("1e20")]
    [InlineData("79228162514264337593543950335")]
    public async Task Impossible_prices_are_refused(string price)
    {
        var refused = await pharmacy.Owner.PostAsync(CatalogData.Medicines, await pharmacy.MedicineRequestAsync(new { price = new { packPrice = decimal.Parse(price, NumberStyles.Float, CultureInfo.InvariantCulture) } }));
        refused.Status.Should().Be(400, refused.Text);
    }
}
