using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.IntegrationTests;

/// <summary>Document numbers of real sales, and the read-only view of the counters (US-02-08).</summary>
public sealed class DocumentSequenceTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private sealed class FixedClock(string now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse(now, CultureInfo.InvariantCulture);
    }

    private static string View(Guid branch, string query = "") => $"/api/v1/branches/{branch}/document-sequences{query}";

    /// <summary>Sells one pack in the branch at this moment and returns the invoice number.</summary>
    private async Task<string> SellAsync(string now, Guid branch, Guid medicine)
    {
        await using var host = Pharmacy.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(new FixedClock(now))));
        var none = new HashSet<string>();
        var actor = new Actor(Pharmacy.OwnerId, Pharmacy.OrganizationId, Guid.NewGuid(), "Omar Owner", new HashSet<string> { SystemRoles.Owner }, none, true,
            [new(Pharmacy.BranchId, "CAI01", "Main", "Africa/Cairo", true), new(Pharmacy.OtherBranchId, "ALX02", "Alexandria", "Africa/Cairo", false)], false, "test");
        IdempotentRequest Once() => new(actor.OrganizationId, actor.UserId, Guid.NewGuid(), "test", [1]);

        var sessions = host.Services.GetRequiredService<CashSessionService>();
        var current = await sessions.CurrentAsync(actor, branch, default);
        var session = current.IsSuccess ? current.Value! : (await sessions.OpenAsync(actor, branch, new OpenCashSessionInput(0), Once(), default)).Value!;
        var sold = await host.Services.GetRequiredService<SaleCompletion>().CompleteAsync(actor, branch, new CompleteSaleInput(session.Id,
            [new CartLineInput(medicine, "Pack", 1, null)], null, null, null, null, null, [new Payment(PaymentRules.Cash, null, 10, null, null)], 10), Once(), default);
        sold.Error.Should().BeNull();
        return sold.Value!.InvoiceNumber;
    }

    [Fact] // US-02-08-AC1, US-02-08-AC4, US-02-08-AC5, US-02-08-AC7, TS-02-042, TS-02-045, TS-02-046
    public async Task Numbers_run_per_branch_and_per_business_year_and_can_be_seen()
    {
        var medicine = await Pharmacy.InStockAsync(100);
        await Pharmacy.BatchAsync(medicine, 100, branch: Pharmacy.OtherBranchId, expiry: new DateOnly(2030, 1, 1));
        await Pharmacy.BatchAsync(medicine, 100, expiry: new DateOnly(2030, 1, 1));

        // Cairo is two hours ahead of UTC in winter: the year changes at 22:00 UTC.
        (await SellAsync("2026-12-31T21:59:58Z", Pharmacy.BranchId, medicine)).Should().Be("CAI01-INV-2026-000001");
        (await SellAsync("2026-12-31T21:59:59Z", Pharmacy.BranchId, medicine)).Should().Be("CAI01-INV-2026-000002");
        (await SellAsync("2026-12-31T21:59:59Z", Pharmacy.OtherBranchId, medicine)).Should().Be("ALX02-INV-2026-000001");
        (await SellAsync("2026-12-31T22:00:01Z", Pharmacy.BranchId, medicine)).Should().Be("CAI01-INV-2027-000001");

        var manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        async Task<(int Value, string? Last)> InvoicesAsync(TestUser user, Guid branch, int year)
        {
            var view = await user.GetAsync(View(branch, $"?year={year}"));
            view.Status.Should().Be(200, view.Text);
            var row = view.Body.EnumerateArray().Single(s => s.GetProperty("documentType").GetString() == "SalesInvoice");
            return (row.GetProperty("currentValue").GetInt32(), row.GetProperty("lastNumber").GetString());
        }

        (await InvoicesAsync(manager, Pharmacy.BranchId, 2026)).Should().Be((2, "CAI01-INV-2026-000002"));
        (await InvoicesAsync(manager, Pharmacy.BranchId, 2027)).Should().Be((1, "CAI01-INV-2027-000001"));
        (await InvoicesAsync(manager, Pharmacy.BranchId, 2020)).Should().Be((0, null));
        (await InvoicesAsync(Pharmacy.Owner, Pharmacy.OtherBranchId, 2026)).Should().Be((1, "ALX02-INV-2026-000001"));
    }

    [Fact] // US-02-08-AC5
    public async Task The_view_lists_every_type_and_cannot_be_written()
    {
        var view = await Pharmacy.Owner.GetAsync(View(Pharmacy.BranchId));

        view.Body.EnumerateArray().Select(s => s.GetProperty("prefix").GetString()).Should().Contain(["INV", "RET", "RCV", "PO", "SINV", "SRT", "SPY", "TRF", "ADJ"]);
        view.Body.EnumerateArray().Should().OnlyContain(s => s.GetProperty("year").GetInt32() >= 2026);
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            var refused = await Pharmacy.Owner.SendAsync(method, View(Pharmacy.BranchId), new { currentValue = 0 });
            refused.Status.Should().Be(405, method.Method);
            refused.Code.Should().Be("COMMON.METHOD_NOT_ALLOWED");
        }

        (await Pharmacy.Owner.GetAsync(View(Pharmacy.BranchId, "?year=26"))).Code.Should().Be("COMMON.VALIDATION_FAILED");
    }

    [Fact] // US-02-08-AC6
    public async Task A_cashier_and_a_manager_of_another_branch_are_refused()
    {
        (await (await Pharmacy.UserAsync(SystemRoles.Cashier)).GetAsync(View(Pharmacy.BranchId))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await (await Pharmacy.UserAsync(SystemRoles.Manager)).GetAsync(View(Pharmacy.OtherBranchId))).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
    }
}
