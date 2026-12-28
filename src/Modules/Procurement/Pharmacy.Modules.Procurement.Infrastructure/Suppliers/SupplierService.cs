using System.Globalization;
using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

/// <summary>A supplier as returned by the API. The list leaves out the contacts.</summary>
public sealed record SupplierView(
    Guid Id,
    string Code,
    string? NameAr,
    string? NameEn,
    string? TaxRegistrationNumber,
    string? CommercialRegistrationNumber,
    int PaymentTermsDays,
    // Left out when there is no limit and for users who may not see supplier financial data.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? CreditLimit,
    string? Phone,
    string? Email,
    string? Address,
    string? Notes,
    string Status,
    DateTimeOffset? DeactivatedAt,
    string? DeactivationReason,
    [property: JsonIgnore] string ETag)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SupplierContactView>? Contacts { get; init; }
}

/// <summary>Supplier records of the organization (US-05-01, US-05-02).</summary>
public sealed class SupplierService(Db db, TimeProvider clock)
{
    private const string Columns = """
        SELECT id, code, name_ar, name_en, tax_registration_number, commercial_registration_number, payment_terms_days, credit_limit,
               phone, email, address, notes, is_active, deactivated_at, deactivation_reason, xmin::text AS etag
        FROM procurement.suppliers
        """;

    internal static readonly Error NotFound = new("COMMON.NOT_FOUND", "The supplier was not found.", ErrorKind.NotFound);
    private static readonly Error CodeDuplicate = new("PROCUREMENT.SUPPLIER_CODE_DUPLICATE", "Another supplier has this code.", ErrorKind.Conflict);
    private static readonly Error TaxNumberDuplicate = new("PROCUREMENT.SUPPLIER_TAX_NUMBER_DUPLICATE", "Another supplier has this tax registration number.", ErrorKind.Conflict);
    private static readonly Error StatusUnchanged = new("PROCUREMENT.SUPPLIER_STATUS_UNCHANGED", "The supplier already has this status.", ErrorKind.Conflict);

    public async Task<Result<Page<SupplierView>>> ListAsync(Actor actor, string? search, string? status, string? sort, Paging paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(paging);
        var orderBy = sort switch
        {
            null or "name" => "coalesce(name_ar, name_en), id",
            "-name" => "coalesce(name_ar, name_en) DESC, id",
            "code" => "upper(code), id",
            "-code" => "upper(code) DESC, id",
            _ => null,
        };
        var errors = new List<(string, string)>();
        if (orderBy is null) errors.Add(("sort", "COMMON.SORT_INVALID"));
        if (status is not (null or "Active" or "Inactive")) errors.Add(("status", "COMMON.VALUE_INVALID"));
        if (errors.Count > 0)
        {
            return Result<Page<SupplierView>>.Failure(Errors.Validation([.. errors]));
        }

        const string where = """
             WHERE organization_id = @o AND (@active::boolean IS NULL OR is_active = @active)
               AND (position(@text IN search_text) > 0 OR position(@number IN search_text) > 0)
            """;
        var text = SearchText.Normalize(search);
        var number = SearchText.CompactNumber(search).TrimStart('+'); // 200-123-456 is stored as 200123456
        (string, object?)[] filter =
        [
            ("o", actor.OrganizationId), ("active", status is null ? null : status == "Active"), ("text", text),
            ("number", number.Length > 0 && number.All(char.IsAsciiDigit) ? number : text),
        ];

        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM procurement.suppliers" + where, filter);
        var items = await s.QueryAsync($"{Columns}{where} ORDER BY {orderBy} LIMIT @limit OFFSET @offset", Map, [.. filter, ("limit", paging.Size), ("offset", paging.Offset)]);
        return Result<Page<SupplierView>>.Success(new Page<SupplierView>([.. items.Select(i => Visible(i, actor))], paging.Number, paging.Size, total));
    }

    public async Task<Result<SupplierView>> GetAsync(Actor actor, Guid supplierId, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await ReadAsync(s, actor, supplierId);
    }

    public async Task<Result<SupplierView>> CreateAsync(Actor actor, SupplierInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate();
        return valid.IsSuccess ? await db.TransactAsync(s => InsertAsync(s, actor, valid.Value!), ct) : Result<SupplierView>.Failure(valid.Error!);
    }

    public async Task<Result<SupplierView>> UpdateAsync(Actor actor, Guid supplierId, SupplierInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate();
        return valid.IsSuccess ? await db.TransactAsync(s => UpdateAsync(s, actor, supplierId, valid.Value!, ifMatch), ct) : Result<SupplierView>.Failure(valid.Error!);
    }

