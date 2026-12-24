using System.Globalization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

/// <summary>Creates and changes medicines, their composition and their classification (US-03-04, US-03-05, US-03-09).</summary>
public sealed class MedicineService(Db db, IMedicineStockProbe stock)
{
    public async Task<Result<MedicineDetail>> GetAsync(Actor actor, Guid id, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await MedicineReader.FindAsync(s, actor, id) is { } medicine
            ? Result<MedicineDetail>.Success(medicine)
            : Result<MedicineDetail>.Failure(CatalogErrors.MedicineNotFound);
    }

    public async Task<Result<MedicineDetail>> CreateAsync(Actor actor, NewMedicineInput input, CancellationToken ct)
    {
        IReadOnlyList<IngredientInput> ingredients = [.. (input.Ingredients ?? []).OfType<IngredientInput>()]; // drops JSON nulls
        IReadOnlyList<BarcodeInput> barcodes = [.. (input.Barcodes ?? []).OfType<BarcodeInput>()];
        var price = input.Price?.ToPrice();
        var errors = new FieldErrors();
        errors.Medicine(input);
        errors.Ingredients(ingredients);
        errors.AddIf(price is null, "price.packPrice", "COMMON.REQUIRED");
        if (price is not null)
        {
            errors.Price(price, input.AllowSplitPack, "price.");
        }

        for (var i = 0; i < barcodes.Count; i++)
        {
            errors.Barcode(barcodes[i], $"barcodes[{i}].");
        }

        errors.AddIf(barcodes.GroupBy(b => Barcode.Normalize(Barcode.Clean(b.Code))).Any(g => g.Count() > 1), "barcodes", CatalogErrors.BarcodeDuplicate.Code);
        if ((errors.ToError() ?? (barcodes.Count > Barcode.MaxPerMedicine ? CatalogErrors.BarcodeLimitExceeded : null)) is { } invalid)
        {
            return Result<MedicineDetail>.Failure(invalid);
        }

        var prescriptionClass = input.PrescriptionClass.Clean() ?? PrescriptionClass.PrescriptionOnly;
        if (prescriptionClass != PrescriptionClass.PrescriptionOnly && !actor.Can("catalog.medicines.classify"))
        {
            return Result<MedicineDetail>.Failure(CatalogErrors.ClassifyPermissionRequired);
        }

        return await db.WriteAsync(async s =>
        {
            var defaultTax = await s.ScalarAsync<Guid>("SELECT id FROM catalog.tax_categories WHERE organization_id = @o AND is_default", ("o", actor.OrganizationId));
            var medicine = input with { TaxCategoryId = input.TaxCategoryId ?? defaultTax, StrengthText = input.StrengthText.Clean() ?? Composition.StrengthText(MedicineWriter.Strengths(ingredients)) };
            var error = await CheckReferencesAsync(s, actor, medicine, ingredients, current: null)
                ?? (input.ConfirmDuplicate ? null : await FindPossibleDuplicatesAsync(s, actor, medicine));
            if (error is not null)
            {
                return Result<MedicineDetail>.Failure(error);
            }

            var id = Guid.CreateVersion7();
            var code = MedicineValidation.CodeOf(input) ?? await NextCodeAsync(s, actor.OrganizationId);
            await s.ExecuteAsync("""
                INSERT INTO catalog.medicines (id, organization_id, code, trade_name_en, trade_name_ar, generic_name, normalized_name_en, normalized_name_ar, normalized_generic_name,
                    category_id, manufacturer_id, dosage_form_id, tax_category_id, strength_text, pack_size, base_unit_name_en, base_unit_name_ar, allow_split_pack, pack_description,
                    description_en, description_ar, prescription_class, default_min_stock, storage_condition, protect_from_light, storage_instructions_en, storage_instructions_ar, created_by)
                VALUES (@id, @o, @code, @en, @ar, @generic, @nen, @nar, @ngeneric, @category, @manufacturer, @form, @tax, @strength, @packSize, @unitEn, @unitAr, @split, @packDescription,
                    @descriptionEn, @descriptionAr, @class, @minStock, @storage, @light, @storageEn, @storageAr, @u)
                """, [.. Parameters(actor, id, code, medicine), ("class", prescriptionClass)]);
            await MedicineWriter.ReplaceIngredientsAsync(s, actor, id, ingredients);
            await s.ExecuteAsync("INSERT INTO catalog.medicine_prices (organization_id, medicine_id, pack_price, base_unit_price, updated_by) VALUES (@o, @m, @pack, @unit, @u)",
                ("o", actor.OrganizationId), ("m", id), ("pack", price!.Pack), ("unit", price.BaseUnit), ("u", actor.UserId));
            await MedicineWriter.RecordPriceChangeAsync(s, actor, id, null, "Initial", null, price, null);
            foreach (var barcode in barcodes)
            {
                if ((await BarcodeService.InsertAsync(s, actor, id, barcode, isPrimary: barcode == barcodes[0])).Error is { } duplicate)
                {
                    return Result<MedicineDetail>.Failure(duplicate);
                }
            }

            await MedicineWriter.RefreshSearchTextAsync(s, actor.OrganizationId, [id]);
            await s.AuditAsync(actor, "CATALOG.MEDICINE_CREATED", "Medicine", id, after: new { code, tradeNameEn = medicine.TradeNameEn, prescriptionClass, medicine.PackSize, packPrice = price.Pack, baseUnitPrice = price.BaseUnit, barcodes = barcodes.Select(b => b.Code) });
            return Result<MedicineDetail>.Success((await MedicineReader.FindAsync(s, actor, id))!);
        }, ct);
    }

