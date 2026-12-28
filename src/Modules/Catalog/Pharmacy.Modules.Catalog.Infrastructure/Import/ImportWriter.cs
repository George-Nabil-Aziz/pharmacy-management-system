using System.Globalization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Domain;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;

namespace Pharmacy.Modules.Catalog.Infrastructure.Import;

/// <summary>Somebody changed a medicine of the file after the plan was made, so the plan must be made again.</summary>
internal sealed class PlanOutdatedException() : Exception("A medicine of the file was changed in the meantime.");

/// <summary>Saves a plan with the statements, history and audit entries of the medicine form (FR-03-044), many at a time.</summary>
internal sealed class ImportWriter(DbSession s, Actor actor, ImportPlan plan, string fileName)
{
    private const int ManyRows = 200;

    private readonly List<SqlStatement> _medicines = [];
    private readonly List<SqlStatement> _details = [];
    private readonly List<AuditEntry> _audit = [];

    /// <summary>The ids and codes of the saved medicines, by row.</summary>
    public Dictionary<ImportRow, (Guid Id, string Code)> Saved { get; } = [];

    public async Task SaveAsync()
    {
        var added = plan.Medicines.Values.Where(m => m.Outcome == "Create").ToList();
        var changed = plan.Medicines.Values.Where(m => m.Outcome == "Update").ToList();
        await LockAsync(changed);
        await plan.References.AddAsync(s, actor, plan.Medicines.Values.SelectMany(m => m.References));
        foreach (var (medicine, code) in added.Zip(await CodesAsync(added)))
        {
            Add(medicine, code);
        }

        foreach (var medicine in changed)
        {
            if (medicine.Current!.AllowSplitPack && !medicine.Input.AllowSplitPack)
            {
                await MedicineService.ClearBaseUnitPricesAsync(s, actor, medicine.Current);
            }

            Change(medicine, medicine.Current);
        }

        await s.ExecuteManyAsync(_medicines);
        if (added.Count >= ManyRows)
        {
            // PostgreSQL still believes that the tables are as small as before, and would read them from the start for every foreign key: minutes instead of seconds.
            await s.ExecuteAsync("ANALYZE catalog.medicines, catalog.active_ingredients");
        }

        await s.ExecuteManyAsync(_details);
        await s.AuditManyAsync(_audit);
        await s.ExecuteAsync("UPDATE catalog.medicines SET updated_at = now(), updated_by = @u WHERE organization_id = @o AND id = ANY(@ids)",
            ("u", actor.UserId), ("o", actor.OrganizationId), ("ids", changed.Select(m => m.Current!.Id).ToArray()));
        foreach (var ids in Saved.Values.Select(m => m.Id).Chunk(1000))
        {
            await MedicineWriter.RefreshSearchTextAsync(s, actor.OrganizationId, ids);
        }
    }

    /// <summary>Only the medicines that change are locked, and only now, so sales of the others never wait for an import.</summary>
    private async Task LockAsync(List<PlannedMedicine> changed)
    {
        var etags = (await s.QueryAsync("""SELECT id, xmin::text AS etag FROM catalog.medicines WHERE organization_id = @o AND id = ANY(@ids) ORDER BY id FOR NO KEY UPDATE""",
            r => (Id: r.GetGuid(0), Etag: r.ETag()), ("o", actor.OrganizationId), ("ids", changed.Select(m => m.Current!.Id).ToArray()))).ToDictionary(m => m.Id, m => m.Etag);
        if (changed.Exists(m => etags.GetValueOrDefault(m.Current!.Id) != m.Current.Etag))
        {
            throw new PlanOutdatedException();
        }
    }

    private void Add(PlannedMedicine medicine, string code)
    {
        var (id, input, price) = (Guid.CreateVersion7(), medicine.Input, medicine.Price);
        Saved.Add(medicine.Row, (id, code));
        _medicines.Add(new SqlStatement(MedicineWriter.InsertSql, [.. MedicineWriter.Parameters(actor, id, code, input), ("class", medicine.PrescriptionClass)]));
        _details.AddRange(MedicineWriter.InsertIngredients(actor, id, medicine.Ingredients ?? []));
        Run(MedicineWriter.InsertPriceSql, ("o", actor.OrganizationId), ("m", id), ("pack", price.Pack), ("unit", price.BaseUnit), ("u", actor.UserId));
        _details.Add(MedicineWriter.InsertPriceHistory(actor, id, null, "Initial", null, price, null));
        AddBarcodes(medicine, id, hasPrimary: false);
        if (medicine.Cost is { } cost)
        {
            Run("UPDATE catalog.medicines SET last_purchase_cost = @cost, last_purchase_cost_at = now() WHERE organization_id = @o AND id = @id", ("cost", cost), ("o", actor.OrganizationId), ("id", id));
        }

        Audit("CATALOG.MEDICINE_CREATED", id, null, new { code, tradeNameEn = input.TradeNameEn, medicine.PrescriptionClass, input.PackSize, packPrice = price.Pack, baseUnitPrice = price.BaseUnit, barcodes = medicine.NewBarcodes.Select(b => b.Code) });
        if (medicine.Status == "Inactive")
        {
            Deactivate(id);
        }
    }

