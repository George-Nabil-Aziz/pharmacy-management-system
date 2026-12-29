using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

public sealed record BarcodeInput(string? Code, string? Format);

public sealed record MedicineBarcode(Guid Id, string Code, string NormalizedCode, string Format, string Source, bool IsPrimary);

/// <summary>Barcodes of a medicine and lookup by barcode (US-03-06). Changes lock the medicine, so its primary barcode stays single.</summary>
public sealed class BarcodeService(Db db, ISettingsReader settings)
{
    /// <summary>The medicine with this barcode, also when it is inactive (its status tells).</summary>
    public async Task<Result<MedicineDetail>> FindMedicineAsync(Actor actor, string code, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await FindMedicineIdAsync(s, actor.OrganizationId, code) is { } id && await MedicineReader.FindAsync(s, actor, id) is { } medicine
            ? Result<MedicineDetail>.Success(medicine)
            : Result<MedicineDetail>.Failure(CatalogErrors.BarcodeNotFound);
    }

    public async Task<Result<MedicineBarcode>> AddAsync(Actor actor, Guid medicineId, BarcodeInput input, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.Barcode(input);
        return errors.ToError() is { } invalid
            ? Result<MedicineBarcode>.Failure(invalid)
            : await AddAsync(actor, medicineId, (s, isPrimary) => InsertAsync(s, actor, medicineId, input, isPrimary), ct);
    }

    /// <summary>Gives the medicine the next free barcode of the pharmacy itself (US-03-17).</summary>
    public async Task<Result<MedicineBarcode>> GenerateAsync(Actor actor, Guid medicineId, CancellationToken ct)
    {
        var prefix = await settings.GetAsync(PharmacySettings.InternalBarcodePrefix, actor.OrganizationId, null, ct);
        return prefix is < Barcode.MinPrefix or > Barcode.MaxPrefix
            ? Result<MedicineBarcode>.Failure(Errors.Validation((PharmacySettings.InternalBarcodePrefix.Key, "COMMON.OUT_OF_RANGE")))
            : await AddAsync(actor, medicineId, (s, isPrimary) => InsertGeneratedAsync(s, actor, medicineId, prefix, isPrimary), ct);
    }

    private Task<Result<MedicineBarcode>> AddAsync(Actor actor, Guid medicineId, Func<DbSession, bool, Task<Result<MedicineBarcode>>> insert, CancellationToken ct)
        => db.WriteAsync(async s =>
        {
            if (await MedicineReader.FindAsync(s, actor, medicineId, forUpdate: true) is not { } medicine)
            {
                return Result<MedicineBarcode>.Failure(CatalogErrors.MedicineNotFound);
            }

            if (medicine.Barcodes.Count >= Barcode.MaxPerMedicine)
            {
                return Result<MedicineBarcode>.Failure(CatalogErrors.BarcodeLimitExceeded);
            }

            var added = await insert(s, medicine.Barcodes.Count == 0);
            if (added.IsSuccess)
            {
                await s.AuditAsync(actor, "CATALOG.BARCODE_ADDED", "Medicine", medicineId, after: added.Value);
            }

            return added;
        }, ct);

    private static async Task<Result<MedicineBarcode>> InsertGeneratedAsync(DbSession s, Actor actor, Guid medicineId, int prefix, bool isPrimary)
    {
        while (true)
        {
            var number = await s.ScalarAsync<long?>("""
                INSERT INTO catalog.internal_barcode_counters AS c (organization_id, last_value) VALUES (@o, 1)
                ON CONFLICT (organization_id) DO UPDATE SET last_value = c.last_value + 1 WHERE c.last_value < @max RETURNING last_value
                """, ("o", actor.OrganizationId), ("max", Barcode.MaxNumber));
            if (number is null)
            {
                return Result<MedicineBarcode>.Failure(CatalogErrors.BarcodeSequenceExhausted);
            }

            // Somebody may have typed or imported this code before; then the next number is tried.
            var added = await InsertAsync(s, actor, medicineId, new BarcodeInput(Barcode.Generated(prefix, number.Value), Barcode.Internal), isPrimary, "Generated");
            if (added.IsSuccess || added.Error!.Code != CatalogErrors.BarcodeDuplicate.Code)
            {
                return added;
            }
        }
    }