    public async Task<Result<MedicineDetail>> UpdateAsync(Actor actor, Guid id, MedicineInput input, string? ifMatch, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.Medicine(input);
        if (errors.ToError() is { } invalid)
        {
            return Result<MedicineDetail>.Failure(invalid);
        }

        return await db.ChangeMedicineAsync(actor, id, ifMatch, async (s, current) =>
        {
            if (input.PrescriptionClass.Clean() is { } requested && requested != current.PrescriptionClass)
            {
                return CatalogErrors.UseClassificationEndpoint;
            }

            var medicine = input with
            {
                TaxCategoryId = input.TaxCategoryId ?? current.TaxCategoryId,
                StrengthText = input.StrengthText.Clean() ?? Composition.StrengthText(MedicineWriter.Strengths(current)),
            };
            if ((await CheckReferencesAsync(s, actor, medicine, [], current) ?? await CheckPackSizeAsync(s, actor, current, input.PackSize!.Value)) is { } error)
            {
                return error;
            }

            await s.ExecuteAsync("""
                UPDATE catalog.medicines SET code = @code, trade_name_en = @en, trade_name_ar = @ar, generic_name = @generic,
                    normalized_name_en = @nen, normalized_name_ar = @nar, normalized_generic_name = @ngeneric,
                    category_id = @category, manufacturer_id = @manufacturer, dosage_form_id = @form, tax_category_id = @tax, strength_text = @strength,
                    pack_size = @packSize, base_unit_name_en = @unitEn, base_unit_name_ar = @unitAr, allow_split_pack = @split, pack_description = @packDescription,
                    description_en = @descriptionEn, description_ar = @descriptionAr, default_min_stock = @minStock, storage_condition = @storage, protect_from_light = @light,
                    storage_instructions_en = @storageEn, storage_instructions_ar = @storageAr
                WHERE organization_id = @o AND id = @id
                """, Parameters(actor, id, MedicineValidation.CodeOf(input) ?? current.Code, medicine));
            await MedicineWriter.RefreshSearchTextAsync(s, actor.OrganizationId, [id]);
            if (current.AllowSplitPack && !input.AllowSplitPack)
            {
                await ClearBaseUnitPricesAsync(s, actor, current);
            }

            return null;
        }, ct);
    }

    /// <summary>Replaces the composition (US-03-05). An empty list is allowed: some items sold have no active ingredient.</summary>
    public async Task<Result<MedicineDetail>> SetIngredientsAsync(Actor actor, Guid id, IReadOnlyList<IngredientInput> rows, string? ifMatch, CancellationToken ct)
    {
        var errors = new FieldErrors();
        rows = [.. rows.OfType<IngredientInput>()]; // drops JSON nulls
        errors.Ingredients(rows);
        if (errors.ToError() is { } invalid)
        {
            return Result<MedicineDetail>.Failure(invalid);
        }

        return await db.ChangeMedicineAsync(actor, id, ifMatch, async (s, current) =>
        {
            var fields = new FieldErrors();
            await CheckIngredientsAsync(s, actor, fields, rows, current);
            if (fields.ToError() is { } error)
            {
                return error;
            }

            await MedicineWriter.ReplaceIngredientsAsync(s, actor, id, rows);
            await s.ExecuteAsync("UPDATE catalog.medicines SET strength_text = @text WHERE organization_id = @o AND id = @id",
                ("text", Composition.StrengthTextAfterChange(current.StrengthText, MedicineWriter.Strengths(current), MedicineWriter.Strengths(rows))), ("o", actor.OrganizationId), ("id", id));
            await MedicineWriter.RefreshSearchTextAsync(s, actor.OrganizationId, [id]);
            return null;
        }, ct);
    }

