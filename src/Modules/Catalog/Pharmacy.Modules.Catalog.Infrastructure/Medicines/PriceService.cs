using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

public sealed record PriceChangeInput(decimal? PackPrice, decimal? BaseUnitPrice, string? Reason, bool ConfirmLargeChange)
{
    public PackPrice ToPrice() => new(PackPrice ?? 0, BaseUnitPrice);
}

public sealed record PriceHistoryEntry(Guid Id, Guid? BranchId, string ChangeType, decimal? OldPackPrice, decimal? NewPackPrice, decimal? OldBaseUnitPrice, decimal? NewBaseUnitPrice, string? Reason, DateTimeOffset ChangedAt, Guid ChangedBy);

/// <summary>
/// Organization price, branch overrides and their history (US-03-07, US-03-08). Price, history and audit are written in one
/// transaction. Completed sales keep the price they were made with.
/// </summary>
public sealed class PriceService(Db db, ISettingsReader settings)
{
    public async Task<Result<MedicineDetail>> SetOrganizationPriceAsync(Actor actor, Guid id, PriceChangeInput input, string? ifMatch, CancellationToken ct)
    {
        if (!actor.AllBranches)
        {
            return Result<MedicineDetail>.Failure(new Error("IDENTITY.PERMISSION_DENIED", "Only users of all branches may change the organization price.", ErrorKind.Forbidden));
        }

        var threshold = await settings.GetAsync(PharmacySettings.PriceChangeConfirmThresholdPercent, actor.OrganizationId, null, ct);
        var price = input.ToPrice();
        return await db.ChangeMedicineAsync(actor, id, ifMatch, async (s, current) =>
        {
            if (Validate(input, current) is { } invalid)
            {
                return invalid;
            }

            if (!input.ConfirmLargeChange && price.IsLargeChangeFrom(current.Price.PackPrice, threshold))
            {
                return CatalogErrors.PriceChangeConfirmationRequired;
            }

            await s.ExecuteAsync("UPDATE catalog.medicine_prices SET pack_price = @pack, base_unit_price = @unit, updated_at = now(), updated_by = @u WHERE organization_id = @o AND medicine_id = @m",
                ("pack", price.Pack), ("unit", price.BaseUnit), ("u", actor.UserId), ("o", actor.OrganizationId), ("m", id));
            await MedicineWriter.RecordPriceChangeAsync(s, actor, id, null, "Change", new PackPrice(current.Price.PackPrice, current.Price.BaseUnitPrice), price, input.Reason.Clean());
            return null;
        }, ct);
    }

    public async Task<Result<MedicineDetail>> SetBranchPriceAsync(Actor actor, Guid branchId, Guid id, PriceChangeInput input, string? ifMatch, CancellationToken ct)
    {
        if (await CheckOverridesAllowedAsync(actor, ct) is { } disabled)
        {
            return Result<MedicineDetail>.Failure(disabled);
        }

        var price = input.ToPrice();
        return await db.ChangeMedicineAsync(actor, id, ifMatch, async (s, current) =>
        {
            if (Validate(input, current) is { } invalid)
            {
                return invalid;
            }

            await s.ExecuteAsync("""
                INSERT INTO catalog.branch_medicine_prices (organization_id, branch_id, medicine_id, pack_price, base_unit_price, updated_by) VALUES (@o, @b, @m, @pack, @unit, @u)
                ON CONFLICT (organization_id, medicine_id, branch_id) DO UPDATE SET pack_price = EXCLUDED.pack_price, base_unit_price = EXCLUDED.base_unit_price, updated_at = now(), updated_by = EXCLUDED.updated_by
                """, ("o", actor.OrganizationId), ("b", branchId), ("m", id), ("pack", price.Pack), ("unit", price.BaseUnit), ("u", actor.UserId));
            await MedicineWriter.RecordPriceChangeAsync(s, actor, id, branchId, "OverrideSet", Override(current, branchId), price, input.Reason.Clean());
            return null;
        }, ct);
    }

