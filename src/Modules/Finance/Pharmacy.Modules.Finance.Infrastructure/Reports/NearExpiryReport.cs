using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="Section"><c>Expired</c> or <c>NearExpiry</c>.</param>
/// <param name="DaysToExpiry">0 or negative when it has expired.</param>
/// <param name="CostValue">What was paid for it.</param>
/// <param name="RetailValue">What it would bring at the price of today, with tax when the prices include it.</param>
public sealed record ExpiryRow(
    string Section,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BatchRef? Batch,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MedicineRef? Medicine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DaysToExpiry,
    long OnHand, decimal CostValue, decimal RetailValue);

/// <summary>Stock that has expired or expires soon (US-09-10, FR-09-028).</summary>
public sealed class NearExpiryReport(ReportRunner reports, IStockOnHand stock, ICatalogQueries catalog, ISettingsReader settings)
{
    private const string Expired = "Expired";
    private const string NearExpiry = "NearExpiry";

    private static readonly ReportDefinition<ExpiryRow> Definition = new("near-expiry", false,
    [
        new("section", "Section", "القسم", r => r.Section),
        .. Group.MedicineColumns<ExpiryRow>(r => r.Medicine),
        new("batchNumber", "Batch", "رقم التشغيلة", r => r.Batch?.BatchNumber),
        new("expiryDate", "Expiry date", "تاريخ الانتهاء", r => r.Batch?.ExpiryDate),
        new("daysToExpiry", "Days to expiry", "أيام حتى الانتهاء", r => r.DaysToExpiry),
        new("class", "Class", "الحالة", r => r.Batch?.Class),
        new("onHand", "On hand", "الرصيد", r => r.OnHand),
        new("costValue", "Cost value", "القيمة بالتكلفة", r => r.CostValue),
        new("retailValue", "Retail value", "القيمة بسعر البيع", r => r.RetailValue),
    ]);

    /// <param name="days">1 to 730; without it the near-expiry threshold of the branch.</param>
    public Task<IResult> RunAsync(HttpContext http, Guid branchId, ReportQuery query, int? days, CancellationToken ct)
        => reports.RunAsync(http, branchId, query, Definition, days is < 1 or > 730 ? [("days", ReportErrors.InvalidExpiryWindow)] : [], async (scope, token) =>
        {
            var until = scope.Today.AddDays(days ?? await settings.GetAsync(PharmacySettings.NearExpiryThresholdDays, scope.OrganizationId, scope.BranchId, token));
            var batches = (await stock.GetAsync(scope.OrganizationId, scope.BranchId, token)).Where(b => b.ExpiryDate <= until).ToList();
            var medicines = await catalog.GetMedicinesAsync(scope.OrganizationId, scope.BranchId, [.. batches.Select(b => b.MedicineId).Distinct()], null, token);
            List<ExpiryRow> rows = [.. batches.Select(b => // in the order of their expiry, so the expired ones come first
            {
                var medicine = medicines[b.MedicineId];
                return new ExpiryRow(b.ExpiryDate <= scope.Today ? Expired : NearExpiry, BatchRef.Of(b), MedicineRef.Of(medicine), b.ExpiryDate.DayNumber - scope.Today.DayNumber, b.OnHand, b.Value,
                    Figures.RetailValue(b.OnHand, b.PackPrice ?? medicine.PackPrice, medicine.PackSize));
            })];
            var (expired, near) = (Sum(Expired), Sum(NearExpiry));
            return new ReportResult<ExpiryRow>(rows, new { expired, nearExpiry = near }, [new("Total expired", "إجمالي المنتهي", expired), new("Total near expiry", "إجمالي قريب الانتهاء", near)]);

            ExpiryRow Sum(string section)
            {
                var of = rows.Where(r => r.Section == section).ToList();
                return new ExpiryRow(section, null, null, null, of.Sum(r => r.OnHand), of.Sum(r => r.CostValue) + 0.00m, of.Sum(r => r.RetailValue) + 0.00m);
            }
        }, ct);
}
