using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;
using Xunit.Abstractions;

namespace Pharmacy.IntegrationTests;

/// <summary>NFR-05-004: aging of 1,000 suppliers with 50,000 invoices. NFR-05-003: statement of a supplier with 50,000 entries. Also the nightly check of all of it.</summary>
[Trait("Category", "Performance")]
[Collection("Performance")]
public sealed class SupplierAgingPerformanceTests(TestPharmacy pharmacy, ITestOutputHelper output) : IClassFixture<TestPharmacy>
{
    // Invoices of three years; nine of ten are paid by a payment of their own. The last supplier also has 50,000 debit notes.
    private const string Generate = """
        SET LOCAL session_replication_role = replica;
        INSERT INTO procurement.suppliers (id, organization_id, code, name_en, search_text, created_at, created_by, updated_at, updated_by)
        SELECT gen_random_uuid(), @o, 'P' || n, 'Supplier ' || n, 'x', now(), @u, now(), @u FROM generate_series(1, 1000) AS n;
        CREATE TEMP TABLE made ON COMMIT DROP AS
        SELECT gen_random_uuid() AS invoice, gen_random_uuid() AS payment, s.id AS supplier, n, @today - (n % 1000) AS day, (n % 500 + 1)::numeric(19,2) AS amount, n % 10 <> 0 AS paid
        FROM generate_series(1, 50000) AS n JOIN procurement.suppliers s ON s.code = 'P' || (n % 1000 + 1);
        INSERT INTO procurement.supplier_invoices (id, organization_id, branch_id, supplier_id, status, number, supplier_invoice_number, invoice_date, due_date, supplier_stated_total, subtotal_net, tax_amount, total_amount, paid_amount,
            business_date, posted_at, posted_by, created_at, created_by, updated_at, updated_by)
        SELECT invoice, @o, @b, supplier, CASE WHEN paid THEN 'Paid' ELSE 'Posted' END, 'I' || n, 'I' || n, day, day + 30, amount, amount, 0, amount, CASE WHEN paid THEN amount ELSE 0 END, day, day, @u, day, @u, day, @u FROM made;
        INSERT INTO procurement.supplier_payments (id, organization_id, branch_id, supplier_id, number, payment_date, method, amount, allocated_amount, recorded_at, recorded_by, recorded_by_name)
        SELECT payment, @o, @b, supplier, 'S' || n, day, 'Cash', amount, amount, day, @u, 'Test' FROM made WHERE paid;
        INSERT INTO procurement.supplier_payment_allocations (id, organization_id, supplier_payment_id, supplier_invoice_id, amount, business_date, created_at, created_by)
        SELECT gen_random_uuid(), @o, payment, invoice, amount, day, day, @u FROM made WHERE paid;
        INSERT INTO procurement.supplier_ledger_entries (id, organization_id, branch_id, supplier_id, entry_type, debit, credit, source_document_type, source_document_id, document_number, business_date, occurred_at, user_id)
        SELECT gen_random_uuid(), @o, @b, supplier, 'Invoice', 0, amount, 'SupplierInvoice', invoice, 'I' || n, day, day, @u FROM made
        UNION ALL SELECT gen_random_uuid(), @o, @b, supplier, 'Payment', amount, 0, 'SupplierPayment', payment, 'S' || n, day, day, @u FROM made WHERE paid
        UNION ALL SELECT gen_random_uuid(), @o, @b, s.id, 'DebitNote', 1, 0, 'SupplierReturn', gen_random_uuid(), 'R' || n, @today - n % 1000, now(), @u FROM procurement.suppliers s, generate_series(1, 50000) AS n WHERE s.code = 'P1000';
        """;

    [Fact]
    public async Task Aging_statement_and_check_are_fast_enough()
    {
        var today = (await pharmacy.StockContextAsync()).BusinessDate;
        await pharmacy.ExecuteAsync(Generate, ("o", pharmacy.OrganizationId), ("b", pharmacy.BranchId), ("u", pharmacy.OwnerId), ("today", today));
        await pharmacy.ExecuteAsync("VACUUM ANALYZE");
        var supplier = await pharmacy.ScalarAsync<Guid>("SELECT id FROM procurement.suppliers WHERE code = 'P1000'");
        var (aging, statement) = ($"/api/v1/branches/{pharmacy.BranchId}/supplier-aging", $"/api/v1/suppliers/{supplier}/ledger?limit=100");
        (await pharmacy.Owner.GetAsync(aging))["totalCount"].GetInt32().Should().BeGreaterThan(100); // the first request compiles
        var middle = (await pharmacy.Owner.GetAsync($"{statement}&to={today.AddDays(-300).Iso()}"))["nextCursor"].GetString();

        (await SlowestAsync(aging, $"{aging}?asOf={today.AddDays(-400).Iso()}", $"/api/v1/supplier-aging?asOf={today.AddDays(-5).Iso()}", $"{aging}?format=csv")).Should().BeLessThanOrEqualTo(5000);
        (await SlowestAsync(statement, $"{statement}&branchId={pharmacy.BranchId}&from={today.AddDays(-30).Iso()}", $"{statement}&cursor={middle}")).Should().BeLessThanOrEqualTo(500);

        var watch = Stopwatch.StartNew();
        await ActivatorUtilities.CreateInstance<PayablesCheckJob>(pharmacy.Factory.Services).RunAsync(CancellationToken.None);
        output.WriteLine($"check: {watch.ElapsedMilliseconds} ms");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications WHERE type = 'PAYABLES_DRIFT_DETECTED'")).Should().Be(0);
    }

    /// <summary>The 95th percentile of five rounds.</summary>
    private async Task<long> SlowestAsync(params string[] urls)
    {
        var times = new List<long>();
        foreach (var url in Enumerable.Repeat(urls, 5).SelectMany(u => u))
        {
            var watch = Stopwatch.StartNew();
            (await pharmacy.Owner.GetAsync(url)).Status.Should().Be(200);
            times.Add(watch.ElapsedMilliseconds);
        }

        output.WriteLine($"{urls[0].Split('?')[0]}: {string.Join(", ", times)} ms");
        return times.Order().ElementAt((int)Math.Ceiling(times.Count * 0.95) - 1);
    }
}
