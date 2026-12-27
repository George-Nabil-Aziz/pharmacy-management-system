using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Infrastructure.Returns;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <param name="Format"><c>Thermal80mm</c> or <c>A4</c>; the branch setting <c>DefaultReceiptFormat</c> when it is missing.</param>
/// <param name="Language"><c>ar</c> or <c>en</c>; the branch setting <c>ReceiptLanguage</c> when it is missing.</param>
public sealed record PrintInput(string? Format, string? Language);

public sealed record ReceiptTax(decimal RatePercent, decimal NetAmount, decimal TaxAmount);

/// <summary>Everything the web app needs to print an invoice; it makes the layout itself, also for a PDF.</summary>
/// <param name="CopyNumber">0 is the original.</param>
/// <param name="IsCopy">Print the "COPY" mark. Any print of a voided sale is a copy, and <see cref="SaleDetail.Void"/> asks for the "VOIDED" banner.</param>
/// <param name="TimeZone">Of the branch, for the printed date and time.</param>
/// <param name="Seller">Pharmacy and branch as they were when the sale was completed.</param>
/// <param name="Sale">Without costs; of a card reference only the last 4 characters.</param>
public sealed record Receipt(
    int CopyNumber, bool IsCopy, DateTimeOffset PrintedAt, string Format, string Language, string TimeZone, string Footer, SellerProfile Seller, SaleDetail Sale, IReadOnlyList<ReceiptTax> Taxes);

/// <summary>Everything to print the receipt of a completed return; see <see cref="Receipt"/>.</summary>
/// <param name="Return">With the number of the original invoice; without costs, of a card reference only the last 4 characters.</param>
public sealed record ReturnReceipt(
    int CopyNumber, bool IsCopy, DateTimeOffset PrintedAt, string Format, string Language, string TimeZone, string Footer, SellerProfile Seller, SalesReturnDetail Return);

/// <summary>Prints and reprints of invoices (US-06-16, US-06-17) and of returns.</summary>
public sealed class ReceiptPrinting(Db db, ISettingsReader settings, TimeProvider clock)
{
    private sealed record Layout(string Format, string Language, string Footer, string TimeZone);

    public async Task<Result<Receipt>> PrintAsync(Actor actor, Guid branchId, Guid saleId, PrintInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var layout = await LayoutAsync(actor, branchId, input, ct);
        if (!layout.IsSuccess)
        {
            return Result<Receipt>.Failure(layout.Error!);
        }

        var (format, language, footer, timeZone) = layout.Value!;
        return await db.TransactOnceAsync(request, async s =>
        {
            // The lock gives simultaneous prints different numbers.
            if (await s.ScalarAsync<string>("SELECT seller::text FROM sales.sales WHERE organization_id = @o AND branch_id = @b AND id = @id FOR UPDATE",
                ("o", actor.OrganizationId), ("b", branchId), ("id", saleId)) is not { } seller)
            {
                return Result<Receipt>.Failure(SalesErrors.SaleNotFound);
            }

            var sale = (await SaleReader.FindAsync(s, actor.OrganizationId, branchId, saleId, withCosts: false))!;
            var (copy, now) = (sale.Prints.Count, clock.GetUtcNow());
            await s.ExecuteAsync("""
                INSERT INTO sales.sale_print_records (id, organization_id, sale_id, copy_number, format, language, printed_at, printed_by)
                VALUES (@id, @o, @sale, @copy, @format, @language, @now, @u)
                """, ("id", Guid.CreateVersion7()), ("o", actor.OrganizationId), ("sale", saleId), ("copy", copy), ("format", format), ("language", language), ("now", now), ("u", actor.UserId));
            if (copy > 0)
            {
                await s.AuditAsync(actor, "SALES.RECEIPT_REPRINTED", "Sale", saleId, after: new { sale.InvoiceNumber, copyNumber = copy, format, language }, branchId: branchId);
            }

            return Result<Receipt>.Success(new Receipt(
                copy, copy > 0 || sale.Void is not null, now, format, language, timeZone, footer, JsonSerializer.Deserialize<SellerProfile>(seller, SaleRows.Json)!,
                sale with
                {
                    Payments = [.. sale.Payments.Select(p => p with { TerminalReference = p.TerminalReference?[^4..] })],
                    Returns = [.. sale.Returns.Select(r => r with { Refunds = Masked(r.Refunds) })],
                },
                [.. sale.Lines.GroupBy(l => l.TaxRatePercent).OrderByDescending(g => g.Key).Select(g => new ReceiptTax(g.Key, g.Sum(l => l.NetAmount), g.Sum(l => l.TaxAmount)))]));
        }, ct);
    }

