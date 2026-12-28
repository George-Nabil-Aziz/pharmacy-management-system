using System.Diagnostics;
using FluentAssertions;
using Xunit.Abstractions;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-08-AC1, TS-05-036: receipt list and purchase history with 50,000 receipts.</summary>
[Trait("Category", "Performance")]
[Collection("Performance")]
public sealed class ReceiptListPerformanceTests(TestPharmacy pharmacy, ITestOutputHelper output) : IClassFixture<TestPharmacy>
{
    // 20 medicines, each received 2,500 times. Foreign keys are not checked while generating, which takes most of the time.
    private const string Generate = """
        SET LOCAL session_replication_role = replica;
        INSERT INTO procurement.goods_receipts (id, organization_id, branch_id, supplier_id, status, number, supplier_delivery_date, total_net_amount, business_date, posted_at, posted_by, created_at, created_by, updated_at, updated_by)
        SELECT gen_random_uuid(), @o, @b, @suppliers[1 + n % 2], 'Posted', 'CAI01-RCV-2020-' || lpad(n::text, 6, '0'), d.day, 100, d.day, d.day, @u, d.day, @u, d.day, @u
        FROM generate_series(1, 50000) AS n, LATERAL (SELECT date '2020-01-01' + n / 25 AS day) AS d;
        INSERT INTO procurement.goods_receipt_lines (id, organization_id, goods_receipt_id, line_no, medicine_id, pack_size, batch_number, expiry_date, paid_packs, bonus_packs, unit_cost_per_pack, discount_percent,
            gross_amount, discount_amount, net_amount, received_base_units, effective_unit_cost, batch_id)
        SELECT gen_random_uuid(), @o, r.id, 1, @medicines[1 + right(r.number, 6)::integer % 20], 24, 'B1', '2030-01-01', 1, 0, 100, 0, 100, 0, 100, 24, 4.1667, @batch FROM procurement.goods_receipts r;
        """;

    [Fact]
    public async Task Lists_answer_within_500_ms_for_95_percent_of_the_queries()
    {
        var medicines = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            medicines.Add((await pharmacy.MedicineAsync()).Id);
        }

        var medicine = medicines[0];
        var suppliers = new[] { (await pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = "One" })).Id, (await pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = "Two" })).Id };
        await pharmacy.ExecuteAsync(Generate, ("o", pharmacy.OrganizationId), ("b", pharmacy.BranchId), ("u", pharmacy.OwnerId), ("suppliers", suppliers), ("medicines", medicines.ToArray()), ("batch", await pharmacy.BatchAsync(medicine, 1)));
        await pharmacy.ExecuteAsync("VACUUM ANALYZE");
        var branch = $"/api/v1/branches/{pharmacy.BranchId}";
        string[] urls =
        [
            $"{branch}/goods-receipts", $"{branch}/goods-receipts?status=Posted&supplierId={suppliers[0]}&from=2024-10-01&to=2024-10-31", $"{branch}/goods-receipts?medicineId={medicine}&page=100",
            $"{branch}/goods-receipts?invoicingStatus=NotInvoiced", $"{branch}/suppliers/{suppliers[0]}/uninvoiced-receipt-lines", // US-05-13
            $"{branch}/goods-receipts?number=002500", $"{branch}/purchase-history?medicineId={medicine}", $"{branch}/purchase-history?supplierId={suppliers[1]}&from=2024-01-01&to=2024-12-31",
        ];
        await pharmacy.Owner.GetAsync(urls[0]); // the first request compiles

        var times = new List<(string Url, long Milliseconds)>();
        for (var round = 0; round < 5; round++)
        {
            foreach (var url in urls)
            {
                var watch = Stopwatch.StartNew();
                (await pharmacy.Owner.GetAsync(url)).Status.Should().Be(200);
                times.Add((url, watch.ElapsedMilliseconds));
            }
        }

        var ordered = times.OrderBy(t => t.Milliseconds).ToList();
        output.WriteLine($"slowest: {string.Join(", ", ordered.TakeLast(6))}");
        ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1].Milliseconds.Should().BeLessThanOrEqualTo(500);
    }
}
