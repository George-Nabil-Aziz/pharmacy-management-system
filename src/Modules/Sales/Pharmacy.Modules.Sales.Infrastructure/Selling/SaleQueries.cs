using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>Completed sales of a branch (US-06-18, US-06-19).</summary>
public sealed class SaleQueries(Db db)
{
    private static readonly Error CostsDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to see costs.", ErrorKind.Forbidden);

    /// <param name="include"><c>costs</c> asks for the costs explicitly and is refused without the permission; otherwise they are just left out.</param>
    public async Task<Result<SaleDetail>> GetAsync(Actor actor, Guid branchId, Guid saleId, string? include, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var withCosts = actor.Can("sales.sales.read-cost");
        if (include == "costs" && !withCosts)
        {
            return Result<SaleDetail>.Failure(CostsDenied);
        }

        await using var s = await db.OpenAsync(ct);
        var sale = await SaleReader.FindAsync(s, actor.OrganizationId, branchId, saleId, withCosts);
        return sale is null ? Result<SaleDetail>.Failure(SalesErrors.SaleNotFound) : Result<SaleDetail>.Success(sale);
    }
}
