using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.IntegrationTests;

/// <summary>Calls of the reports and reading of their answers.</summary>
internal static class ReportData
{
    /// <summary>Fields of a row of the daily sales report.</summary>
    public static readonly string[] Daily = ["saleCount", "grossSales", "discounts", "salesReturns", "netSales", "netTaxCollected", "voidCount", "voidedAmount", "averageBasket"];

    /// <summary>Fields of a row of the gross profit report.</summary>
    public static readonly string[] Profit = ["netSales", "cogsSold", "cogsRestocked", "cogs", "grossProfit", "grossMarginPct"];

    public static DateOnly Date(string date) => DateOnly.Parse(date, CultureInfo.InvariantCulture);

    /// <summary>Moves the clock of the API, given in UTC. Create users before: their token must be valid now.</summary>
    public static void SetClock(this TestPharmacy pharmacy, string utc)
        => pharmacy.Factory.Clock.Now = DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    public static string ReportUrl(this TestPharmacy pharmacy, string report, Guid? branch = null) => $"/api/v1/branches/{branch ?? pharmacy.BranchId}/reports/{report}";

    public static async Task<ApiResponse> ReportAsync(this TestUser user, string report, Guid? branch = null)
    {
        var answer = await user.GetAsync(user.Pharmacy.ReportUrl(report, branch));
        answer.Status.Should().Be(200, answer.Text);
        return answer;
    }

    /// <summary>Lets the job make all files that were asked for.</summary>
    public static Task RunExportsAsync(this TestPharmacy pharmacy)
        => pharmacy.Factory.Services.GetServices<IBackgroundJob>().OfType<FileExportJob>().Single().RunAsync(CancellationToken.None);

    public static List<JsonElement> Items(this ApiResponse report) => [.. report["items"].EnumerateArray()];

    /// <summary>The numbers in these fields; null where the field is null.</summary>
    public static decimal?[] Numbers(this JsonElement element, params string[] fields)
        => [.. fields.Select(f => element.GetProperty(f)).Select(v => v.ValueKind == JsonValueKind.Null ? (decimal?)null : v.GetDecimal())];

    /// <summary>Received and refunded with this payment method in a row of the daily sales report.</summary>
    public static decimal[] Method(this JsonElement row, string method)
    {
        var payment = row.GetProperty("payments").EnumerateArray().Single(p => p.GetProperty("method").GetString() == method);
        return [payment.GetProperty("received").GetDecimal(), payment.GetProperty("refunded").GetDecimal()];
    }

    /// <summary>The lines of a CSV report, after checking its type and byte order mark.</summary>
    public static async Task<IReadOnlyList<IReadOnlyList<string>>> CsvAsync(this TestUser user, string report, Guid? branch = null)
    {
        using var client = user.Pharmacy.Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, user.Pharmacy.ReportUrl(report, branch));
        request.Headers.Authorization = new("Bearer", user.Token);
        using var response = await client.SendAsync(request);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        ((int)response.StatusCode).Should().Be(200, System.Text.Encoding.UTF8.GetString(bytes));
        response.Content.Headers.ContentType!.ToString().Should().Be("text/csv; charset=utf-8");
        bytes[..3].Should().Equal(0xEF, 0xBB, 0xBF);
        return Csv.Parse(System.Text.Encoding.UTF8.GetString(bytes[3..]))!;
    }
}