    private void Change(PlannedMedicine medicine, MedicineDetail current)
    {
        var (id, input) = (current.Id, medicine.Input);
        Saved.Add(medicine.Row, (id, input.Code!));
        Run(MedicineWriter.UpdateSql, MedicineWriter.Parameters(actor, id, input.Code!, input));
        if (medicine.Ingredients is not null)
        {
            Run(MedicineWriter.DeleteIngredientsSql, ("o", actor.OrganizationId), ("m", id));
            _details.AddRange(MedicineWriter.InsertIngredients(actor, id, medicine.Ingredients));
        }

        if (input.PackSize != current.PackSize)
        {
            Audit("CATALOG.PACK_SIZE_CHANGED", id, new { current.PackSize }, new { input.PackSize });
        }

        // Without split packs the explicit unit price is already gone, with its own history.
        var before = new PackPrice(current.Price.PackPrice, input.AllowSplitPack ? current.Price.BaseUnitPrice : null);
        if (medicine.Price != before)
        {
            Run("UPDATE catalog.medicine_prices SET pack_price = @pack, base_unit_price = @unit, updated_at = now(), updated_by = @u WHERE organization_id = @o AND medicine_id = @m",
                ("pack", medicine.Price.Pack), ("unit", medicine.Price.BaseUnit), ("u", actor.UserId), ("o", actor.OrganizationId), ("m", id));
            _details.Add(MedicineWriter.InsertPriceHistory(actor, id, null, "Import", before, medicine.Price, fileName));
            _audit.Add(MedicineWriter.PriceChanged(actor, id, null, before, medicine.Price, fileName));
        }

        if (medicine.PrescriptionClass != current.PrescriptionClass)
        {
            Run("UPDATE catalog.medicines SET prescription_class = @c WHERE organization_id = @o AND id = @id", ("c", medicine.PrescriptionClass), ("o", actor.OrganizationId), ("id", id));
            Audit("CATALOG.MEDICINE_REGULATORY_FLAGS_CHANGED", id, new { current.PrescriptionClass }, new { medicine.PrescriptionClass, reason = fileName });
        }

        foreach (var barcode in AddBarcodes(medicine, id, hasPrimary: current.Barcodes.Count > 0))
        {
            Audit("CATALOG.BARCODE_ADDED", id, null, barcode);
        }

        if (medicine.Status != current.Status && medicine.Status == "Inactive")
        {
            Deactivate(id);
        }
        else if (medicine.Status != current.Status)
        {
            Run("UPDATE catalog.medicines SET status = 'Active', deactivated_at = NULL, deactivated_by = NULL, deactivation_reason = NULL WHERE organization_id = @o AND id = @id", ("o", actor.OrganizationId), ("id", id));
            Audit("CATALOG.MEDICINE_REACTIVATED", id, new { current.Status, current.DeactivationReason }, new { status = "Active" });
        }
    }

    private List<MedicineBarcode> AddBarcodes(PlannedMedicine medicine, Guid id, bool hasPrimary)
    {
        var barcodes = medicine.NewBarcodes.Select((b, i) => new MedicineBarcode(Guid.CreateVersion7(), b.Code!, Barcode.Normalize(b.Code!), b.Format!, "Import", i == 0 && !hasPrimary)).ToList();
        foreach (var barcode in barcodes)
        {
            Run("""
                INSERT INTO catalog.medicine_barcodes (id, organization_id, medicine_id, code, normalized_code, format, source, is_primary, created_by)
                VALUES (@id, @o, @m, @code, @normalized, @format, @source, @primary, @u)
                """, ("id", barcode.Id), ("o", actor.OrganizationId), ("m", id), ("code", barcode.Code), ("normalized", barcode.NormalizedCode), ("format", barcode.Format),
                ("source", barcode.Source), ("primary", barcode.IsPrimary), ("u", actor.UserId));
        }

        return barcodes;
    }

    /// <summary>The plan made sure that there is no stock.</summary>
    private void Deactivate(Guid id)
    {
        Run("UPDATE catalog.medicines SET status = 'Inactive', deactivated_at = now(), deactivated_by = @u, deactivation_reason = @r WHERE organization_id = @o AND id = @id",
            ("u", actor.UserId), ("r", fileName), ("o", actor.OrganizationId), ("id", id));
        Audit("CATALOG.MEDICINE_DEACTIVATED", id, new { status = "Active" }, new { status = "Inactive", reason = fileName, onHand = 0 });
    }

    /// <summary>The codes in the file, and the next MED-NNNNNN for the medicines without one; skips numbers that somebody typed as a code.</summary>
    private async Task<List<string>> CodesAsync(List<PlannedMedicine> added)
    {
        var used = plan.Medicines.Values.Select(m => m.Input.Code).OfType<string>().ToHashSet();
        var next = new Queue<string>();
        for (var missing = added.Count(m => m.Input.Code is null); missing > 0; missing = added.Count(m => m.Input.Code is null) - next.Count)
        {
            var last = await s.ScalarAsync<int>("""
                INSERT INTO catalog.medicine_code_counters (organization_id, last_value) VALUES (@o, @n)
                ON CONFLICT (organization_id) DO UPDATE SET last_value = catalog.medicine_code_counters.last_value + @n RETURNING last_value
                """, ("o", actor.OrganizationId), ("n", missing));
            var codes = Enumerable.Range(last - missing + 1, missing).Select(n => string.Create(CultureInfo.InvariantCulture, $"MED-{n:D6}")).ToArray();
            used.UnionWith(await s.QueryAsync("SELECT code FROM catalog.medicines WHERE organization_id = @o AND code = ANY(@codes)", r => r.GetString(0), ("o", actor.OrganizationId), ("codes", codes)));
            foreach (var code in codes.Where(c => !used.Contains(c)))
            {
                next.Enqueue(code);
            }
        }

        return [.. added.Select(m => m.Input.Code ?? next.Dequeue())];
    }

    private void Run(string sql, params (string Name, object? Value)[] parameters) => _details.Add(new SqlStatement(sql, parameters));

    private void Audit(string action, Guid id, object? before, object? after) => _audit.Add(AuditExtensions.Entry(actor, action, "Medicine", id, before, after));
}