    /// <summary>The branch sells at the organization price again. Nothing happens when it has no override.</summary>
    public async Task<Result> RemoveBranchPriceAsync(Actor actor, Guid branchId, Guid id, string? reason, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.Reason(reason);
        if ((errors.ToError() ?? await CheckOverridesAllowedAsync(actor, ct)) is { } refused)
        {
            return Result.Failure(refused);
        }

        return await db.ChangeMedicineAsync(actor, id, null, async (s, current) =>
        {
            if (Override(current, branchId) is { } before)
            {
                await s.ExecuteAsync("DELETE FROM catalog.branch_medicine_prices WHERE organization_id = @o AND branch_id = @b AND medicine_id = @m", ("o", actor.OrganizationId), ("b", branchId), ("m", id));
                await MedicineWriter.RecordPriceChangeAsync(s, actor, id, branchId, "OverrideRemoved", before, null, reason.Clean());
            }

            return null;
        }, ct, requireMatch: false);
    }

    /// <summary>Newest first. Contains the organization price and the branches of the user, or one of them with <paramref name="scope"/>.</summary>
    public async Task<Result<Page<PriceHistoryEntry>>> HistoryAsync(Actor actor, Guid id, string? scope, Paging paging, CancellationToken ct)
    {
        var organizationOnly = string.Equals(scope, "Organization", StringComparison.OrdinalIgnoreCase);
        Guid? branchId = Guid.TryParse(scope, out var parsed) ? parsed : null;
        var error = scope is null || organizationOnly ? null
            : branchId is null ? Errors.Validation(("scope", "COMMON.INVALID_ENUM"))
            : BranchScope.Check(actor, branchId.Value);
        if (error is not null)
        {
            return Result<Page<PriceHistoryEntry>>.Failure(error);
        }

        await using var s = await db.OpenAsync(ct);
        if (!await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM catalog.medicines WHERE organization_id = @o AND id = @m)", ("o", actor.OrganizationId), ("m", id)))
        {
            return Result<Page<PriceHistoryEntry>>.Failure(CatalogErrors.MedicineNotFound);
        }

        const string from = " FROM catalog.medicine_price_history WHERE organization_id = @o AND medicine_id = @m AND ((branch_id IS NULL AND @withOrganization) OR branch_id = ANY(@branches))";
        Guid[] branches = organizationOnly ? [] : branchId is null ? [.. actor.Branches.Select(b => b.Id)] : [branchId.Value];
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("m", id), ("withOrganization", branchId is null), ("branches", branches), ("limit", paging.Size), ("offset", paging.Offset)];
        var total = await s.ScalarAsync<long>("SELECT count(*)" + from, parameters);
        var items = await s.QueryAsync("SELECT *" + from + " ORDER BY changed_at DESC, id DESC LIMIT @limit OFFSET @offset",
            r => new PriceHistoryEntry(r.Get<Guid>("id"), r.Get<Guid?>("branch_id"), r.Get<string>("change_type")!, r.Get<decimal?>("old_pack_price"), r.Get<decimal?>("new_pack_price"),
                r.Get<decimal?>("old_base_unit_price"), r.Get<decimal?>("new_base_unit_price"), r.Get<string>("reason"), r.Get<DateTimeOffset>("changed_at"), r.Get<Guid>("changed_by")), parameters);
        return Result<Page<PriceHistoryEntry>>.Success(new Page<PriceHistoryEntry>(items, paging.Number, paging.Size, total));
    }

    private static Error? Validate(PriceChangeInput input, MedicineDetail medicine)
    {
        var errors = new FieldErrors();
        errors.Price(input.ToPrice(), medicine.AllowSplitPack);
        errors.Reason(input.Reason);
        return errors.ToError();
    }

    private async Task<Error?> CheckOverridesAllowedAsync(Actor actor, CancellationToken ct)
        => await settings.GetAsync(PharmacySettings.AllowBranchPriceOverride, actor.OrganizationId, null, ct) ? null : CatalogErrors.BranchPriceOverrideDisabled;

    private static PackPrice? Override(MedicineDetail medicine, Guid branchId)
        => medicine.BranchPrices.FirstOrDefault(p => p.BranchId == branchId) is { } price ? new PackPrice(price.PackPrice, price.BaseUnitPrice) : null;
}
