using System.Diagnostics;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;
using Xunit.Abstractions;

namespace Pharmacy.IntegrationTests;

/// <summary>Runs alone, after the parallel test classes, so that they do not distort the measured times.</summary>
[CollectionDefinition("Performance", DisableParallelization = true)]
public sealed class PerformanceTests;

/// <summary>Search at 50,000 medicines and 100,000 barcodes (US-03-11-AC3, NFR-03-001, NFR-03-002).</summary>
[Trait("Category", "Performance")]
[Collection("Performance")]
public sealed class CatalogSearchPerformanceTests(TestPharmacy pharmacy, ITestOutputHelper output) : IClassFixture<TestPharmacy>
{
    // Names are two or three of 24 syllables and a number: about 14,000 different words, 40% of the medicines with an Arabic
    // name. The normalized columns equal what the application would write, because the names are already normalized.
    private const string Generate = """
        INSERT INTO catalog.medicine_categories (id, organization_id, name_en, normalized_name_en, level) VALUES (@category, @o, 'Load', 'load', 1);

        WITH syllables AS (
            SELECT ARRAY['pan','vol','aug','cef','mox','ros','ven','dol','tar','zol','lor','ami','bru','fen','gly','met','xan','dex','sol','phe','car','tri','neo','ultra'] AS en,
                   ARRAY['بن','فول','اوج','سيف','موك','روس','فين','دول','تار','زول','لور','امي','برو','فن','جلي','مت','زان','ديك','سول','في','كار','تري','نيو','الترا'] AS ar),
        names AS (
            SELECT gen_random_uuid() AS id, n,
                   en[1 + n % 24] || en[1 + (n / 24) % 24] || en[1 + (n / 576) % 24] || ' ' || (ARRAY['plus','forte','extra','retard','sr'])[1 + n % 5] || ' ' || n % 1000 AS en,
                   CASE WHEN n % 5 < 2 THEN ar[1 + n % 24] || ar[1 + (n / 24) % 24] || ar[1 + (n / 576) % 24] || ' ' || n % 1000 END AS ar,
                   en[1 + (n / 7) % 24] || en[1 + (n / 11) % 24] || 'ine' AS generic
            FROM syllables, generate_series(1, 50000) AS n),
        medicines AS (
            INSERT INTO catalog.medicines (id, organization_id, code, trade_name_en, trade_name_ar, generic_name, normalized_name_en, normalized_name_ar, normalized_generic_name, search_text,
                category_id, dosage_form_id, tax_category_id, pack_size, base_unit_name_en, allow_split_pack)
            SELECT id, @o, 'LOAD-' || n, en, ar, generic, en, ar, generic, ' ' || concat_ws(' | ', en, ar, generic), @category,
                (SELECT id FROM catalog.dosage_forms WHERE organization_id = @o AND code = 'TABLET'), (SELECT id FROM catalog.tax_categories WHERE organization_id = @o AND is_default), 20, 'tablet', true
            FROM names),
        prices AS (INSERT INTO catalog.medicine_prices (organization_id, medicine_id, pack_price) SELECT @o, id, 10 + n % 500 FROM names),
        overrides AS (INSERT INTO catalog.branch_medicine_prices (organization_id, branch_id, medicine_id, pack_price, updated_by) SELECT @o, @b, id, 9999, @u FROM names WHERE n % 10 = 0)
        INSERT INTO catalog.medicine_barcodes (id, organization_id, medicine_id, code, normalized_code, format, is_primary, created_by)
        SELECT gen_random_uuid(), @o, id, 'BC' || n || '-' || k, 'BC' || n || '-' || k, 'Internal', k = 1, @u FROM names, generate_series(1, 2) AS k;
        """;

    [Fact] // TS-03-068
    public async Task Search_answers_within_300_ms_for_95_percent_of_the_queries()
    {
        var watch = Stopwatch.StartNew();
        await pharmacy.ExecuteAsync(Generate, ("o", pharmacy.OrganizationId), ("b", pharmacy.BranchId), ("u", pharmacy.OwnerId), ("category", Guid.CreateVersion7()));
        await pharmacy.ExecuteAsync("VACUUM ANALYZE"); // what autovacuum does soon after a large import
        output.WriteLine($"Generated in {watch.ElapsedMilliseconds} ms");

        // The words a cashier types: beginnings of two and more letters, full names, typing errors, generic names, Arabic, codes and barcodes.
        string[] queries =
        [
            "pa", "vo", "ul", "pan", "voltar", "augmox", "cefdol 1", "panvolaug plus", "panvolaug plus 1", "forte", "extra", "pluss", "voltarr", "agumox", "glymetine", "metine",
            "بن", "فو", "بنفول", "اوجسيف", "بِنفول", "أوجمك", "الترا", "برومت 12", "LOAD-777", "BC4242-1", "retard", "sr", "neoultra", "zzzz",
        ];
        var actor = new Actor(pharmacy.OwnerId, pharmacy.OrganizationId, Guid.NewGuid(), "Owner", new HashSet<string>(), new HashSet<string>(), true,
            [new ActorBranch(pharmacy.BranchId, "CAI01", "Main", "Africa/Cairo", true)], false) { OrganizationBranchIds = new HashSet<Guid> { pharmacy.BranchId } };
        var search = new MedicineSearch(new Db(pharmacy.ConnectionString));

        var times = new List<(string Query, double Milliseconds)>();
        for (var round = 0; round < 5; round++)
        {
            foreach (var query in queries)
            {
                watch.Restart();
                var result = await search.SearchAsync(actor, query, pharmacy.BranchId, null, false, CancellationToken.None);
                times.Add((query, watch.Elapsed.TotalMilliseconds));
                result.IsSuccess.Should().BeTrue();
            }
        }

        var ordered = times.OrderBy(t => t.Milliseconds).ToList();
        var p95 = ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1].Milliseconds;
        output.WriteLine($"p50 {ordered[ordered.Count / 2].Milliseconds:F0} ms, p95 {p95:F0} ms, slowest: {string.Join(", ", ordered.TakeLast(8).Select(t => $"'{t.Query}' {t.Milliseconds:F0}"))}");
        p95.Should().BeLessThanOrEqualTo(300);

        // The override of the branch is the price of the result (every tenth medicine has one).
        var overridden = await search.SearchAsync(actor, "LOAD-10", pharmacy.BranchId, 1, false, CancellationToken.None);
        overridden.Value![0].Price.PackPrice.Should().Be(9999);
    }
}
