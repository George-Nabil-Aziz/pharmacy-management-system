using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

/// <summary><see cref="ETag"/> is part of the body because contacts are read as a list inside their supplier.</summary>
public sealed record SupplierContactView(Guid Id, string Name, string? JobTitle, string? Phone, string? Email, string? Notes, bool IsPrimary, string ETag);

/// <summary>People to call at a supplier (US-05-03). Every change locks the supplier row, which protects the limit of 20 and the single primary contact.</summary>
public sealed class SupplierContactService(Db db, TimeProvider clock)
{
    private const int MaxContacts = 20;
    private const string Columns = "SELECT id, name, job_title, phone, email, notes, is_primary, xmin::text AS etag FROM procurement.supplier_contacts WHERE organization_id = @o AND supplier_id = @s";

    private static readonly Error NotFound = new("COMMON.NOT_FOUND", "The contact was not found.", ErrorKind.NotFound);
    private static readonly Error LimitExceeded = new("PROCUREMENT.CONTACT_LIMIT_EXCEEDED", "A supplier can have at most 20 contacts.", ErrorKind.Unprocessable);

    public async Task<Result<SupplierContactView>> AddAsync(Actor actor, Guid supplierId, SupplierContactInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate();
        if (!valid.IsSuccess)
        {
            return Result<SupplierContactView>.Failure(valid.Error!);
        }

        return await db.TransactAsync(async s =>
        {
            if (await SupplierService.LockAsync(s, actor.OrganizationId, supplierId) is null)
            {
                return Result<SupplierContactView>.Failure(SupplierService.NotFound);
            }

            if ((await ListAsync(s, actor.OrganizationId, supplierId)).Count >= MaxContacts)
            {
                return Result<SupplierContactView>.Failure(LimitExceeded);
            }

            var id = Guid.CreateVersion7();
            await ClearPrimaryAsync(s, actor, supplierId, id, valid.Value!);
            await SaveAsync(s, """
                INSERT INTO procurement.supplier_contacts (id, organization_id, supplier_id, name, job_title, phone, email, notes, is_primary, created_at)
                VALUES (@id, @o, @s, @name, @title, @phone, @email, @notes, @primary, @now)
                """, actor, supplierId, id, valid.Value!, ("now", clock.GetUtcNow()));
            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_CONTACT_ADDED", "SupplierContact", id, after: new { supplierId, contact = valid.Value });
            return Result<SupplierContactView>.Success((await FindAsync(s, actor, supplierId, id))!);
        }, ct);
    }

    public async Task<Result<SupplierContactView>> UpdateAsync(Actor actor, Guid supplierId, Guid contactId, SupplierContactInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate();
        if (!valid.IsSuccess)
        {
            return Result<SupplierContactView>.Failure(valid.Error!);
        }

        return await db.TransactAsync(async s =>
        {
            var before = await LockAsync(s, actor, supplierId, contactId);
            if (before is null || before.ETag != ifMatch)
            {
                return Result<SupplierContactView>.Failure(before is null ? NotFound : Errors.Concurrency);
            }

            await ClearPrimaryAsync(s, actor, supplierId, contactId, valid.Value!);
            await SaveAsync(s, """
                UPDATE procurement.supplier_contacts SET name = @name, job_title = @title, phone = @phone, email = @email, notes = @notes, is_primary = @primary
                WHERE organization_id = @o AND supplier_id = @s AND id = @id
                """, actor, supplierId, contactId, valid.Value!);
            var diff = AuditDiff.Of(Fields(Input(before)), Fields(valid.Value!));
            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_CONTACT_UPDATED", "SupplierContact", contactId, diff.Before, diff.After);
            return Result<SupplierContactView>.Success((await FindAsync(s, actor, supplierId, contactId))!);
        }, ct);
    }

    public Task<Result> RemoveAsync(Actor actor, Guid supplierId, Guid contactId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return db.TransactAsync(async s =>
        {
            var before = await LockAsync(s, actor, supplierId, contactId);
            if (before is null)
            {
                return Result.Failure(NotFound);
            }

            await s.ExecuteAsync("DELETE FROM procurement.supplier_contacts WHERE organization_id = @o AND id = @id", ("o", actor.OrganizationId), ("id", contactId));
            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_CONTACT_REMOVED", "SupplierContact", contactId, before: new { supplierId, contact = Input(before) });
            return Result.Success();
        }, ct);
    }

    internal static Task<List<SupplierContactView>> ListAsync(DbSession s, Guid organizationId, Guid supplierId)
        => s.QueryAsync(Columns + " ORDER BY is_primary DESC, name, id", Map, ("o", organizationId), ("s", supplierId));

    private static async Task<SupplierContactView?> LockAsync(DbSession s, Actor actor, Guid supplierId, Guid contactId)
    {
        await SupplierService.LockAsync(s, actor.OrganizationId, supplierId);
        return await FindAsync(s, actor, supplierId, contactId);
    }

    private static Task<SupplierContactView?> FindAsync(DbSession s, Actor actor, Guid supplierId, Guid contactId)
        => s.FirstAsync(Columns + " AND id = @id", Map, ("o", actor.OrganizationId), ("s", supplierId), ("id", contactId));

    private static Task ClearPrimaryAsync(DbSession s, Actor actor, Guid supplierId, Guid newPrimaryId, SupplierContactInput input)
        => input.IsPrimary
            ? s.ExecuteAsync("UPDATE procurement.supplier_contacts SET is_primary = false WHERE organization_id = @o AND supplier_id = @s AND is_primary AND id <> @id",
                ("o", actor.OrganizationId), ("s", supplierId), ("id", newPrimaryId))
            : Task.CompletedTask;

    private static Task<int> SaveAsync(DbSession s, string sql, Actor actor, Guid supplierId, Guid contactId, SupplierContactInput i, params (string, object?)[] more)
        => s.ExecuteAsync(sql, [("id", contactId), ("o", actor.OrganizationId), ("s", supplierId), ("name", i.Name), ("title", i.JobTitle), ("phone", i.Phone),
            ("email", i.Email), ("notes", i.Notes), ("primary", i.IsPrimary), .. more]);

    private static SupplierContactInput Input(SupplierContactView c) => new(c.Name, c.JobTitle, c.Phone, c.Email, c.Notes, c.IsPrimary);

    private static Dictionary<string, object?> Fields(SupplierContactInput i) => new()
    {
        ["name"] = i.Name,
        ["jobTitle"] = i.JobTitle,
        ["phone"] = i.Phone,
        ["email"] = i.Email,
        ["notes"] = i.Notes,
        ["isPrimary"] = i.IsPrimary,
    };

    private static SupplierContactView Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<string>("name")!, r.Get<string>("job_title"), r.Get<string>("phone"),
        r.Get<string>("email"), r.Get<string>("notes"), r.Get<bool>("is_primary"), r.ETag());
}
