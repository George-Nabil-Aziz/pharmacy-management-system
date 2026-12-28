using System.Globalization;
using System.Text;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payables;

/// <param name="BranchId">Without it all branches of the user together.</param>
/// <param name="From">First business date.</param>
public sealed record StatementFilter(Guid? BranchId, DateOnly? From, DateOnly? To, string? Cursor, int? Limit);

/// <param name="DocumentId">The invoice, payment or return; null for an opening balance.</param>
/// <param name="Number">Of the document, or the reference of an opening balance.</param>
/// <param name="Debit">The pharmacy owes less.</param>
/// <param name="Credit">The pharmacy owes more.</param>
/// <param name="Balance">What the pharmacy owes after this entry; negative when the supplier owes the pharmacy.</param>
public sealed record StatementEntry(Guid Id, DateOnly BusinessDate, string Type, Guid BranchId, string BranchName, Guid? DocumentId, string? Number, decimal Debit, decimal Credit, decimal Balance);

/// <param name="OpeningBalance">Owed before the first date of the period.</param>
/// <param name="ClosingBalance">Owed after its last date.</param>
/// <param name="HasEntries">Whether the account has any entry, also outside the period. Without one an opening balance can be recorded.</param>
public sealed record StatementPage(decimal OpeningBalance, decimal TotalDebit, decimal TotalCredit, decimal ClosingBalance, bool HasEntries, IReadOnlyList<StatementEntry> Items, string? NextCursor);

/// <summary>The account of a supplier: every entry by date, with the balance after it (US-05-20, FR-05-050).</summary>
public sealed class SupplierStatement(Db db, IBranchDirectory branches)
{
    private const int MaxLimit = 200;
    private const int MaxExportRows = 5000;

    private const string Scope = "FROM procurement.supplier_ledger_entries WHERE organization_id = @o AND supplier_id = @supplier AND (@branches::uuid[] IS NULL OR branch_id = ANY(@branches))";

    private static readonly Error BranchNotFound = new("ORG.BRANCH_NOT_FOUND", "The branch was not found.", ErrorKind.NotFound);
    private static readonly Error BranchDenied = new("IDENTITY.BRANCH_ACCESS_DENIED", "You are not assigned to this branch.", ErrorKind.Forbidden);
    private static readonly Error ExportDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to export.", ErrorKind.Forbidden);
    private static readonly Error TooLarge = new("REPORTS.RANGE_REQUIRES_EXPORT", "The statement is too large. Choose a shorter period.", ErrorKind.Unprocessable);

    /// <summary>Entries of one day are in the order in which they were recorded.</summary>
    private sealed record Position(DateOnly Date, long Seq)
    {
        private const string Format = "yyyyMMdd";

        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Date.ToString(Format, CultureInfo.InvariantCulture)}-{Seq}");

        public static bool TryParse(string text, out Position? position)
        {
            position = text.Split('-') is [var date, var seq] && DateOnly.TryParseExact(date, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && long.TryParse(seq, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? new Position(day, number) : null;
            return position is not null;
        }
    }

    public Task<Result<StatementPage>> GetAsync(Actor actor, Guid supplierId, StatementFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Limit is < 1 or > MaxLimit
            ? Task.FromResult(Result<StatementPage>.Failure(Errors.Validation(("limit", "COMMON.OUT_OF_RANGE"))))
            : ReadAsync(actor, supplierId, filter, filter.Limit ?? 50, ct);
    }

    /// <summary>The whole period as a CSV file with a byte order mark, so that Excel reads the Arabic text.</summary>
    public async Task<Result<byte[]>> ExportAsync(Actor actor, Guid supplierId, StatementFilter filter, bool arabic, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        if (!actor.Can("reports.export"))
        {
            return Result<byte[]>.Failure(ExportDenied);
        }

        var read = await ReadAsync(actor, supplierId, filter with { Cursor = null }, MaxExportRows, ct);
        if (!read.IsSuccess)
        {
            return Result<byte[]>.Failure(read.Error!);
        }

        var statement = read.Value!;
        var tooLarge = statement.NextCursor is not null;
        await db.TransactAsync(async s =>
        {
            await s.AuditAsync(actor, "FINANCE.REPORT_EXPORTED", "Supplier", supplierId, branchId: filter.BranchId,
                after: new { report = "supplier-statement", parameters = new { filter.BranchId, filter.From, filter.To }, format = "csv", rowCount = statement.Items.Count, outcome = tooLarge ? "TooManyRows" : "Completed" });
            return Result.Success();
        }, ct);
        if (tooLarge)
        {
            return Result<byte[]>.Failure(TooLarge);
        }

        var csv = new StringBuilder(Csv.Line(arabic
            ? ["التاريخ", "النوع", "رقم المستند", "الفرع", "مدين (يقلل المستحق)", "دائن (يزيد المستحق)", "المستحق للمورد"]
            : ["Date", "Type", "Document number", "Branch", "Debit (we owe less)", "Credit (we owe more)", "Balance owed to the supplier"]));
        csv.Append(Csv.Line(filter.From, arabic ? "رصيد أول المدة" : "Balance before the period", null, null, null, null, statement.OpeningBalance));
        foreach (var entry in statement.Items)
        {
            csv.Append(Csv.Line(entry.BusinessDate, TypeName(entry.Type, arabic), entry.Number, entry.BranchName, entry.Debit, entry.Credit, entry.Balance));
        }

        csv.Append(Csv.Line(filter.To, arabic ? "رصيد آخر المدة" : "Balance after the period", null, null, statement.TotalDebit, statement.TotalCredit, statement.ClosingBalance));
        return Result<byte[]>.Success([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())]);
    }

