using System.Globalization;
using System.Text;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;

/// <param name="From">First business date.</param>
/// <param name="To">Last business date.</param>
public sealed record RegisterFilter(DateOnly? From, DateOnly? To, Guid? MedicineId, string? Cursor, int? Limit);

/// <param name="Format"><c>csv</c>, or <c>pdf</c> for the entries that the web app prints, also into a PDF, as it does with receipts.</param>
/// <param name="Lang"><c>ar</c> for Arabic headers; English otherwise.</param>
public sealed record RegisterExportInput(string? Format, DateOnly? From, DateOnly? To, Guid? MedicineId, string? Lang);

/// <param name="File">The CSV file; null for <c>pdf</c>.</param>
public sealed record RegisterExport(byte[]? File, IReadOnlyList<RegisterEntry> Entries);

/// <param name="QuantityBaseUnits">Negative for a reversal.</param>
/// <param name="BalanceAfterBaseUnits">Stock of the medicine in the branch after the entry, over all batches.</param>
/// <param name="PharmacistUserId">Who completed the sale, or voided it.</param>
public sealed record RegisterEntry(
    Guid Id, string EntryNumber, string EntryType, DateTimeOffset OccurredAt, DateOnly BusinessDate, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, string? StrengthText,
    Guid BatchId, string BatchNumber, int QuantityBaseUnits, int BalanceAfterBaseUnits, Guid PatientId, string PatientName, string PrescriberName, string? PrescriberLicense,
    Guid PrescriptionId, string PrescriptionNumber, Guid SaleId, string SaleNumber, Guid PharmacistUserId, string PharmacistName, Guid? ReversesEntryId);

/// <summary>The register of controlled medicines of a branch (US-08-15). Entries are written by dispensing only and never change.</summary>
public sealed class ControlledRegister(Db db, IDocumentNumbers numbers, IPatientDirectory patients, IMedicalAccessLog accessLog)
{
    private const string Sequence = "CMR";
    private const int MaxDays = 366;
    private const int MaxLimit = 200;
    private const int MaxExportRows = 50_000;

    /// <summary>One entry per record, in their order.</summary>
    /// <returns>The entry of each dispensing record.</returns>
    internal async Task<IReadOnlyDictionary<Guid, Guid>> AddAsync(DbSession s, DispensingContext context, Guid saleId, string saleNumber, IReadOnlyList<DispensedRecord> records, Func<Task<IReadOnlyDictionary<Guid, int>>> readOnHand)
    {
        var entries = new Dictionary<Guid, Guid>();
        if (records.Count == 0)
        {
            return entries;
        }

        var items = records.Select(r => r.Batch.PrescriptionItemId).Distinct().ToArray();
        var headers = (await s.QueryAsync("""
            SELECT i.id, p.id, p.number, p.patient_id, p.prescriber_name_snapshot, p.prescriber_license_snapshot
            FROM prescriptions.prescription_items i JOIN prescriptions.prescriptions p ON p.organization_id = i.organization_id AND p.id = i.prescription_id WHERE i.organization_id = @o AND i.id = ANY(@items)
            """, r => (Item: r.GetGuid(0), Id: r.GetGuid(1), Number: r.GetString(2), Patient: r.GetGuid(3), Prescriber: r.GetString(4), License: r.Get<string>("prescriber_license_snapshot")),
            ("o", context.OrganizationId), ("items", items))).ToDictionary(h => h.Item);
        var names = await patients.FindAsync(context.OrganizationId, [.. headers.Values.Select(h => h.Patient).Distinct()], s.Transaction, s.Ct);
        await LockAsync(s, context);
        var balances = Balances([.. records.Select(r => (r.Batch.MedicineId, -r.Batch.QuantityBaseUnits))], await readOnHand());
        foreach (var (record, balance) in records.Zip(balances))
        {
            var (batch, header) = (record.Batch, headers[record.Batch.PrescriptionItemId]);
            entries[record.Id] = Guid.CreateVersion7();
            await s.ExecuteAsync("""
                INSERT INTO prescriptions.controlled_medicine_register_entries (id, organization_id, branch_id, entry_number, entry_type, occurred_at, business_date, medicine_id, medicine_name_en, medicine_name_ar, strength_text,
                    batch_id, batch_number, quantity_base_units, balance_after_base_units, patient_id, patient_name, prescriber_name, prescriber_license, prescription_id, prescription_number, sale_id, sale_number,
                    pharmacist_user_id, pharmacist_name, dispensing_record_id)
                VALUES (@id, @o, @b, @entry, 'Dispensing', @at, @date, @medicine, @nameEn, @nameAr, @strength, @batch, @batchNumber, @quantity, @balance, @patient, @patientName, @prescriber, @license, @prescription,
                    @prescriptionNumber, @sale, @saleNumber, @u, @userName, @record)
                """, ("id", entries[record.Id]), ("o", context.OrganizationId), ("b", context.BranchId), ("entry", await NextNumberAsync(s, context)), ("at", context.At), ("date", context.BusinessDate),
                ("medicine", batch.MedicineId), ("nameEn", batch.MedicineNameEn), ("nameAr", batch.MedicineNameAr), ("strength", batch.StrengthText), ("batch", batch.BatchId), ("batchNumber", batch.BatchNumber),
                ("quantity", batch.QuantityBaseUnits), ("balance", balance), ("patient", names[header.Patient].Id), ("patientName", names[header.Patient].FullName), ("prescriber", header.Prescriber), ("license", header.License),
                ("prescription", header.Id), ("prescriptionNumber", header.Number), ("sale", saleId), ("saleNumber", saleNumber), ("u", context.UserId), ("userName", context.UserName), ("record", record.Id));
        }

        return entries;
    }

