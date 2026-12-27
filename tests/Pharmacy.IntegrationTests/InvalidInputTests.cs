using System.Net.Http.Headers;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Pharmacy.IntegrationTests;

/// <summary>Input that no screen sends but a program can: the answer is a 4xx with a code, never a 500 (API-DESIGN §5).</summary>
public sealed class InvalidInputTests(TestPharmacy pharmacy, TestingFactory host) : IClassFixture<TestPharmacy>, IClassFixture<TestingFactory>
{
    private string Branch => $"/api/v1/branches/{pharmacy.BranchId}";

    private async Task<ApiResponse> SendAsync(string url, HttpContent content, string? patchOf = null)
    {
        using var client = pharmacy.Client();
        using var request = new HttpRequestMessage(patchOf is null ? HttpMethod.Post : HttpMethod.Patch, url) { Content = content };
        request.Headers.Authorization = new("Bearer", pharmacy.Owner.Token);
        if (patchOf is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", patchOf);
        }

        return await TestUser.ReadAsync(await client.SendAsync(request));
    }

    [Theory] // PostgreSQL stores neither a NUL character nor half of a surrogate pair
    [InlineData("""{"email":"a\u0000@example.eg","password":"x"}""")]
    [InlineData("""{"email":"a\ud800@example.eg","password":"x"}""")]
    public async Task A_sign_in_with_an_impossible_character_is_refused(string body)
        => (await SendAsync("/api/v1/auth/login", new StringContent(body, Encoding.UTF8, "application/json"))).Status.Should().BeOneOf(400, 401);

    [Theory]
    [InlineData("DefaultReceiptFormat")]
    [InlineData("CashVarianceTolerance")]
    [InlineData("ReceiptFooterAr")]
    public async Task A_setting_with_half_a_character_is_refused(string key)
    {
        var settings = await pharmacy.Owner.GetAsync($"{Branch}/settings");
        var refused = await SendAsync($"{Branch}/settings", new StringContent($$$"""{"values":{"{{{key}}}":"\ud800"}}""", Encoding.UTF8, "application/json"), settings.ETag);
        refused.Status.Should().Be(400, refused.Text);
        refused.FieldError(key).Should().Be("SETTINGS.INVALID_VALUE");
    }

    [Theory]
    [InlineData("""{"RoleDiscountLimits":{"\ud800":1}}""")]
    public async Task A_role_with_half_a_character_is_refused(string values)
    {
        var settings = await pharmacy.Owner.GetAsync("/api/v1/settings/organization");
        var refused = await SendAsync("/api/v1/settings/organization", new StringContent($$"""{"values":{{values}}}""", Encoding.UTF8, "application/json"), settings.ETag);
        refused.Status.Should().Be(400, refused.Text);
    }

    [Theory] // the body of a PATCH is read field by field, later than other bodies
    [InlineData("""{"fullName":"Dr. One","fullName":"Dr. Two"}""")]
    [InlineData("""{"\ud800":"x"}""")]
    [InlineData("""{"fullName":"Dr. \ud800"}""")]
    [InlineData("""{"fullName":{"a":1,"a":2}}""")]
    public async Task A_change_that_cannot_be_read_is_refused(string body)
    {
        var prescriber = await pharmacy.Owner.PostAsync("/api/v1/prescribers", new { fullName = "Dr. Unchanged" });
        var refused = await SendAsync($"/api/v1/prescribers/{prescriber.Id}", new StringContent(body, Encoding.UTF8, "application/json"), prescriber.ETag);
        (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"), refused.Text);
    }

    [Theory]
    [InlineData("/api/v1/users?search=ab%00")]
    [InlineData("/api/v1/catalog/medicines/search?q=abc%00")]
    public async Task A_search_with_an_impossible_character_is_refused(string url)
    {
        var refused = await pharmacy.Owner.GetAsync(url);
        (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
    }

    [Fact]
    public async Task A_name_with_an_impossible_character_is_refused()
    {
        var refused = await pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = "Nile\0Pharma" });
        (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
    }

    [Fact] // VR-04-003: the month after 12/9999 does not exist
    public async Task The_last_possible_month_is_no_expiry_date()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        var refused = await pharmacy.Owner.PostAsync($"{Branch}/inventory/opening-balances", new { lines = new[] { new { medicineId = medicine, batchNumber = "A1", expiry = "12/9999", unitCost = 1, units = 1 } } });
        refused.FieldError("lines[0].expiryDate").Should().Be("INVENTORY.EXPIRY_DATE_INVALID", refused.Text);
    }

