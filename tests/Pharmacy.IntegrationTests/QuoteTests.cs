using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>The price of a cart, discount limits and manager overrides (US-06-04 to US-06-07). The tests of a class run one after the other.</summary>
public sealed class QuoteTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private string Url => $"/api/v1/branches/{pharmacy.BranchId}/pos/quote";

    public Task InitializeAsync() => SetPricesIncludeTaxAsync(false);

    public Task DisposeAsync() => Task.CompletedTask;

    private static object Line(Guid medicineId, int quantity = 1, string unit = "Pack", object? discount = null) => new { medicineId, unit, quantity, discount };

    private static object Percent(decimal value) => new { type = "Percent", value };

    private static object Amount(decimal value) => new { type = "Amount", value };

    private async Task<Guid> MedicineAsync(decimal packPrice, int packSize = 10, Guid? taxCategoryId = null)
        => (await pharmacy.MedicineAsync(new { packSize, price = new { packPrice }, taxCategoryId })).Id;

    private async Task<Guid> TaxAsync(decimal ratePercent)
        => (await pharmacy.Owner.PostAsync("/api/v1/catalog/tax-categories", new { code = $"T{Guid.NewGuid():N}"[..10].ToUpperInvariant(), nameEn = Unique("Tax"), ratePercent })).Id;

    private async Task SetPricesIncludeTaxAsync(bool value)
    {
        const string settings = "/api/v1/settings/organization";
        var etag = (await pharmacy.Owner.GetAsync(settings)).ETag;
        var saved = await pharmacy.Owner.PatchAsync(settings, new { values = new Dictionary<string, bool> { ["PricesIncludeTax"] = value } }, etag);
        saved.Status.Should().Be(200, saved.Text);
    }

    private static decimal[] Column(ApiResponse quote, string name) => [.. quote["lines"].EnumerateArray().Select(l => l.GetProperty(name).GetDecimal())];

    /// <summary>The override a manager grants for this cart and percentage, as the POS requests it.</summary>
    private async Task<Guid> GrantAsync(TestUser cashier, TestUser approver, Guid cartId, decimal percent)
    {
        var granted = await cashier.PostAsync($"/api/v1/branches/{pharmacy.BranchId}/auth/override", new
        {
            overriderEmail = approver.Email, password = TestPharmacy.Password, permission = "sales.discounts.override", contextType = "DiscountAboveLimit",
            contextHash = DiscountOverrideContext.Hash(cartId, percent), reason = "Loyal customer",
        });
        granted.Status.Should().Be(200, granted.Text);
        return granted["managerOverrideId"].GetGuid();
    }

    [Fact] // US-06-04-AC3, US-06-05-AC1, US-06-07-AC2 (quote), TS-06-020: the worked example of SPEC-06 §7.2
    public async Task The_worked_example_is_quoted_and_nothing_is_stored()
    {
        var (cashier, manager, cartId) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Manager), Guid.CreateVersion7());
        var (exempt, taxed) = (await TaxAsync(0), await TaxAsync(14));
        var (a, b, c) = (await MedicineAsync(85.5m, 10, exempt), await MedicineAsync(120, 20, taxed), await MedicineAsync(12.345m, 10, taxed));
        var lines = new[] { Line(a, 2, discount: Percent(10)), Line(b, 7, "BaseUnit"), Line(c, 5) };

        var first = await cashier.PostAsync(Url, new { cartId, lines, invoiceDiscount = Amount(10) });

        first.Status.Should().Be(200, first.Text);
        Column(first, "unitPrice").Should().Equal(85.5m, 6m, 12.345m);
        Column(first, "quantityBaseUnits").Should().Equal(20, 7, 50);
        Column(first, "grossAmount").Should().Equal(171m, 42m, 61.73m);
        Column(first, "invoiceDiscountShare").Should().Equal(5.97m, 1.63m, 2.40m);
        Column(first, "taxAmount").Should().Equal(0m, 5.65m, 8.31m);
        first["taxAmount"].GetDecimal().Should().Be(13.96m);
        first["totalAmount"].GetDecimal().Should().Be(261.59m);

        // What the quote asks for is what the POS sends to the manager.
        var required = first["requiredOverride"];
        required.GetProperty("approvedDiscountPercent").GetDecimal().Should().Be(10);
        required.GetProperty("contextHash").GetString().Should().Be(DiscountOverrideContext.Hash(cartId, 10));
        var overrideId = await GrantAsync(cashier, manager, cartId, 10);

        for (var i = 0; i < 2; i++)
        {
            var approved = await cashier.PostAsync(Url, new { cartId, lines, invoiceDiscount = Amount(10), overrideId, approvedDiscountPercent = 10 });
            approved["requiredOverride"].ValueKind.Should().Be(JsonValueKind.Null, approved.Text);
            approved["warnings"].GetArrayLength().Should().Be(0, "a quote does not use up the override");
        }

        (await pharmacy.ScalarAsync<bool>("SELECT consumed_at IS NULL FROM identity.manager_overrides WHERE id = @id", ("id", overrideId))).Should().BeTrue();
        (await pharmacy.AuditCountAsync("IDENTITY.OVERRIDE_CONSUMED", overrideId)).Should().Be(0);
    }

    [Fact] // US-06-04-AC1, AC2, TS-06-018, TS-06-019
    public async Task The_branch_price_wins_and_a_base_unit_price_has_4_decimals()
    {
        var medicine = await pharmacy.MedicineAsync(new { packSize = 10, price = new { packPrice = 90 } });
        (await pharmacy.Owner.PutAsync($"/api/v1/branches/{pharmacy.BranchId}/catalog/medicines/{medicine.Id}/price", new { packPrice = 85.5, reason = "test" }, medicine.ETag)).Status.Should().Be(200);
        var thirds = await MedicineAsync(10, 3);

        Column(await pharmacy.Owner.PostAsync(Url, new { lines = new[] { Line(medicine.Id), Line(thirds, 2, "BaseUnit") } }), "unitPrice").Should().Equal(85.5m, 3.3333m);
        Column(await pharmacy.Owner.PostAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/pos/quote", new { lines = new[] { Line(medicine.Id) } }), "unitPrice").Should().Equal(90m);
    }

    [Fact] // US-06-05-AC2 and the quote part of AC3
    public async Task Tax_follows_the_setting_and_the_current_rate()
    {
        var tax = await TaxAsync(14);
        var line = Line(await MedicineAsync(40.37m, taxCategoryId: tax));

        (await pharmacy.Owner.PostAsync(Url, new { lines = new[] { line } }))["totalAmount"].GetDecimal().Should().Be(46.02m);

        await SetPricesIncludeTaxAsync(true);
        var inclusive = await pharmacy.Owner.PostAsync(Url, new { lines = new[] { line } });
        (inclusive["totalAmount"].GetDecimal(), inclusive["taxAmount"].GetDecimal(), inclusive["netAmount"].GetDecimal()).Should().Be((40.37m, 4.96m, 35.41m));

        await pharmacy.ExecuteAsync("UPDATE catalog.tax_categories SET rate_percent = 10 WHERE id = @t", ("t", tax));
        (await pharmacy.Owner.PostAsync(Url, new { lines = new[] { line } }))["taxAmount"].GetDecimal().Should().Be(3.67m);
    }

    [Fact] // US-06-04 error scenarios, VR-06-004 to VR-06-006
    public async Task Lines_that_cannot_be_sold_are_all_named()
    {
        var good = await MedicineAsync(10);
        var inactive = await MedicineAsync(10);
        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @m", ("m", inactive));
        var whole = (await pharmacy.MedicineAsync(new { allowSplitPack = false })).Id;

        var refused = await pharmacy.Owner.PostAsync(Url, new { lines = new[] { Line(good), Line(inactive), Line(Guid.NewGuid()), Line(whole, 1, "BaseUnit"), Line(good, 0), Line(good, 10_000) } });

        refused.Status.Should().Be(422);
        refused.Code.Should().Be("SALES.MEDICINE_NOT_SELLABLE");
        refused["errors"].EnumerateObject().Select(e => (e.Name, e.Value[0].GetString())).Should().Equal(
            ("lines[1].medicineId", "SALES.MEDICINE_NOT_SELLABLE"), ("lines[2].medicineId", "SALES.MEDICINE_NOT_SELLABLE"), ("lines[3].unit", "SALES.SPLIT_PACK_NOT_ALLOWED"),
            ("lines[4].quantity", "SALES.INVALID_QUANTITY"), ("lines[5].quantity", "SALES.INVALID_QUANTITY"));
        (await pharmacy.Owner.PostAsync(Url, new { lines = Array.Empty<object>() })).Code.Should().Be("SALES.EMPTY_SALE");
    }

    [Fact] // VR-06-003, VR-06-009 to VR-06-011
    public async Task Malformed_carts_are_refused()
    {
        var medicine = await MedicineAsync(10);

        (await QuoteAsync([null], null)).FieldError("lines[0].medicineId").Should().Be("COMMON.REQUIRED");
        (await QuoteAsync([Line(medicine, 1, "Box")], null)).FieldError("lines[0].unit").Should().Be("COMMON.VALUE_INVALID");
        (await QuoteAsync([Line(medicine, discount: new { type = "Gift", value = 1 })], null)).FieldError("lines[0].discount").Should().Be("SALES.DISCOUNT_INVALID");
        (await QuoteAsync([Line(medicine, discount: Percent(100.01m))], null)).FieldError("lines[0].discount").Should().Be("SALES.DISCOUNT_INVALID");
        (await QuoteAsync([Line(medicine)], Amount(10.01m))).FieldError("invoiceDiscount").Should().Be("SALES.DISCOUNT_INVALID");
        (await QuoteAsync([.. Enumerable.Repeat(Line(medicine), 201)], null)).FieldError("lines").Should().Be("COMMON.OUT_OF_RANGE");

        Task<ApiResponse> QuoteAsync(object?[] lines, object? invoiceDiscount) => pharmacy.Owner.PostAsync(Url, new { lines, invoiceDiscount });
    }

    [Fact] // US-06-06-AC3, AC4, AC5
    public async Task The_quote_tells_when_a_discount_needs_a_manager()
    {
        var medicine = await MedicineAsync(200);
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

        (await NeedsManagerAsync(5)).Should().BeFalse();
        (await NeedsManagerAsync(8)).Should().BeTrue();
        await pharmacy.ExecuteAsync("INSERT INTO identity.user_roles (organization_id, user_id, role_id) SELECT organization_id, @u, id FROM identity.roles WHERE system_code = 'PHARMACIST'", ("u", cashier.Id));
        (await NeedsManagerAsync(8)).Should().BeFalse("the higher limit of the two roles applies");

        async Task<bool> NeedsManagerAsync(decimal percent)
        {
            var quote = await cashier.PostAsync(Url, new { lines = new[] { Line(medicine) }, invoiceDiscount = Percent(percent) });
            quote["discountPercent"].GetDecimal().Should().Be(percent);
            return quote["requiredOverride"].ValueKind != JsonValueKind.Null;
        }
    }

    [Fact] // US-06-06-AC6, TS-06-033. Every system role that sells may give discounts, so the reader is called directly.
    public async Task A_discount_needs_its_own_permission()
    {
        var medicine = await MedicineAsync(10);
        var reader = pharmacy.Factory.Services.GetRequiredService<CartReader>();
        var actor = pharmacy.OwnerActor() with { Permissions = new HashSet<string> { "sales.pos.sell" } };

        (await ReadAsync(null, null)).IsSuccess.Should().BeTrue();
        (await ReadAsync(new DiscountInput("Percent", 0), null)).IsSuccess.Should().BeTrue();
        (await ReadAsync(new DiscountInput("Percent", 1), null)).Error!.Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await ReadAsync(null, new DiscountInput("Amount", 1))).Error!.Kind.Should().Be(ErrorKind.Forbidden);

        Task<Result<Cart>> ReadAsync(DiscountInput? line, DiscountInput? invoice)
            => reader.ReadAsync(actor, pharmacy.BranchId, [new CartLineInput(medicine, "Pack", 1, line)], invoice, null, CancellationToken.None);
    }

    [Fact] // US-06-04 edge case, US-06-07-AC3
    public async Task An_unusable_override_is_a_warning_in_the_quote()
    {
        var (cashier, colleague, cartId) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Cashier), Guid.CreateVersion7());
        var lines = new[] { Line(await MedicineAsync(100), discount: Percent(12)) };
        var valid = await GrantAsync(cashier, pharmacy.Owner, cartId, 15);
        var expired = await GrantAsync(cashier, pharmacy.Owner, cartId, 15);
        await pharmacy.ExecuteAsync("UPDATE identity.manager_overrides SET issued_at = now() - interval '1 hour', expires_at = now() - interval '1 minute' WHERE id = @id", ("id", expired));

        (await WarningsAsync(cashier, valid, cartId, 15)).Should().BeEmpty("the approval covers more than the discount");
        foreach (var quote in new[]
        {
            WarningsAsync(cashier, expired, cartId, 15), WarningsAsync(colleague, valid, cartId, 15), WarningsAsync(cashier, valid, Guid.NewGuid(), 15),
            WarningsAsync(cashier, valid, cartId, 20), WarningsAsync(cashier, valid, cartId, 11), WarningsAsync(cashier, valid, null, 15), WarningsAsync(cashier, valid, cartId, null),
        })
        {
            (await quote).Should().Equal("SALES.OVERRIDE_INVALID");
        }

        async Task<string?[]> WarningsAsync(TestUser user, Guid overrideId, Guid? cart, decimal? approvedDiscountPercent)
        {
            var quote = await user.PostAsync(Url, new { cartId = cart, lines, overrideId, approvedDiscountPercent });
            quote.Status.Should().Be(200, quote.Text);
            quote["totalAmount"].GetDecimal().Should().Be(88);
            string?[] warnings = [.. quote["warnings"].EnumerateArray().Select(w => w.GetString())];
            (quote["requiredOverride"].ValueKind == JsonValueKind.Null).Should().Be(warnings.Length == 0);
            return warnings;
        }
    }

    [Fact] // US-06-07-AC2, AC3, AC4, AC6, TS-06-035 to TS-06-037, TS-06-039: what sale completion calls
    public async Task A_sale_uses_the_override_once_within_the_limit_of_the_approver()
    {
        var (cashier, manager, cartId) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Manager), Guid.CreateVersion7());
        var good = await GrantAsync(cashier, manager, cartId, 20);
        var tooHigh = await GrantAsync(cashier, manager, cartId, 25);

        (await ApproveAsync(4, null, null)).Value.Should().BeNull("4% is within the limit of a cashier");
        (await ApproveAsync(10, null, null)).Error!.Code.Should().Be("SALES.DISCOUNT_LIMIT_EXCEEDED");
        (await ApproveAsync(21, tooHigh, 25)).Error!.Code.Should().Be("SALES.OVERRIDE_INVALID", "a manager may approve up to 20%");
        (await ApproveAsync(10, good, 20, saleSucceeds: false)).Value!.ApprovedByUserId.Should().Be(manager.Id);
        (await ApproveAsync(10, good, 20)).Value!.ApprovedByUserId.Should().Be(manager.Id, "the failed sale did not use it up");
        (await ApproveAsync(10, good, 20)).Error!.Code.Should().Be("SALES.OVERRIDE_INVALID");

        async Task<Result<ApprovedOverride?>> ApproveAsync(decimal percent, Guid? overrideId, decimal? approved, bool saleSucceeds = true)
        {
            var approvals = pharmacy.Factory.Services.GetRequiredService<DiscountApprovals>();
            var actor = pharmacy.OwnerActor() with { UserId = cashier.Id, Roles = new HashSet<string> { SystemRoles.Cashier } };
            var limits = await approvals.LimitsAsync(actor, CancellationToken.None);
            Result<ApprovedOverride?>? result = null;
            await pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
            {
                result = await approvals.ApproveAsync(s.Transaction!, actor, pharmacy.BranchId, percent, new DiscountOverrideInput(overrideId, cartId, approved), limits, Guid.CreateVersion7(), CancellationToken.None);
                return result.IsSuccess && saleSucceeds ? Result.Success() : Result.Failure(new Error("TEST", "The sale failed.", ErrorKind.Conflict));
            });
            return result!;
        }
    }
}
