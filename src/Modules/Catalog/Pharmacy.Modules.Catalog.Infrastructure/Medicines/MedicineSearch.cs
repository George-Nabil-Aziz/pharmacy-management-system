using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Catalog.Domain;
using Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

/// <summary>Ranked medicine search for the point of sale and the catalog (US-03-11).</summary>
public sealed class MedicineSearch(Db db) : IMedicineSearch
{
    private const int DefaultLimit = 20;
    private const int MaxLimit = 50;

    private const string ExactMatches = """
        SELECT id FROM catalog.medicines WHERE organization_id = @o AND code = @code
        UNION SELECT medicine_id FROM catalog.medicine_barcodes WHERE organization_id = @o AND normalized_code = @barcode
        """;

    // The first condition uses the index, the second compares the original text.
    private const string WordMatches = """
        UNION SELECT id FROM catalog.medicines
        WHERE organization_id = @o AND search_key LIKE catalog.trigram_key(@word) AND search_text LIKE @word
        """;

    // The % operator accepts a similarity of 0.3 and above, which is the threshold of SPEC-03 §13.2. One SELECT per column,
    // because PostgreSQL reads the whole table for the same conditions joined with OR.
    private const string SimilarMatches = """
        UNION SELECT id FROM catalog.medicines WHERE organization_id = @o AND name_en_key % catalog.trigram_key(@q)
        UNION SELECT id FROM catalog.medicines WHERE organization_id = @o AND name_ar_key % catalog.trigram_key(@q)
        UNION SELECT id FROM catalog.medicines WHERE organization_id = @o AND generic_key % catalog.trigram_key(@q)
        """;

    public async Task<Result<IReadOnlyList<MedicineListItem>>> SearchAsync(Actor actor, string? query, Guid? branchId, int? limit, bool includeInactive, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.Text("q", query, 100, required: true);
        errors.AddIf(limit is < 1 or > MaxLimit, "limit", "COMMON.OUT_OF_RANGE");
        if ((errors.ToError() ?? (branchId is null ? null : BranchScope.Check(actor, branchId.Value))) is { } refused)
        {
            return Result<IReadOnlyList<MedicineListItem>>.Failure(refused);
        }

        var items = await FindAsync(actor.OrganizationId, query!, branchId, limit ?? DefaultLimit, includeInactive, ct);

        // One character is enough for an exact code or barcode only.
        return TextNormalizer.Normalize(query).Length < 2 && items.Count == 0
            ? Result<IReadOnlyList<MedicineListItem>>.Failure(CatalogErrors.SearchQueryTooShort)
            : Result<IReadOnlyList<MedicineListItem>>.Success(items);
    }

    public async Task<IReadOnlyList<Guid>> FindActiveAsync(Guid organizationId, string query, int limit, CancellationToken cancellationToken)
        => [.. (await FindAsync(organizationId, query, null, limit, includeInactive: false, cancellationToken)).Select(m => m.Id)];

    private async Task<List<MedicineListItem>> FindAsync(Guid organizationId, string query, Guid? branchId, int limit, bool includeInactive, CancellationToken ct)
    {
        var q = TextNormalizer.Normalize(query);
        var typed = Barcode.Clean(query);
        var sql = $"""
            WITH matches AS ({ExactMatches}{(q.Length >= 2 ? "\n" + WordMatches : "")}{(q.Length >= 3 ? "\n" + SimilarMatches : "")}),
            ranked AS (
                SELECT m.id, m.trade_name_en,
                    CASE WHEN m.code = @code OR EXISTS (SELECT 1 FROM catalog.medicine_barcodes b WHERE b.organization_id = @o AND b.normalized_code = @barcode AND b.medicine_id = m.id) THEN 1
                         WHEN @q IN (m.normalized_name_en, m.normalized_name_ar) THEN 2
                         WHEN m.normalized_name_en LIKE @prefix OR m.normalized_name_ar LIKE @prefix THEN 3
                         WHEN m.normalized_name_en LIKE @word OR m.normalized_name_ar LIKE @word THEN 4
                         WHEN m.search_text LIKE @word THEN 5
                         ELSE 6 END AS tier,
                    greatest(similarity(m.name_en_key, catalog.trigram_key(@q)), similarity(m.name_ar_key, catalog.trigram_key(@q)), similarity(m.generic_key, catalog.trigram_key(@q))) AS score
                FROM matches JOIN catalog.medicines m ON m.id = matches.id
                WHERE m.organization_id = @o AND (@inactive OR m.status = 'Active')
                ORDER BY tier, score DESC, trade_name_en, id LIMIT @limit)
            SELECT {MedicineListItem.Columns}
            FROM ranked JOIN catalog.medicines m ON m.id = ranked.id
            {MedicineListItem.Joins}
            ORDER BY ranked.tier, ranked.score DESC, ranked.trade_name_en, ranked.id
            """;

        await using var s = await db.OpenAsync(ct);
        return await s.QueryAsync(sql, MedicineListItem.Map,
            ("o", organizationId), ("b", branchId), ("code", typed.ToUpperInvariant()), ("barcode", Barcode.Normalize(typed)), ("q", q),
            ("prefix", LikePattern.Escape(q) + "%"), ("word", $"% {LikePattern.Escape(q)}%"), ("inactive", includeInactive), ("limit", limit));
    }
}