    /// <summary>When the primary barcode is removed, the oldest remaining one takes its place.</summary>
    public async Task<Result> RemoveAsync(Actor actor, Guid medicineId, Guid barcodeId, CancellationToken ct)
        => await ChangeAsync(actor, medicineId, barcodeId, "CATALOG.BARCODE_REMOVED", """
            DELETE FROM catalog.medicine_barcodes WHERE organization_id = @o AND id = @id;
            UPDATE catalog.medicine_barcodes SET is_primary = true
            WHERE id = (SELECT id FROM catalog.medicine_barcodes WHERE organization_id = @o AND medicine_id = @m ORDER BY is_primary DESC, created_at, id LIMIT 1) AND NOT is_primary;
            """, ct);

    public Task<Result<MedicineDetail>> SetPrimaryAsync(Actor actor, Guid medicineId, Guid barcodeId, CancellationToken ct)
        => ChangeAsync(actor, medicineId, barcodeId, "CATALOG.BARCODE_PRIMARY_CHANGED", """
            UPDATE catalog.medicine_barcodes SET is_primary = false WHERE organization_id = @o AND medicine_id = @m AND is_primary;
            UPDATE catalog.medicine_barcodes SET is_primary = true WHERE organization_id = @o AND id = @id;
            """, ct);

    /// <summary>Id of the medicine with this scanned or typed code.</summary>
    internal static Task<Guid?> FindMedicineIdAsync(DbSession s, Guid organizationId, string code)
        => s.ScalarAsync<Guid?>("SELECT medicine_id FROM catalog.medicine_barcodes WHERE organization_id = @o AND normalized_code = @c",
            ("o", organizationId), ("c", Barcode.Normalize(Barcode.Clean(code))));

    /// <summary>Adds a validated barcode. A code in use gives 409 with the medicine that has it, also when both are added at the same moment.</summary>
    internal static async Task<Result<MedicineBarcode>> InsertAsync(DbSession s, Actor actor, Guid medicineId, BarcodeInput input, bool isPrimary, string source = "Manual")
    {
        var code = Barcode.Clean(input.Code);
        var barcode = new MedicineBarcode(Guid.CreateVersion7(), code, Barcode.Normalize(code), input.Format!, source, isPrimary);

        // DO NOTHING waits for a concurrent insert of the same code and keeps this transaction usable for the lookup below.
        var inserted = await s.ExecuteAsync("""
            INSERT INTO catalog.medicine_barcodes (id, organization_id, medicine_id, code, normalized_code, format, source, is_primary, created_by)
            VALUES (@id, @o, @m, @code, @normalized, @format, @source, @primary, @u) ON CONFLICT (organization_id, normalized_code) DO NOTHING
            """, ("id", barcode.Id), ("o", actor.OrganizationId), ("m", medicineId), ("code", barcode.Code), ("normalized", barcode.NormalizedCode), ("format", barcode.Format),
            ("source", barcode.Source), ("primary", isPrimary), ("u", actor.UserId));
        if (inserted == 1)
        {
            return Result<MedicineBarcode>.Success(barcode);
        }

        var conflict = await s.FirstAsync("""
            SELECT m.id, m.code FROM catalog.medicine_barcodes b JOIN catalog.medicines m ON m.id = b.medicine_id
            WHERE b.organization_id = @o AND b.normalized_code = @c
            """, r => new Dictionary<string, object?> { ["conflictingMedicineId"] = r.GetGuid(0), ["conflictingMedicineCode"] = r.GetString(1) },
            ("o", actor.OrganizationId), ("c", barcode.NormalizedCode));
        return Result<MedicineBarcode>.Failure(CatalogErrors.BarcodeDuplicate with { Extensions = conflict });
    }

    private Task<Result<MedicineDetail>> ChangeAsync(Actor actor, Guid medicineId, Guid barcodeId, string auditAction, string sql, CancellationToken ct)
        => db.WriteAsync(async s =>
        {
            var before = await MedicineReader.FindAsync(s, actor, medicineId, forUpdate: true);
            if (before is null || before.Barcodes.All(b => b.Id != barcodeId))
            {
                return Result<MedicineDetail>.Failure(before is null ? CatalogErrors.MedicineNotFound : CatalogErrors.BarcodeNotFound);
            }

            await s.ExecuteAsync(sql, ("o", actor.OrganizationId), ("m", medicineId), ("id", barcodeId));
            var after = (await MedicineReader.FindAsync(s, actor, medicineId))!;
            await s.AuditAsync(actor, auditAction, "Medicine", medicineId, new { before.Barcodes }, new { after.Barcodes });
            return Result<MedicineDetail>.Success(after);
        }, ct);
}