    public Task<Result<SupplierView>> SetActiveAsync(Actor actor, Guid supplierId, bool active, string? reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var clean = Text.Clean(reason);
        if (clean is not { Length: >= 10 and <= 500 })
        {
            return Task.FromResult(Result<SupplierView>.Failure(Errors.Validation(("reason", "PROCUREMENT.REASON_REQUIRED"))));
        }

        return db.TransactAsync(async s =>
        {
            var before = await LockAsync(s, actor.OrganizationId, supplierId);
            if (before is null)
            {
                return Result<SupplierView>.Failure(NotFound);
            }

            var status = active ? "Active" : "Inactive";
            if (before.Status == status)
            {
                return Result<SupplierView>.Failure(StatusUnchanged);
            }

            await s.ExecuteAsync("""
                UPDATE procurement.suppliers SET is_active = @active, deactivated_at = @at, deactivation_reason = @reason, updated_at = @now, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, ("active", active), ("at", active ? null : clock.GetUtcNow()), ("reason", active ? null : clean), ("now", clock.GetUtcNow()),
                ("u", actor.UserId), ("o", actor.OrganizationId), ("id", supplierId));
            await s.AuditAsync(actor, active ? "PROCUREMENT.SUPPLIER_REACTIVATED" : "PROCUREMENT.SUPPLIER_DEACTIVATED", "Supplier", supplierId,
                new { status = before.Status }, new { status, reason = clean });
            return await ReadAsync(s, actor, supplierId);
        }, ct);
    }

    internal static Task<bool> ExistsAsync(DbSession s, Guid organizationId, Guid supplierId)
        => s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM procurement.suppliers WHERE organization_id = @o AND id = @id)", ("o", organizationId), ("id", supplierId));

    /// <summary>Locks the supplier row until the end of the transaction, so that changes of one supplier run one after the other.</summary>
    internal static Task<SupplierView?> LockAsync(DbSession s, Guid organizationId, Guid supplierId)
        => s.FirstAsync(Columns + " WHERE organization_id = @o AND id = @id FOR NO KEY UPDATE", Map, ("o", organizationId), ("id", supplierId));

    /// <summary>Whether the supplier is active, or null when it does not exist. It stays so until the transaction ends; documents of one supplier do not wait for each other.</summary>
    internal static Task<bool?> LockActiveAsync(DbSession s, Guid organizationId, Guid supplierId)
        => s.ScalarAsync<bool?>("SELECT is_active FROM procurement.suppliers WHERE organization_id = @o AND id = @id FOR SHARE", ("o", organizationId), ("id", supplierId));

    private async Task<Result<SupplierView>> InsertAsync(DbSession s, Actor actor, SupplierInput input)
    {
        var id = Guid.CreateVersion7();
        input = input with { Code = input.Code ?? await NextCodeAsync(s, actor.OrganizationId) };
        var duplicate = await SaveAsync(s, """
            INSERT INTO procurement.suppliers (id, organization_id, code, name_ar, name_en, tax_registration_number, commercial_registration_number,
                payment_terms_days, credit_limit, phone, email, address, notes, search_text, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @o, @code, @ar, @en, @tax, @commercial, @terms, @credit, @phone, @email, @address, @notes, @search, @now, @u, @now, @u)
            """, actor, id, input);
        if (duplicate is not null)
        {
            return Result<SupplierView>.Failure(duplicate);
        }

        await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_CREATED", "Supplier", id, after: input);
        return await ReadAsync(s, actor, id);
    }

    private async Task<Result<SupplierView>> UpdateAsync(DbSession s, Actor actor, Guid supplierId, SupplierInput input, string ifMatch)
    {
        var before = await LockAsync(s, actor.OrganizationId, supplierId);
        if (before is null || before.ETag != ifMatch)
        {
            return Result<SupplierView>.Failure(before is null ? NotFound : Errors.Concurrency);
        }

        // Someone who cannot see the credit limit does not send it and must not erase it.
        input = input with { Code = input.Code ?? before.Code, CreditLimit = SeesFinancials(actor) ? input.CreditLimit : before.CreditLimit };
        var duplicate = await SaveAsync(s, """
            UPDATE procurement.suppliers SET code = @code, name_ar = @ar, name_en = @en, tax_registration_number = @tax, commercial_registration_number = @commercial,
                payment_terms_days = @terms, credit_limit = @credit, phone = @phone, email = @email, address = @address, notes = @notes, search_text = @search,
                updated_at = @now, updated_by = @u
            WHERE organization_id = @o AND id = @id
            """, actor, supplierId, input);
        if (duplicate is not null)
        {
            return Result<SupplierView>.Failure(duplicate);
        }

        var diff = AuditDiff.Of(
            Fields(new SupplierInput(before.Code, before.NameAr, before.NameEn, before.TaxRegistrationNumber, before.CommercialRegistrationNumber,
                before.PaymentTermsDays, before.CreditLimit, before.Phone, before.Email, before.Address, before.Notes)),
            Fields(input));
        await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_UPDATED", "Supplier", supplierId, diff.Before, diff.After);
        return await ReadAsync(s, actor, supplierId);
    }

    /// <summary>Runs the insert or update; returns the error of the unique key it violates, if any.</summary>
    private async Task<Error?> SaveAsync(DbSession s, string sql, Actor actor, Guid id, SupplierInput i)
    {
        var search = string.Join('\n', new[] { i.Code, i.NameAr, i.NameEn, i.TaxRegistrationNumber, i.Phone, i.Phone?.Replace("+20", "0", StringComparison.Ordinal) }.Select(SearchText.Normalize));
        try
        {
            await s.ExecuteAsync(sql, ("id", id), ("o", actor.OrganizationId), ("code", i.Code), ("ar", i.NameAr), ("en", i.NameEn), ("tax", i.TaxRegistrationNumber),
                ("commercial", i.CommercialRegistrationNumber), ("terms", i.PaymentTermsDays), ("credit", i.CreditLimit), ("phone", i.Phone), ("email", i.Email),
                ("address", i.Address), ("notes", i.Notes), ("search", search), ("now", clock.GetUtcNow()), ("u", actor.UserId));
            return null;
        }
        catch (PostgresException ex) when (ex.ConstraintName == "uq_suppliers_code")
        {
            return CodeDuplicate;
        }
        catch (PostgresException ex) when (ex.ConstraintName == "uq_suppliers_tax_number")
        {
            return TaxNumberDuplicate;
        }
    }

    /// <summary>The next free SUP-NNNNN; numbers that someone typed by hand are skipped.</summary>
    private static async Task<string> NextCodeAsync(DbSession s, Guid organizationId)
    {
        while (true)
        {
            var number = await s.ScalarAsync<int>("""
                INSERT INTO procurement.supplier_counters (organization_id, last_value) VALUES (@o, 1)
                ON CONFLICT (organization_id) DO UPDATE SET last_value = supplier_counters.last_value + 1
                RETURNING last_value
                """, ("o", organizationId));
            var code = string.Create(CultureInfo.InvariantCulture, $"SUP-{number:D5}");
            if (!await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM procurement.suppliers WHERE organization_id = @o AND upper(code) = @c)", ("o", organizationId), ("c", code)))
            {
                return code;
            }
        }
    }

    private static async Task<Result<SupplierView>> ReadAsync(DbSession s, Actor actor, Guid supplierId)
    {
        var supplier = await s.FirstAsync(Columns + " WHERE organization_id = @o AND id = @id", Map, ("o", actor.OrganizationId), ("id", supplierId));
        return supplier is null
            ? Result<SupplierView>.Failure(NotFound)
            : Result<SupplierView>.Success(Visible(supplier, actor) with { Contacts = await SupplierContactService.ListAsync(s, actor.OrganizationId, supplierId) });
    }

    private static bool SeesFinancials(Actor actor) => actor.Can("procurement.supplier-ledger.read");

    private static SupplierView Visible(SupplierView supplier, Actor actor) => SeesFinancials(actor) ? supplier : supplier with { CreditLimit = null };

    private static Dictionary<string, object?> Fields(SupplierInput i) => new()
    {
        ["code"] = i.Code,
        ["nameAr"] = i.NameAr,
        ["nameEn"] = i.NameEn,
        ["taxRegistrationNumber"] = i.TaxRegistrationNumber,
        ["commercialRegistrationNumber"] = i.CommercialRegistrationNumber,
        ["paymentTermsDays"] = i.PaymentTermsDays,
        ["creditLimit"] = i.CreditLimit,
        ["phone"] = i.Phone,
        ["email"] = i.Email,
        ["address"] = i.Address,
        ["notes"] = i.Notes,
    };

    private static SupplierView Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<string>("code")!, r.Get<string>("name_ar"), r.Get<string>("name_en"), r.Get<string>("tax_registration_number"),
        r.Get<string>("commercial_registration_number"), r.Get<short>("payment_terms_days"), r.Get<decimal?>("credit_limit"), r.Get<string>("phone"), r.Get<string>("email"),
        r.Get<string>("address"), r.Get<string>("notes"), r.Get<bool>("is_active") ? "Active" : "Inactive", r.Get<DateTimeOffset?>("deactivated_at"),
        r.Get<string>("deactivation_reason"), r.ETag());
}
