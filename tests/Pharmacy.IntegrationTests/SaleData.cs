using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>Carts, payments and sales through the API.</summary>
internal static class SaleData
{
    public static string Url(this TestPharmacy pharmacy, string path = "") => $"/api/v1/branches/{pharmacy.BranchId}/sales{path}";

    public static object Line(Guid medicineId, int quantity = 1, string unit = "Pack", object? discount = null) => new { medicineId, unit, quantity, discount };

    public static object Percent(decimal value) => new { type = "Percent", value };

    public static object Cash(decimal tenderedAmount) => new { method = "Cash", tenderedAmount };

    public static object Card(decimal amount, string? terminalReference = "A1B2C3D4", string? cardLast4 = null) => new { method = "Card", amount, terminalReference, cardLast4 };

    /// <summary>A cashier with an open drawer.</summary>
    public static async Task<CashDrawer> DrawerAsync(this TestPharmacy pharmacy, string role = SystemRoles.Cashier) => await CashDrawer.OpenAsync(await pharmacy.UserAsync(role));

    /// <summary>A medicine at 10.00 a pack without tax, unless something else is asked for, with one batch.</summary>
    public static async Task<Guid> InStockAsync(this TestPharmacy pharmacy, int onHand, int packSize = 10, decimal packPrice = 10, Guid? taxCategoryId = null, string prescriptionClass = "OTC")
    {
        var medicine = (await pharmacy.MedicineAsync(new { packSize, price = new { packPrice }, taxCategoryId, prescriptionClass })).Id;
        if (onHand > 0) await pharmacy.BatchAsync(medicine, onHand, cost: 0.5m);
        return medicine;
    }

    public static async Task<Guid> TaxAsync(this TestPharmacy pharmacy, decimal ratePercent, string? code = null)
        => (await pharmacy.Owner.PostAsync("/api/v1/catalog/tax-categories", new { code = code ?? $"T{Guid.NewGuid():N}"[..10].ToUpperInvariant(), nameEn = CatalogData.Unique("Tax"), ratePercent })).Id;

    public static async Task PricesIncludeTaxAsync(this TestPharmacy pharmacy, bool value) => await pharmacy.SetAsync("/api/v1/settings/organization", "PricesIncludeTax", value);

    public static async Task SetAsync(this TestPharmacy pharmacy, string settings, string key, object value)
    {
        var saved = await pharmacy.Owner.PatchAsync(settings, new { values = new Dictionary<string, object> { [key] = value } }, (await pharmacy.Owner.GetAsync(settings)).ETag);
        saved.Status.Should().Be(200, saved.Text);
    }

    /// <summary>Sells the lines for exactly this total, paid in cash unless payments are given.</summary>
    public static Task<ApiResponse> SellAsync(this CashDrawer drawer, decimal expectedTotal, object[] lines, object[]? payments = null, string? key = null, TestUser? by = null)
        => (by ?? drawer.User).PostAsync(drawer.User.Pharmacy.Url(), new { cashSessionId = drawer.Id, lines, payments = payments ?? [Cash(expectedTotal)], expectedTotal }, key: key ?? CashDrawer.NewKey());

    public static async Task<ApiResponse> SoldAsync(this CashDrawer drawer, decimal expectedTotal, params object[] lines) => Completed(await drawer.SellAsync(expectedTotal, lines));

    public static ApiResponse Completed(ApiResponse sale)
    {
        sale.Status.Should().Be(201, sale.Text);
        return sale;
    }

    /// <summary>The sale is refused with this answer and leaves no row in any table.</summary>
    public static async Task<ApiResponse> RefusedAsync(this TestPharmacy pharmacy, int status, string code, Func<Task<ApiResponse>> sale)
    {
        var before = await pharmacy.SnapshotAsync();
        var refused = await sale();
        (refused.Status, refused.Code).Should().Be((status, code), refused.Text);
        (await pharmacy.SnapshotAsync()).Should().BeEquivalentTo(before, $"{code} leaves nothing");
        return refused;
    }

    /// <summary>Moves a sale to another day. Completed sales are immutable, so this works around the trigger.</summary>
    public static Task OnBusinessDateAsync(this TestPharmacy pharmacy, Guid sale, int days) => pharmacy.ExecuteAsync("""
        ALTER TABLE sales.sales DISABLE TRIGGER sales_immutable;
        UPDATE sales.sales SET business_date = business_date + @days WHERE id = @id;
        ALTER TABLE sales.sales ENABLE TRIGGER sales_immutable;
        """, ("id", sale), ("days", days));

