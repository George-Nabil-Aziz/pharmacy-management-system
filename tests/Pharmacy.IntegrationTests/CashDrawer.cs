using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;

namespace Pharmacy.IntegrationTests;

/// <summary>An open cash session of a user, with the calls of the API and movements as sales write them.</summary>
public sealed record CashDrawer(TestUser User, Guid BranchId, Guid Id)
{
    public string Url => $"{Sessions(BranchId)}/{Id}";

    private TestPharmacy Pharmacy => User.Pharmacy;

    public static string Sessions(Guid branchId) => $"/api/v1/branches/{branchId}/cash-sessions";

    public static string NewKey() => Guid.NewGuid().ToString();

    public static async Task<CashDrawer> OpenAsync(TestUser user, decimal openingFloat = 0)
    {
        var opened = await user.PostAsync(Sessions(user.Pharmacy.BranchId), new { openingFloat }, key: NewKey());
        return opened.Status == 201 ? new CashDrawer(user, user.Pharmacy.BranchId, opened.Id) : throw new InvalidOperationException(opened.Text);
    }

    public Task<ApiResponse> CloseAsync(decimal? countedCash, string? varianceNote = null, object? denominations = null, TestUser? by = null)
        => (by ?? User).PostAsync($"{Url}/close", new { countedCash, varianceNote, denominations }, key: NewKey());

    public Task<ApiResponse> ForceCloseAsync(TestUser by, decimal? countedCash, string? reason = "Cashier left at end of shift", string? varianceNote = null)
        => by.PostAsync($"{Url}/force-close", new { countedCash, reason, varianceNote }, key: NewKey());

    public Task<ApiResponse> MoveAsync(TestUser by, string type, decimal? amount, string? reasonCategory = "Other", string? note = "Change coins added", string? key = null)
        => by.PostAsync($"{Url}/movements", new { type, amount, reasonCategory, note }, key: key ?? NewKey());

    public Task<decimal> LedgerSumAsync() => Pharmacy.ScalarAsync<decimal>("SELECT sum(amount) FROM sales.cash_movements WHERE cash_session_id = @s", ("s", Id));

    /// <summary>Appends a movement the way sales, voids and refunds do: in their own transaction, which can do other work in between.</summary>
    public async Task<Result> SellAsync(decimal amount, CashMovementType type = CashMovementType.SaleCash, Func<Task>? whileLocked = null, TestUser? by = null)
    {
        var services = Pharmacy.Factory.Services;
        var id = (by ?? User).Id;
        var actor = new Actor(id, Pharmacy.OrganizationId, Guid.NewGuid(), "Test", new HashSet<string>(), new HashSet<string>(), false, [new ActorBranch(BranchId, "CAI01", "Main", "Africa/Cairo", true)], false, "test");
        return await services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            var session = await CashLedger.LockOpenAsync(s, actor, BranchId, Id, ownOnly: true);
            if (!session.IsSuccess) return Result.Failure(session.Error!);
            if (whileLocked is not null) await whileLocked();
            await services.GetRequiredService<CashLedger>().AppendAsync(s, actor, session.Value!, new CashMovement(type, amount, "Sale", Guid.CreateVersion7()));
            return Result.Success();
        });
    }
}