    public async Task<Result<ReturnReceipt>> PrintReturnAsync(Actor actor, Guid branchId, Guid returnId, PrintInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var layout = await LayoutAsync(actor, branchId, input, ct);
        if (!layout.IsSuccess)
        {
            return Result<ReturnReceipt>.Failure(layout.Error!);
        }

        var (format, language, footer, timeZone) = layout.Value!;
        return await db.TransactOnceAsync(request, async s =>
        {
            // The lock gives simultaneous prints different numbers.
            if (await s.ScalarAsync<string>("SELECT s.seller::text FROM sales.sales_returns t JOIN sales.sales s ON s.id = t.sale_id WHERE t.organization_id = @o AND t.branch_id = @b AND t.id = @id FOR UPDATE OF t",
                ("o", actor.OrganizationId), ("b", branchId), ("id", returnId)) is not { } seller)
            {
                return Result<ReturnReceipt>.Failure(SalesErrors.ReturnNotFound);
            }

            var done = (await ReturnReader.FindAsync(s, actor.OrganizationId, branchId, returnId, withCosts: false))!;
            if (done.Status != "Completed")
            {
                return Result<ReturnReceipt>.Failure(SalesErrors.ReturnNotCompleted);
            }

            var (copy, now) = (done.Prints.Count, clock.GetUtcNow());
            await s.ExecuteAsync("""
                INSERT INTO sales.sales_return_print_records (id, organization_id, sales_return_id, copy_number, format, language, printed_at, printed_by)
                VALUES (@id, @o, @return, @copy, @format, @language, @now, @u)
                """, ("id", Guid.CreateVersion7()), ("o", actor.OrganizationId), ("return", returnId), ("copy", copy), ("format", format), ("language", language), ("now", now), ("u", actor.UserId));
            if (copy > 0)
            {
                await s.AuditAsync(actor, "SALES.RECEIPT_REPRINTED", "SalesReturn", returnId, after: new { done.ReturnNumber, copyNumber = copy, format, language }, branchId: branchId);
            }

            return Result<ReturnReceipt>.Success(new ReturnReceipt(
                copy, copy > 0, now, format, language, timeZone, footer, JsonSerializer.Deserialize<SellerProfile>(seller, SaleRows.Json)!,
                done with { Refunds = Masked(done.Refunds) }));
        }, ct);
    }

    private static IReadOnlyList<SaleRefund> Masked(IReadOnlyList<SaleRefund> refunds) => [.. refunds.Select(r => r with { TerminalReference = r.TerminalReference?[^4..] })];

    private async Task<Result<Layout>> LayoutAsync(Actor actor, Guid branchId, PrintInput input, CancellationToken ct)
    {
        var format = input.Format ?? await SettingAsync(PharmacySettings.DefaultReceiptFormat);
        var language = input.Language ?? await SettingAsync(PharmacySettings.ReceiptLanguage);
        var errors = new List<(string, string)>();
        if (format is not ("Thermal80mm" or "A4")) errors.Add(("format", "COMMON.VALUE_INVALID"));
        if (language is not ("ar" or "en")) errors.Add(("language", "COMMON.VALUE_INVALID"));
        if (errors.Count > 0)
        {
            return Result<Layout>.Failure(Errors.Validation([.. errors]));
        }

        var footer = await SettingAsync(language == "ar" ? PharmacySettings.ReceiptFooterAr : PharmacySettings.ReceiptFooterEn);
        return Result<Layout>.Success(new Layout(format, language, footer, actor.Branches.First(b => b.Id == branchId).TimeZone));

        Task<string> SettingAsync(Setting<string> setting) => settings.GetAsync(setting, actor.OrganizationId, branchId, ct);
    }
}
