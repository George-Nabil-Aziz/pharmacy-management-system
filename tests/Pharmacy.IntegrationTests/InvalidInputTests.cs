using System.Net.Http.Headers;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Pharmacy.IntegrationTests;

/// <summary>Input that no screen sends but a program can: the answer is a 4xx with a code, never a 500 (API-DESIGN §5).</summary>
public sealed class InvalidInputTests(TestPharmacy pharmacy, TestingFactory host) : IClassFixture<TestPharmacy>, IClassFixture<TestingFactory>
{
    private string Branch => $"/api/v1/branches/{pharmacy.BranchId}";

    private async Task<ApiResponse> SendAsync(string url, HttpContent content)
    {
        using var client = pharmacy.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Authorization = new("Bearer", pharmacy.Owner.Token);
        return await TestUser.ReadAsync(await client.SendAsync(request));
    }

    [Theory] // PostgreSQL stores neither a NUL character nor half of a surrogate pair
    [InlineData("""{"email":"a\u0000@example.eg","password":"x"}""")]
    [InlineData("""{"email":"a\ud800@example.eg","password":"x"}""")]
    public async Task A_sign_in_with_an_impossible_character_is_refused(string body)
        => (await SendAsync("/api/v1/auth/login", new StringContent(body, Encoding.UTF8, "application/json"))).Status.Should().BeOneOf(400, 401);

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
}
