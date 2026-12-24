using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Reordering;

/// <summary>
/// Notices medicines that fell below their reorder level and notifies once (US-04-16, US-10-09). It looks at the balances
/// themselves, so it also sees stock that expired without any movement.
/// </summary>
public sealed class LowStockJob(Db db, StockBranches branches, ReorderLevels levels, ISettingsReader settings, ICatalogQueries catalog, IDomainEventPublisher events) : IBackgroundJob
{
    public string Name => "inventory.low-stock-scan";

    /// <summary>Less than the 30 seconds between two rounds of the scheduler: every round, so a sale is noticed within a minute (NFR-04-008).</summary>
    public TimeSpan Interval => TimeSpan.FromSeconds(20);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var branch in await branches.ActiveAsync(cancellationToken))
        {
            await ScanAsync(branch, cancellationToken);
        }
    }

    private async Task ScanAsync(StockBranch branch, CancellationToken ct)
    {
        var context = branch.Context;
        var current = await levels.ReadAsync(context.OrganizationId, context.BranchId, ct);
        var notify = await settings.GetAsync(PharmacySettings.LowStockNotificationsEnabled, context.OrganizationId, context.BranchId, ct);
        await db.TransactAsync(async s =>
        {
            var low = (await ReorderLevels.FindLowAsync(s, context, current)).ToDictionary(l => l.Level.MedicineId);
            (string, object?)[] parameters = [("o", context.OrganizationId), ("b", context.BranchId), ("low", low.Keys.ToArray()), ("at", context.At.UtcDateTime)];
            await s.ExecuteAsync("DELETE FROM inventory.low_stock WHERE organization_id = @o AND branch_id = @b AND medicine_id <> ALL(@low)", parameters);

            // Only the run that inserts the row notifies, also when two runs overlap.
            var fallen = await s.QueryAsync("""
                INSERT INTO inventory.low_stock (organization_id, branch_id, medicine_id, since) SELECT @o, @b, m, @at FROM unnest(@low) AS n (m) ORDER BY m ON CONFLICT DO NOTHING RETURNING medicine_id
                """, r => low[r.GetGuid(0)], parameters);
            if (notify && fallen.Count > 0)
            {
                var medicines = await catalog.GetMedicinesAsync(context.OrganizationId, null, [.. fallen.Select(l => l.Level.MedicineId)], s.Transaction, s.Ct);
                foreach (var (level, sellable) in fallen)
                {
                    var medicine = medicines[level.MedicineId];
                    await events.PublishAsync(new NotificationRequested(s.Transaction!, context.OrganizationId, context.BranchId, NotificationType.LowStock,
                        new Dictionary<string, object?> { ["medicineName"] = new { en = medicine.TradeNameEn, ar = medicine.TradeNameAr }, ["sellableQty"] = sellable, ["reorderMin"] = level.Min },
                        "Medicine", medicine.Id, $"LOW_STOCK:{context.BranchId}:{medicine.Id}"), s.Ct);
                }
            }

            return Result.Success();
        }, ct);
    }
}
