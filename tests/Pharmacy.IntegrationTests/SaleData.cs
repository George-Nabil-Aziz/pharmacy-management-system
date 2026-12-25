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

    /// <summary>Moves a sale and its cash to another day. Both are immutable, so this works around the triggers.</summary>
    public static Task OnBusinessDateAsync(this TestPharmacy pharmacy, Guid sale, int days) => pharmacy.ExecuteAsync("""
        ALTER TABLE sales.sales DISABLE TRIGGER sales_immutable;
        UPDATE sales.sales SET business_date = business_date + @days WHERE id = @id;
        ALTER TABLE sales.sales ENABLE TRIGGER sales_immutable;
        ALTER TABLE sales.cash_movements DISABLE TRIGGER cash_movements_no_update_delete;
        UPDATE sales.cash_movements SET business_date = business_date + @days WHERE source_document_id = @id;
        ALTER TABLE sales.cash_movements ENABLE TRIGGER cash_movements_no_update_delete;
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

    public static string ReturnUrl(this TestPharmacy pharmacy, string path = "") => $"/api/v1/branches/{pharmacy.BranchId}/sales-returns{path}";

    /// <summary>A line of a sale to return; <paramref name="line"/> is its position in the sale.</summary>
    public static object Back(this ApiResponse sale, int quantityBaseUnits, int line = 0, Guid? allocationId = null, string? disposition = null)
        => new { saleLineId = sale["lines"][line].GetProperty("id").GetGuid(), quantityBaseUnits, allocationId, disposition };

    public static object CardRefund(decimal amount, string? terminalReference = "REFUND01") => new { method = "Card", amount, terminalReference };

    public static object CashRefund(decimal amount) => new { method = "Cash", amount };

    /// <summary>Returns lines of a sale with the default refund, paid out of this drawer, unless something else is given.</summary>
    public static Task<ApiResponse> ReturnAsync(this CashDrawer drawer, Guid sale, object[] lines, object[]? refunds = null, string? key = null, string? reason = "Customer changed mind",
        string? overrideReason = null, Guid? approvalOverrideId = null, Guid? refundMethodOverrideId = null, TestUser? by = null)
        => (by ?? drawer.User).PostAsync(drawer.User.Pharmacy.ReturnUrl(), new { saleId = sale, cashSessionId = drawer.Id, lines, reason, refunds, overrideReason, approvalOverrideId, refundMethodOverrideId }, key: key ?? CashDrawer.NewKey());

    /// <summary>Approves a return and pays it out of the approver's drawer.</summary>
    public static Task<ApiResponse> ApproveAsync(this CashDrawer drawer, Guid returnId, object[]? refunds = null, string? key = null, TestUser? by = null)
        => (by ?? drawer.User).PostAsync(drawer.User.Pharmacy.ReturnUrl($"/{returnId}/approve"), new { cashSessionId = drawer.Id, refunds }, key: key ?? CashDrawer.NewKey());

    public static Task<ApiResponse> RejectAsync(this TestUser user, Guid returnId, string? reason = "Medicine opened, not returnable")
        => user.PostAsync(user.Pharmacy.ReturnUrl($"/{returnId}/reject"), new { reason }, key: CashDrawer.NewKey());

    public static Task<ApiResponse> VoidAsync(this TestUser user, Guid sale, string reason = "Wrong customer cart scanned")
        => user.PostAsync(user.Pharmacy.Url($"/{sale}/void"), new { reason }, key: CashDrawer.NewKey());

    public static Task<ApiResponse> InspectAsync(this TestUser user, ApiResponse done, string disposition, int line = 0, string? note = null, string? key = null)
        => user.PostAsync(user.Pharmacy.ReturnUrl($"/{done.Id}/lines/{done["lines"][line].GetProperty("id").GetGuid()}/disposition"), new { disposition, note }, key: key ?? CashDrawer.NewKey());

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
                (SELECT 'returned quantities ' || string_agg(a.id::text, ',') FROM sales.sale_line_allocations a
                    WHERE a.returned_quantity_base_units <> (SELECT COALESCE(sum(n.quantity_base_units), 0) FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id WHERE n.sale_line_allocation_id = a.id AND t.status <> 'Rejected')
                       OR a.restocked_quantity_base_units <> (SELECT COALESCE(sum(m.quantity_delta), 0) FROM inventory.stock_movements m JOIN sales.sales_return_lines n ON n.id = m.source_line_id AND n.sales_return_id = m.source_document_id
                            WHERE n.sale_line_allocation_id = a.id AND n.disposition = 'Restocked' AND m.type = 'SalesReturn' AND m.batch_id = a.batch_id AND m.unit_cost = a.unit_cost)),
                (SELECT 'returned lines ' || string_agg(l.id::text, ',') FROM sales.sale_lines l WHERE l.returned_quantity_base_units <> (SELECT sum(a.returned_quantity_base_units) FROM sales.sale_line_allocations a WHERE a.sale_line_id = l.id)
                    OR (SELECT COALESCE(sum(n.refund_amount), 0) FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id WHERE n.sale_line_id = l.id AND t.status <> 'Rejected') NOT BETWEEN 0 AND l.total_amount),
                (SELECT 'restocks without a line ' || count(*) FROM inventory.stock_movements m WHERE m.type = 'SalesReturn' AND m.source_line_id IS NOT NULL
                    AND NOT EXISTS (SELECT 1 FROM sales.sales_return_lines n WHERE n.id = m.source_line_id AND n.disposition = 'Restocked') HAVING count(*) > 0),
                (SELECT 'refunds ' || string_agg(t.id::text, ',') FROM sales.sales_returns t
                    WHERE t.refund_total <> (SELECT sum(n.refund_amount) FROM sales.sales_return_lines n WHERE n.sales_return_id = t.id)
                       OR CASE t.status WHEN 'Completed' THEN t.refund_total ELSE 0 END <> (SELECT COALESCE(sum(f.amount), 0) FROM sales.refunds f WHERE f.sales_return_id = t.id)
                       OR (SELECT COALESCE(sum(f.amount), 0) FROM sales.refunds f WHERE f.sales_return_id = t.id AND f.method = 'Cash')
                       <> (SELECT COALESCE(-sum(c.amount), 0) FROM sales.cash_movements c WHERE c.source_document_id = t.id AND c.type = 'RefundCash' AND c.cash_session_id = t.cash_session_id AND c.business_date = t.business_date)),
                (SELECT 'status ' || string_agg(s.id::text, ',') FROM sales.sales s CROSS JOIN LATERAL (
                        SELECT COALESCE(sum(n.quantity_base_units), 0) AS returned FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id WHERE t.sale_id = s.id AND t.status = 'Completed') r
                    WHERE s.status <> CASE WHEN s.status = 'Voided' AND r.returned = 0 THEN 'Voided' WHEN r.returned = 0 THEN 'Completed'
                        WHEN r.returned = (SELECT sum(l.quantity_base_units) FROM sales.sale_lines l WHERE l.sale_id = s.id) THEN 'Returned' ELSE 'PartiallyReturned' END),
                (SELECT 'return numbers ' || count(*) FROM sales.sales_returns WHERE status = 'Completed' HAVING count(*) <> COALESCE((SELECT sum(last_value) FROM org.document_sequences WHERE doc_type = 'RET'), 0)),
                (SELECT 'invoice numbers ' || count(*) FROM sales.sales HAVING count(*) <> COALESCE((SELECT sum(last_value) FROM org.document_sequences WHERE doc_type = 'INV'), 0)))
            """);
        wrong.Should().BeEmpty();
    }
}