    [Theory] // VR-04-020
    [InlineData("multipart/form-data")]
    [InlineData("multipart/form-data; boundary=x")]
    public async Task A_broken_upload_is_refused(string type)
    {
        using var content = new ByteArrayContent(Encoding.ASCII.GetBytes("--x\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.csv\"\r\n\r\ncode"));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        var refused = await SendAsync($"{Branch}/inventory/opening-balances/import", content);
        (refused.Status, refused.Code).Should().Be((400, "INVENTORY.IMPORT_FILE_INVALID"));
    }

    [Fact]
    public async Task A_body_that_is_no_json_has_a_code()
    {
        var refused = await SendAsync("/api/v1/suppliers", new StringContent("nameEn=x", Encoding.UTF8, "text/plain"));
        (refused.Status, refused.Code).Should().Be((415, "COMMON.UNSUPPORTED_MEDIA_TYPE"));
    }

    [Fact] // FR-01-026: a line break in the name would make every invitation undeliverable, because it is in the subject
    public async Task A_name_with_a_line_break_is_refused()
    {
        var current = await pharmacy.Owner.GetAsync("/api/v1/organization");
        var refused = await pharmacy.Owner.PutAsync("/api/v1/organization", current.UpdateRequest(new { nameAr = "صيدلية\nالنور" }), current.ETag);
        refused.Status.Should().Be(400, refused.Text);
    }

    [Fact] // SECURITY-ARCHITECTURE §9: the address of a request may contain the name or telephone number of a patient
    public void Addresses_of_requests_are_not_logged()
    {
        var logs = host.Services.GetRequiredService<ILoggerFactory>();
        logs.CreateLogger("Microsoft.AspNetCore.Hosting.Diagnostics").IsEnabled(LogLevel.Information).Should().BeFalse();
        logs.CreateLogger("Microsoft.AspNetCore.Hosting.Diagnostics").IsEnabled(LogLevel.Warning).Should().BeTrue();
        logs.CreateLogger("Pharmacy.Anything").IsEnabled(LogLevel.Information).Should().BeTrue();
    }

    [Fact] // SPEC-04 §17, US-04-10: imports and exports 10 times per user and hour
    public async Task Files_are_limited_to_ten_an_hour_for_each_user()
    {
        await using var factory = pharmacy.Factory.WithWebHostBuilder(b => b.UseSetting("RateLimits:FilesPerUserPerHour", "10"));
        using var client = factory.CreateClient();
        var token = factory.Services.GetRequiredService<Pharmacy.Modules.Identity.Infrastructure.TokenService>();
        async Task<HttpResponseMessage> ImportAsync(Guid user, string list)
        {
            var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u AND revoked_at IS NULL LIMIT 1", ("u", user));
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Branch}/inventory/{list}/import") { Content = new StringContent("x") };
            request.Headers.Authorization = new("Bearer", token.CreateAccessToken(user, pharmacy.OrganizationId, session));
            return await client.SendAsync(request);
        }

        for (var i = 0; i < 10; i++)
        {
            ((int)(await ImportAsync(pharmacy.OwnerId, "opening-balances")).StatusCode).Should().Be(400);
        }

        var refused = await ImportAsync(pharmacy.OwnerId, "opening-balances");
        ((int)refused.StatusCode).Should().Be(429);
        refused.Headers.RetryAfter!.Delta!.Value.TotalMinutes.Should().BeInRange(50, 60);
        (await TestUser.ReadAsync(refused)).Code.Should().Be("COMMON.RATE_LIMITED");
        ((int)(await ImportAsync(pharmacy.OwnerId, "reorder-settings")).StatusCode).Should().Be(400, "each kind of file has its own limit");
        ((int)(await ImportAsync((await pharmacy.UserAsync("MANAGER")).Id, "opening-balances")).StatusCode).Should().Be(400, "and each user");
    }
}