    /// <summary>A compensating entry for each entry of the sale; the original ones stay as they are (BR-08-017).</summary>
    /// <param name="reversals">The compensating dispensing record of each original one.</param>
    /// <returns>The entry of each compensating record.</returns>
    internal async Task<IReadOnlyDictionary<Guid, Guid>> ReverseAsync(DbSession s, DispensingContext context, Guid saleId, IReadOnlyDictionary<Guid, Guid> reversals, Func<Task<IReadOnlyDictionary<Guid, int>>> readOnHand)
    {
        var originals = await s.QueryAsync("""
            SELECT id, dispensing_record_id, medicine_id, quantity_base_units FROM prescriptions.controlled_medicine_register_entries
            WHERE organization_id = @o AND sale_id = @sale AND entry_type = 'Dispensing' ORDER BY seq
            """, r => (Id: r.GetGuid(0), Record: r.GetGuid(1), Medicine: r.GetGuid(2), Quantity: r.GetInt32(3)), ("o", context.OrganizationId), ("sale", saleId));
        var entries = new Dictionary<Guid, Guid>();
        if (originals.Count == 0)
        {
            return entries;
        }

        await LockAsync(s, context);
        foreach (var (original, balance) in originals.Zip(Balances([.. originals.Select(e => (e.Medicine, e.Quantity))], await readOnHand())))
        {
            var record = reversals[original.Record];
            entries[record] = Guid.CreateVersion7();
            await s.ExecuteAsync("""
                INSERT INTO prescriptions.controlled_medicine_register_entries (id, organization_id, branch_id, entry_number, entry_type, occurred_at, business_date, medicine_id, medicine_name_en, medicine_name_ar, strength_text,
                    batch_id, batch_number, quantity_base_units, balance_after_base_units, patient_id, patient_name, prescriber_name, prescriber_license, prescription_id, prescription_number, sale_id, sale_number,
                    pharmacist_user_id, pharmacist_name, dispensing_record_id, reverses_entry_id)
                SELECT @id, organization_id, branch_id, @entry, 'Reversal', @at, @date, medicine_id, medicine_name_en, medicine_name_ar, strength_text, batch_id, batch_number, -quantity_base_units, @balance,
                    patient_id, patient_name, prescriber_name, prescriber_license, prescription_id, prescription_number, sale_id, sale_number, @u, @userName, @record, id
                FROM prescriptions.controlled_medicine_register_entries WHERE organization_id = @o AND id = @original
                """, ("id", entries[record]), ("o", context.OrganizationId), ("entry", await NextNumberAsync(s, context)), ("at", context.At), ("date", context.BusinessDate), ("balance", balance),
                ("u", context.UserId), ("userName", context.UserName), ("record", record), ("original", original.Id));
        }

        return entries;
    }

