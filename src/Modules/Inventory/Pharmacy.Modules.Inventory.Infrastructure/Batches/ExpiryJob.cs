using System.Globalization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Batches;

/// <summary>
/// Sets the status of batches that expired and tells the branch in the morning which batches expired or come near their
/// expiry (US-04-15, US-10-09). It runs all day; a run without anything new changes nothing. No sale relies on it.
/// </summary>
public sealed class ExpiryJob(Db db, StockBranches branches, ISettingsReader settings, IDomainEventPublisher events) : IBackgroundJob
{
    private static readonly TimeOnly Morning = new(6, 0);

    public string Name => "inventory.expiry";

    public TimeSpan Interval => TimeSpan.FromMinutes(30);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var branch in await branches.ActiveAsync(cancellationToken))
        {
            var context = branch.Context;
            await db.TransactAsync(async s =>
            {
                await s.ExecuteAsync("""
                    UPDATE inventory.batches SET status = 'Expired'
                    WHERE organization_id = @o AND branch_id = @b AND expiry_date <= @today AND status IN ('Active', 'Depleted') AND quarantined_at IS NULL
                    """, ("o", context.OrganizationId), ("b", context.BranchId), ("today", context.BusinessDate));
                return Result.Success();
            }, cancellationToken);

            // Batches stay unreported while the setting is off, so nothing is missed when it is turned on again.
            if (branch.LocalTime >= Morning && await settings.GetAsync(PharmacySettings.ExpiryNotificationsEnabled, context.OrganizationId, context.BranchId, cancellationToken))
            {
                var nearDays = await settings.GetAsync(PharmacySettings.NearExpiryThresholdDays, context.OrganizationId, context.BranchId, cancellationToken);
                await ReportAsync(context, NotificationType.ExpiredDetected, "expired_reported_on", "b.expiry_date <= @today", nearDays, cancellationToken);
                await ReportAsync(context, NotificationType.NearExpiry, "near_expiry_reported_on", "b.expiry_date > @today AND b.expiry_date <= @near", nearDays, cancellationToken);
            }
        }
    }

    /// <summary>One notification a day about the batches with stock that were not reported before, also those of days on which the job did not run. A report in the future comes from a clock that was wrong then.</summary>
    private Task<Result> ReportAsync(StockContext context, string type, string reportedOn, string isDue, int nearDays, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            (string, object?)[] parameters = [("o", context.OrganizationId), ("b", context.BranchId), ("today", context.BusinessDate), ("near", context.BusinessDate.AddDays(nearDays)), ("type", type)];
            if (await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM inventory.expiry_notices WHERE organization_id = @o AND branch_id = @b AND type = @type AND business_date = @today)", parameters))
            {
                return Result.Success();
            }

            var values = await s.QueryAsync($"""
                UPDATE inventory.batches b SET {reportedOn} = @today FROM inventory.batch_balances l
                WHERE l.batch_id = b.id AND b.organization_id = @o AND b.branch_id = @b AND (b.{reportedOn} IS NULL OR b.{reportedOn} > @today) AND l.on_hand > 0 AND {isDue} RETURNING round(l.on_hand * b.unit_cost, 2) -- for each batch, as in the reports
                """, r => r.GetDecimal(0), parameters);
            if (values.Count > 0)
            {
                // Another run was faster: its notice is out, so what only this run found waits for tomorrow.
                if (await s.ExecuteAsync("INSERT INTO inventory.expiry_notices (organization_id, branch_id, type, business_date) VALUES (@o, @b, @type, @today) ON CONFLICT DO NOTHING", parameters) == 0)
                {
                    return Result.Failure(Errors.Concurrency);
                }

                await events.PublishAsync(new NotificationRequested(s.Transaction!, context.OrganizationId, context.BranchId, type,
                    new Dictionary<string, object?>
                    {
                        ["batchCount"] = values.Count,
                        ["valuation"] = values.Sum().ToString("0.00", CultureInfo.InvariantCulture),
                        ["businessDate"] = context.BusinessDate,
                    }), s.Ct);
            }

            return Result.Success();
        }, ct);
}