    /// <summary>The override a manager grants for a <c>requiredOverride</c> of an answer.</summary>
    public static async Task<Guid> GrantAsync(this TestUser user, TestUser approver, JsonElement required)
    {
        var granted = await user.PostAsync($"/api/v1/branches/{user.Pharmacy.BranchId}/auth/override", new
        {
            overriderEmail = approver.Email, password = TestPharmacy.Password, permission = required.GetProperty("permission").GetString(),
            contextType = required.GetProperty("contextType").GetString(), contextHash = required.GetProperty("contextHash").GetString(),
        });
        granted.Status.Should().Be(200, granted.Text);
        return granted["managerOverrideId"].GetGuid();
    }

    /// <summary>The override a manager grants for this cart and percentage, as the POS requests it.</summary>
    public static async Task<Guid> GrantAsync(this TestUser cashier, TestUser approver, Guid cartId, decimal percent, string? reason = "Loyal customer")
    {
        var granted = await cashier.PostAsync($"/api/v1/branches/{cashier.Pharmacy.BranchId}/auth/override", new
        {
            overriderEmail = approver.Email, password = TestPharmacy.Password, permission = "sales.discounts.override", contextType = "DiscountAboveLimit",
            contextHash = DiscountOverrideContext.Hash(cartId, percent), reason,
        });
        granted.Status.Should().Be(200, granted.Text);
        return granted["managerOverrideId"].GetGuid();
    }

    public static int Number(this ApiResponse sale) => int.Parse(sale["invoiceNumber"].GetString()!.Split('-')[^1], System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>INV-04 and what else must hold for every sale: batches, stock movements, payments and drawer agree with the lines.</summary>
    public static async Task AssertSalesAsync(this TestPharmacy pharmacy)
    {
        var wrong = await pharmacy.ScalarAsync<string>("""
            SELECT concat_ws('; ',
                (SELECT 'allocations ' || string_agg(l.id::text, ',') FROM sales.sale_lines l
                    WHERE l.quantity_base_units <> (SELECT COALESCE(sum(a.quantity_base_units), 0) FROM sales.sale_line_allocations a WHERE a.sale_line_id = l.id)),
                (SELECT 'movements ' || string_agg(a.id::text, ',') FROM sales.sale_line_allocations a JOIN sales.sale_lines l ON l.id = a.sale_line_id
                    WHERE 1 <> (SELECT count(*) FROM inventory.stock_movements m WHERE m.source_document_id = l.sale_id AND m.source_line_id = l.id AND m.batch_id = a.batch_id
                        AND m.type = 'Sale' AND m.quantity_delta = -a.quantity_base_units AND m.unit_cost = a.unit_cost)),
                (SELECT 'voids ' || string_agg(s.id::text, ',') FROM sales.sales s
                    WHERE (SELECT COALESCE(sum(m.quantity_delta), 0) FROM inventory.stock_movements m WHERE m.source_document_id = s.id AND m.type = 'SaleVoid')
                       <> CASE s.status WHEN 'Voided' THEN (SELECT sum(l.quantity_base_units) FROM sales.sale_lines l WHERE l.sale_id = s.id) ELSE 0 END),
                (SELECT 'movements without a sale ' || count(*) FROM inventory.stock_movements m WHERE m.type = 'Sale' AND NOT EXISTS (SELECT 1 FROM sales.sales s WHERE s.id = m.source_document_id) HAVING count(*) > 0),
                (SELECT 'totals ' || string_agg(s.id::text, ',') FROM sales.sales s
                    WHERE s.total_amount <> (SELECT sum(l.total_amount) FROM sales.sale_lines l WHERE l.sale_id = s.id) OR CASE s.status WHEN 'Voided' THEN 0 ELSE s.total_amount END <> (SELECT COALESCE(sum(p.amount), 0) FROM sales.payments p WHERE p.sale_id = s.id)),
                (SELECT 'drawer ' || string_agg(s.id::text, ',') FROM sales.sales s
                    WHERE (SELECT COALESCE(sum(p.amount), 0) FROM sales.payments p WHERE p.sale_id = s.id AND p.method = 'Cash')
                       <> (SELECT COALESCE(sum(c.amount), 0) FROM sales.cash_movements c WHERE c.source_document_id = s.id AND c.cash_session_id = s.cash_session_id AND c.business_date = s.business_date)),
                (SELECT 'invoice numbers ' || count(*) FROM sales.sales HAVING count(*) <> COALESCE((SELECT sum(last_value) FROM org.document_sequences WHERE doc_type = 'INV'), 0)))
            """);
        wrong.Should().BeEmpty();
    }
}