    public async Task<Result<MedicineDetail>> ClassifyAsync(Actor actor, Guid id, string? prescriptionClass, string? reason, string? ifMatch, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.AddIf(!PrescriptionClass.All.Contains(prescriptionClass), "prescriptionClass", "COMMON.INVALID_ENUM");
        errors.Reason(reason);
        if (errors.ToError() is { } invalid)
        {
            return Result<MedicineDetail>.Failure(invalid);
        }

        return await db.ChangeMedicineAsync(actor, id, ifMatch, async (s, current) =>
        {
            if (prescriptionClass == current.PrescriptionClass)
            {
                return null;
            }

            await s.ExecuteAsync("UPDATE catalog.medicines SET prescription_class = @c WHERE organization_id = @o AND id = @id", ("c", prescriptionClass), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "CATALOG.MEDICINE_REGULATORY_FLAGS_CHANGED", "Medicine", id, new { current.PrescriptionClass }, new { prescriptionClass, reason = reason.Clean() });
            return null;
        }, ct);
    }

    /// <summary>The pack size converts packs to stored base units, so it is fixed while stock exists (BR-03-006).</summary>
    private async Task<Error?> CheckPackSizeAsync(DbSession s, Actor actor, MedicineDetail current, int packSize)
    {
        if (packSize == current.PackSize)
        {
            return null;
        }

        var existing = await stock.GetStockAsync(s.Transaction!, actor.OrganizationId, current.Id, s.Ct);
        if (existing.OnHand > 0 || existing.Reserved > 0)
        {
            return CatalogErrors.PackSizeChangeBlocked;
        }

        await s.AuditAsync(actor, "CATALOG.PACK_SIZE_CHANGED", "Medicine", current.Id, new { current.PackSize }, new { packSize });
        return null;
    }

    /// <summary>A pack that may no longer be split has no unit price (SPEC-03 §13.3).</summary>
    private static async Task ClearBaseUnitPricesAsync(DbSession s, Actor actor, MedicineDetail current)
    {
        // Read here and not from the detail, which shows only the branches of the user.
        var explicitPrices = await s.QueryAsync("""
            SELECT NULL::uuid AS branch_id, pack_price, base_unit_price FROM catalog.medicine_prices WHERE organization_id = @o AND medicine_id = @m AND base_unit_price IS NOT NULL
            UNION ALL
            SELECT branch_id, pack_price, base_unit_price FROM catalog.branch_medicine_prices WHERE organization_id = @o AND medicine_id = @m AND base_unit_price IS NOT NULL
            """, r => (BranchId: r.Get<Guid?>("branch_id"), Price: new PackPrice(r.GetDecimal(1), r.GetDecimal(2))), ("o", actor.OrganizationId), ("m", current.Id));
        await s.ExecuteAsync("""
            UPDATE catalog.medicine_prices SET base_unit_price = NULL, updated_at = now(), updated_by = @u WHERE organization_id = @o AND medicine_id = @m AND base_unit_price IS NOT NULL;
            UPDATE catalog.branch_medicine_prices SET base_unit_price = NULL, updated_at = now(), updated_by = @u WHERE organization_id = @o AND medicine_id = @m AND base_unit_price IS NOT NULL;
            """, ("u", actor.UserId), ("o", actor.OrganizationId), ("m", current.Id));
        foreach (var (branchId, price) in explicitPrices)
        {
            await MedicineWriter.RecordPriceChangeAsync(s, actor, current.Id, branchId, branchId is null ? "Change" : "OverrideSet", price, price with { BaseUnit = null }, "Split pack disabled");
        }
    }

    /// <summary>References must exist and be active; one the medicine already has may stay although it was deactivated (BR-03-014).</summary>
    private static async Task<Error?> CheckReferencesAsync(DbSession s, Actor actor, MedicineInput input, IReadOnlyList<IngredientInput> ingredients, MedicineDetail? current)
    {
        var errors = new FieldErrors();
        async Task CheckAsync(string field, string table, Guid? id, Guid? currentId)
        {
            if (id is not null && id != currentId)
            {
                var active = await s.ScalarAsync<bool?>($"SELECT is_active FROM {table} WHERE organization_id = @o AND id = @id", ("o", actor.OrganizationId), ("id", id));
                AddReferenceError(errors, field, active);
            }
        }

        await CheckAsync("categoryId", "catalog.medicine_categories", input.CategoryId, current?.CategoryId);
        await CheckAsync("manufacturerId", "catalog.manufacturers", input.ManufacturerId, current?.ManufacturerId);
        await CheckAsync("dosageFormId", "catalog.dosage_forms", input.DosageFormId, current?.DosageFormId);
        await CheckAsync("taxCategoryId", "catalog.tax_categories", input.TaxCategoryId, current?.TaxCategoryId);
        await CheckIngredientsAsync(s, actor, errors, ingredients, current);
        return errors.ToError();
    }