    private static string TypeName(string type, bool arabic) => Enum.Parse<LedgerEntryType>(type) switch
    {
        LedgerEntryType.OpeningBalance => arabic ? "رصيد افتتاحي" : "Opening balance",
        LedgerEntryType.Invoice => arabic ? "فاتورة مورد" : "Supplier invoice",
        LedgerEntryType.InvoiceCancellation => arabic ? "إلغاء فاتورة" : "Invoice cancelled",
        LedgerEntryType.Payment => arabic ? "دفعة للمورد" : "Payment",
        LedgerEntryType.PaymentReversal => arabic ? "عكس دفعة" : "Payment reversed",
        _ => arabic ? "مرتجع للمورد" : "Return to the supplier",
    };

    private async Task<Result<StatementPage>> ReadAsync(Actor actor, Guid supplierId, StatementFilter filter, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        Position? after = null;
        var errors = new List<(string, string)>();
        if (filter.From > filter.To) errors.Add(("from", "COMMON.OUT_OF_RANGE"));
        if (!string.IsNullOrEmpty(filter.Cursor) && !Position.TryParse(filter.Cursor, out after)) errors.Add(("cursor", "COMMON.CURSOR_INVALID"));
        if (errors.Count > 0)
        {
            return Result<StatementPage>.Failure(Errors.Validation([.. errors]));
        }

        if (filter.BranchId is { } branchId && !actor.HasBranch(branchId))
        {
            return Result<StatementPage>.Failure(actor.OrganizationBranchIds.Contains(branchId) ? BranchDenied : BranchNotFound);
        }

        Guid[]? scope = filter.BranchId is { } one ? [one] : actor.AllBranches ? null : [.. actor.Branches.Select(b => b.Id)];
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("supplier", supplierId), ("branches", scope), ("from", filter.From), ("to", filter.To), ("afterDate", after?.Date), ("afterSeq", after?.Seq ?? 0), ("limit", limit + 1),
        ];
        var branchNames = (await branches.ListAsync(actor.OrganizationId, ct)).ToDictionary(b => b.Id, b => b.Name);
        return await db.TransactAsync(async s =>
        {
            await s.ExecuteAsync(ReceiptReader.OneSnapshot);
            if (!await SupplierService.ExistsAsync(s, actor.OrganizationId, supplierId))
            {
                return Result<StatementPage>.Failure(SupplierService.NotFound);
            }

            var totals = (await s.FirstAsync($"""
                SELECT COALESCE(sum(credit - debit) FILTER (WHERE business_date < @from), 0) AS opening,
                    COALESCE(sum(debit) FILTER (WHERE (@from::date IS NULL OR business_date >= @from) AND (@to::date IS NULL OR business_date <= @to)), 0) AS debit,
                    COALESCE(sum(credit) FILTER (WHERE (@from::date IS NULL OR business_date >= @from) AND (@to::date IS NULL OR business_date <= @to)), 0) AS credit,
                    COALESCE(sum(credit - debit) FILTER (WHERE (business_date, seq) <= (@afterDate::date, @afterSeq)), 0) AS reached, count(*) > 0 AS any
                {Scope}
                """, r => new { Opening = r.GetDecimal(0), Debit = r.GetDecimal(1), Credit = r.GetDecimal(2), Reached = r.GetDecimal(3), Any = r.GetBoolean(4) }, parameters))!;
            var rows = await s.QueryAsync($"""
                SELECT id, business_date, entry_type, branch_id, source_document_id, document_number, debit, credit, seq {Scope}
                    AND (@from::date IS NULL OR business_date >= @from) AND (@to::date IS NULL OR business_date <= @to) AND (@afterDate::date IS NULL OR (business_date, seq) > (@afterDate, @afterSeq))
                ORDER BY business_date, seq LIMIT @limit
                """, r => (Entry: Map(r, branchNames), Seq: r.Get<long>("seq")), parameters);

            var balance = after is null ? totals.Opening : totals.Reached;
            var items = new List<StatementEntry>();
            foreach (var (entry, _) in rows.Take(limit))
            {
                balance += entry.Credit - entry.Debit;
                items.Add(entry with { Balance = balance });
            }

            return Result<StatementPage>.Success(new StatementPage(totals.Opening, totals.Debit, totals.Credit, totals.Opening + totals.Credit - totals.Debit, totals.Any, items,
                rows.Count > limit ? new Position(items[^1].BusinessDate, rows[limit - 1].Seq).ToString() : null));
        }, ct);
    }

    private static StatementEntry Map(NpgsqlDataReader r, Dictionary<Guid, string> branchNames) => new(
        r.Get<Guid>("id"), r.Get<DateOnly>("business_date"), r.Get<string>("entry_type")!, r.Get<Guid>("branch_id"), branchNames[r.Get<Guid>("branch_id")], r.Get<Guid?>("source_document_id"),
        r.Get<string>("document_number"), r.Get<decimal>("debit"), r.Get<decimal>("credit"), 0);
}