    public async Task<Result<CursorPage<RegisterEntry>>> ListAsync(BranchAccess access, RegisterFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(filter);
        var errors = new FieldErrors();
        long cursor = 0;
        errors.AddIf(filter.Limit is < 1 or > MaxLimit, "limit", "COMMON.OUT_OF_RANGE");
        errors.AddIf(!string.IsNullOrEmpty(filter.Cursor) && !long.TryParse(filter.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out cursor), "cursor", "COMMON.CURSOR_INVALID");
        if ((CheckRange(filter.From, filter.To) ?? errors.ToError()) is { } invalid)
        {
            return Result<CursorPage<RegisterEntry>>.Failure(invalid);
        }

        var limit = filter.Limit ?? 50;
        return await db.TransactAsync(async s =>
        {
            var rows = await ReadAsync(s, access, filter.From!.Value, filter.To!.Value, filter.MedicineId, cursor, limit + 1);
            var shown = rows.Take(limit).Select(r => r.Entry).ToList();
            return await LogAsync(s, access, shown) is { } error
                ? Result<CursorPage<RegisterEntry>>.Failure(error)
                : Result<CursorPage<RegisterEntry>>.Success(new CursorPage<RegisterEntry>(shown, rows.Count > limit ? rows[limit - 1].Position.ToString(CultureInfo.InvariantCulture) : null));
        }, ct);
    }

