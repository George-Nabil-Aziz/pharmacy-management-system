using System.Data.Common;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Pricing;

/// <summary>The manager override sent with a cart. Cart id and percentage are the ones whose hash the manager approved.</summary>
public sealed record DiscountOverrideInput(Guid? OverrideId, Guid? CartId, decimal? ApprovedDiscountPercent);

/// <summary>Discount limits per role and manager overrides above them (BR-06-009, US-06-07).</summary>
public sealed class DiscountApprovals(IManagerOverrides overrides, ISettingsReader settings)
{
    internal const string Permission = "sales.discounts.override";

    /// <summary>Reads on its own connection: call it before opening the transaction.</summary>
    public Task<IReadOnlyDictionary<string, decimal>> LimitsAsync(Actor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return settings.GetAsync(PharmacySettings.RoleDiscountLimits, actor.OrganizationId, null, ct);
    }

    /// <summary>
    /// Succeeds without a value when the discount is within the user's own limit; the override then stays unused. Above it,
    /// the override is used up for <paramref name="saleId"/> in the caller's transaction, which must roll back on failure.
    /// </summary>
    public async Task<Result<ApprovedOverride?>> ApproveAsync(
        DbTransaction transaction, Actor actor, Guid branchId, decimal discountPercent, DiscountOverrideInput input,
        IReadOnlyDictionary<string, decimal> limits, Guid saleId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (discountPercent <= DiscountLimits.For(actor.Roles, limits, actor.CustomRoleDiscountPercent))
        {
            return Result<ApprovedOverride?>.Success(null);
        }

        if (input.OverrideId is not { } overrideId)
        {
            return Result<ApprovedOverride?>.Failure(SalesErrors.DiscountLimitExceeded);
        }

        // More than 2 decimals would be rounded away in the hash.
        if (input is not { CartId: { } cartId, ApprovedDiscountPercent: { } percent } || percent < discountPercent || percent > 100 || decimal.Round(percent, 2) != percent)
        {
            return Result<ApprovedOverride?>.Failure(SalesErrors.OverrideInvalid);
        }

        var approved = await overrides.ConsumeAsync(transaction, new OverrideUse(
            overrideId, actor.OrganizationId, branchId, actor.UserId, Permission, OverrideContexts.DiscountAboveLimit,
            DiscountOverrideContext.Hash(cartId, percent), "Sale", saleId, actor.CorrelationId), ct);
        return approved is not null && percent <= DiscountLimits.For(approved.ApproverRoles, limits, approved.ApproverCustomDiscountPercent)
            ? Result<ApprovedOverride?>.Success(approved)
            : Result<ApprovedOverride?>.Failure(SalesErrors.OverrideInvalid);
    }
}