    private static async Task CheckIngredientsAsync(DbSession s, Actor actor, FieldErrors errors, IReadOnlyList<IngredientInput> rows, MedicineDetail? current)
    {
        var known = (await s.QueryAsync("SELECT id, is_active FROM catalog.active_ingredients WHERE organization_id = @o AND id = ANY(@ids)",
            r => (Id: r.GetGuid(0), Active: r.GetBoolean(1)), ("o", actor.OrganizationId), ("ids", rows.Select(r => r.ActiveIngredientId!.Value).ToArray()))).ToDictionary(i => i.Id, i => i.Active);
        for (var i = 0; i < rows.Count; i++)
        {
            var id = rows[i].ActiveIngredientId!.Value;
            if (current?.Ingredients.Any(c => c.ActiveIngredientId == id) != true)
            {
                AddReferenceError(errors, $"ingredients[{i}].activeIngredientId", known.TryGetValue(id, out var active) ? active : null);
            }
        }
    }

    private static void AddReferenceError(FieldErrors errors, string field, bool? active)
    {
        errors.AddIf(active is null, field, CatalogErrors.ReferenceNotFound.Code);
        errors.AddIf(active is false, field, CatalogErrors.ReferenceInactive.Code);
    }

    /// <summary>FR-03-012: same name, dosage form and strength as an active medicine, unless the user confirms.</summary>
    private static async Task<Error?> FindPossibleDuplicatesAsync(DbSession s, Actor actor, MedicineInput input)
    {
        var sameName = await s.QueryAsync("""
            SELECT id, code, trade_name_en, strength_text FROM catalog.medicines
            WHERE organization_id = @o AND normalized_name_en = @n AND dosage_form_id = @f AND status = 'Active' ORDER BY code
            """, r => (Id: r.GetGuid(0), Code: r.GetString(1), TradeNameEn: r.GetString(2), Strength: r.Get<string>("strength_text")),
            ("o", actor.OrganizationId), ("n", input.TradeNameEn.Normalized()), ("f", input.DosageFormId));
        var matches = sameName.Where(m => m.Strength.Normalized() == input.StrengthText.Normalized()).Take(5).Select(m => new { m.Id, m.Code, m.TradeNameEn }).ToList();
        return matches.Count == 0 ? null : CatalogErrors.PossibleDuplicate with { Extensions = new Dictionary<string, object?> { ["matches"] = matches } };
    }

    /// <summary>Next MED-NNNNNN code; skips numbers a user already typed as a code.</summary>
    private static async Task<string> NextCodeAsync(DbSession s, Guid organizationId)
    {
        while (true)
        {
            var number = await s.ScalarAsync<int>("""
                INSERT INTO catalog.medicine_code_counters (organization_id, last_value) VALUES (@o, 1)
                ON CONFLICT (organization_id) DO UPDATE SET last_value = catalog.medicine_code_counters.last_value + 1 RETURNING last_value
                """, ("o", organizationId));
            var code = string.Create(CultureInfo.InvariantCulture, $"MED-{number:D6}");
            if (!await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM catalog.medicines WHERE organization_id = @o AND code = @c)", ("o", organizationId), ("c", code)))
            {
                return code;
            }
        }
    }

    private static (string, object?)[] Parameters(Actor actor, Guid id, string code, MedicineInput input) =>
    [
        ("id", id), ("o", actor.OrganizationId), ("u", actor.UserId), ("code", code),
        ("en", input.TradeNameEn.Clean()), ("ar", input.TradeNameAr.Clean()), ("generic", input.GenericName.Clean()),
        ("nen", input.TradeNameEn.Normalized()), ("nar", input.TradeNameAr.Normalized()), ("ngeneric", input.GenericName.Normalized()),
        ("category", input.CategoryId), ("manufacturer", input.ManufacturerId), ("form", input.DosageFormId), ("tax", input.TaxCategoryId), ("strength", input.StrengthText.Clean()),
        ("packSize", input.PackSize), ("unitEn", input.BaseUnitNameEn.Clean()), ("unitAr", input.BaseUnitNameAr.Clean()), ("split", input.AllowSplitPack), ("packDescription", input.PackDescription.Clean()),
        ("descriptionEn", input.DescriptionEn.Clean()), ("descriptionAr", input.DescriptionAr.Clean()), ("minStock", input.DefaultMinStock),
        ("storage", input.StorageCondition.Clean() ?? StorageCondition.RoomTemperature), ("light", input.ProtectFromLight),
        ("storageEn", input.StorageInstructionsEn.Clean()), ("storageAr", input.StorageInstructionsAr.Clean()),
    ];
}