    /// <summary>The whole period, for a file or for paper. A CSV file has a byte order mark, so that Excel reads the Arabic text. Audited, or refused.</summary>
    public async Task<Result<RegisterExport>> ExportAsync(BranchAccess access, RegisterExportInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        if (input.Format is not ("csv" or "pdf") || CheckRange(input.From, input.To) is not null)
        {
            return Result<RegisterExport>.Failure(CheckRange(input.From, input.To) ?? Errors.Validation(("format", "COMMON.VALUE_INVALID")));
        }

        return await db.TransactAsync(async s =>
        {
            var rows = await ReadAsync(s, access, input.From!.Value, input.To!.Value, input.MedicineId, 0, MaxExportRows + 1);
            if (rows.Count > MaxExportRows)
            {
                return Result<RegisterExport>.Failure(PrescriptionErrors.RegisterRangeTooLarge);
            }

            if (await LogAsync(s, access, rows.Select(r => r.Entry)) is { } error)
            {
                return Result<RegisterExport>.Failure(error);
            }

            await s.AuditAsync(access.Actor, "PRESCRIPTIONS.CONTROLLED_REGISTER_EXPORTED", "Branch", access.BranchId,
                after: new { input.From, input.To, input.MedicineId, input.Format, rowCount = rows.Count }, branchId: access.BranchId);
            if (input.Format == "pdf")
            {
                return Result<RegisterExport>.Success(new RegisterExport(null, [.. rows.Select(r => r.Entry)]));
            }

            var csv = new StringBuilder(Csv.Line(input.Lang == "ar"
                ? ["رقم القيد", "النوع", "تاريخ العمل", "الوقت (UTC)", "الدواء", "التركيز", "رقم التشغيلة", "الكمية", "الرصيد بعد القيد", "المريض", "الطبيب", "رقم ترخيص الطبيب", "رقم الروشتة", "رقم الفاتورة", "الصيدلي"]
                : ["Entry number", "Type", "Business date", "Time (UTC)", "Medicine", "Strength", "Batch", "Quantity", "Balance after", "Patient", "Prescriber", "Prescriber license", "Prescription", "Invoice", "Pharmacist"]));
            foreach (var (_, e) in rows)
            {
                csv.Append(Csv.Line(e.EntryNumber, e.EntryType, e.BusinessDate, e.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    input.Lang == "ar" ? e.MedicineNameAr ?? e.MedicineNameEn : e.MedicineNameEn, e.StrengthText, e.BatchNumber, e.QuantityBaseUnits, e.BalanceAfterBaseUnits, e.PatientName, e.PrescriberName, e.PrescriberLicense,
                    e.PrescriptionNumber, e.SaleNumber, e.PharmacistName));
            }

            return Result<RegisterExport>.Success(new RegisterExport([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())], []));
        }, ct);
    }

    /// <summary>VR-08-040: both dates, in order, at most 366 days apart.</summary>
    internal static Error? CheckRange(DateOnly? from, DateOnly? to)
    {
        var errors = new FieldErrors();
        errors.AddIf(from is null, "from", "COMMON.REQUIRED");
        errors.AddIf(to is null, "to", "COMMON.REQUIRED");
        return errors.ToError() ?? (from > to || to!.Value.DayNumber - from!.Value.DayNumber > MaxDays ? PrescriptionErrors.RegisterRangeTooLarge : null);
    }

    /// <summary>An entry says which medicine a patient got, so every patient of the answer gets one row in the access log (BR-G-29).</summary>
    private async Task<Error?> LogAsync(DbSession s, BranchAccess access, IEnumerable<RegisterEntry> entries)
    {
        foreach (var patientId in entries.Select(e => e.PatientId).Distinct())
        {
            if (await access.LogAsync(s, accessLog, patientId) is { } error)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>
    /// One writer at a time in a branch, until its transaction ends. Whoever comes next then reads the stock with everything the
    /// one before posted, so each balance continues the previous one. The locks of the batches do not do that: a void can give
    /// back to a batch that a sale did not lock. It is taken after the batches and the invoice number, and only the number of
    /// the register follows it, so it cannot deadlock. Not the row of the number itself, because each year has its own.
    /// </summary>
    private static Task<int> LockAsync(DbSession s, DispensingContext context)
        => s.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('prescriptions.controlled-register:' || @b::text, 0))", ("b", context.BranchId));

    private Task<string> NextNumberAsync(DbSession s, DispensingContext context)
        => numbers.NextAsync(s.Transaction!, context.OrganizationId, context.BranchId, context.BranchCode, Sequence, context.BusinessDate.Year, s.Ct);

    /// <summary>The stock after each movement. All movements are posted already, so it is counted back from the present stock.</summary>
    private static int[] Balances(IReadOnlyList<(Guid Medicine, int Change)> movements, IReadOnlyDictionary<Guid, int> onHand)
        => [.. movements.Select((m, i) => onHand[m.Medicine] - movements.Skip(i + 1).Where(later => later.Medicine == m.Medicine).Sum(later => later.Change))];

    private static Task<List<(long Position, RegisterEntry Entry)>> ReadAsync(DbSession s, BranchAccess access, DateOnly from, DateOnly to, Guid? medicineId, long after, int limit)
        => s.QueryAsync("""
            SELECT * FROM prescriptions.controlled_medicine_register_entries
            WHERE organization_id = @o AND branch_id = @b AND business_date BETWEEN @from AND @to AND (@medicine::uuid IS NULL OR medicine_id = @medicine) AND seq > @after ORDER BY seq LIMIT @limit
            """, r => (r.Get<long>("seq"), Map(r)), ("o", access.Actor.OrganizationId), ("b", access.BranchId), ("from", from), ("to", to), ("medicine", medicineId), ("after", after), ("limit", limit));

    private static RegisterEntry Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<string>("entry_number")!, r.Get<string>("entry_type")!, r.Get<DateTimeOffset>("occurred_at"), r.Get<DateOnly>("business_date"), r.Get<Guid>("medicine_id"),
        r.Get<string>("medicine_name_en")!, r.Get<string>("medicine_name_ar"), r.Get<string>("strength_text"), r.Get<Guid>("batch_id"), r.Get<string>("batch_number")!, r.Get<int>("quantity_base_units"),
        r.Get<int>("balance_after_base_units"), r.Get<Guid>("patient_id"), r.Get<string>("patient_name")!, r.Get<string>("prescriber_name")!, r.Get<string>("prescriber_license"),
        r.Get<Guid>("prescription_id"), r.Get<string>("prescription_number")!, r.Get<Guid>("sale_id"), r.Get<string>("sale_number")!, r.Get<Guid>("pharmacist_user_id"), r.Get<string>("pharmacist_name")!, r.Get<Guid?>("reverses_entry_id"));
}
