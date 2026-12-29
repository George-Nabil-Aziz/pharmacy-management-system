using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Finance.Infrastructure.Expenses;

/// <param name="PaymentSource"><c>CashDrawer</c>: the money comes from the own open cash session of the user. <c>External</c>: from elsewhere.</param>
public sealed record ExpenseInput(Guid? ExpenseCategoryId, decimal? Amount, DateOnly? ExpenseDate, string? PaymentMethod, string? PaymentSource, string? Description, string? ReferenceNumber)
{
    public const string Drawer = "CashDrawer";

    internal static readonly string[] Methods = ["Cash", "Card", "BankTransfer", "MobileWallet", "Other"];
    internal static readonly string[] Sources = [Drawer, "External"];

    internal bool FromDrawer => PaymentSource == Drawer;

    /// <summary>The expense with trimmed texts, or every field error (VR-09-015 to VR-09-019).</summary>
    internal Result<ExpenseInput> Validate(DateOnly today, int backdateDays)
    {
        var (description, reference) = (Clean(Description), Clean(ReferenceNumber));
        var errors = new List<(string Field, string Code)>();
        if (ExpenseCategoryId is null) errors.Add(("expenseCategoryId", "COMMON.REQUIRED"));
        if (Amount is not { } amount || amount <= 0 || amount > 9_999_999.99m || decimal.Round(amount, 2) != amount) errors.Add(("amount", ExpenseErrors.AmountInvalid));
        if (ExpenseDate is not { } date || date > today || date < today.AddDays(-backdateDays)) errors.Add(("expenseDate", ExpenseErrors.DateOutOfRange));
        if (!Methods.Contains(PaymentMethod) || (FromDrawer && PaymentMethod != "Cash")) errors.Add(("paymentMethod", ExpenseErrors.PaymentInvalid));
        if (!Sources.Contains(PaymentSource)) errors.Add(("paymentSource", ExpenseErrors.PaymentInvalid));
        if (description is not { Length: <= 500 }) errors.Add(("description", ExpenseErrors.FieldInvalid));
        if (reference is { Length: > 50 }) errors.Add(("referenceNumber", ExpenseErrors.FieldInvalid));
        return errors.Count > 0 ? Result<ExpenseInput>.Failure(Errors.Validation([.. errors])) : Result<ExpenseInput>.Success(this with { Description = description, ReferenceNumber = reference });
    }

    internal static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
