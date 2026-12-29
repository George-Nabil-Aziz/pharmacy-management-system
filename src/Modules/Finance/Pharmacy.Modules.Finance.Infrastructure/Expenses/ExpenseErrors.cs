using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Finance.Infrastructure.Expenses;

/// <summary>Errors of expenses (SPEC-09 §9, §12). Wrong values are field errors, as in every module.</summary>
internal static class ExpenseErrors
{
    public const string AmountInvalid = "FINANCE.EXPENSE_AMOUNT_INVALID";
    public const string CategoryInactive = "FINANCE.EXPENSE_CATEGORY_INACTIVE";
    public const string DateOutOfRange = "FINANCE.EXPENSE_DATE_OUT_OF_RANGE";
    public const string PaymentInvalid = "FINANCE.EXPENSE_PAYMENT_INVALID";
    public const string FieldInvalid = "FINANCE.EXPENSE_FIELD_INVALID";
    public const string CategoryNameInvalid = "FINANCE.EXPENSE_CATEGORY_NAME_INVALID";

    public static readonly Error CategoryNotFound = new("FINANCE.EXPENSE_CATEGORY_NOT_FOUND", "The expense category was not found.", ErrorKind.NotFound);
    public static readonly Error CategoryNameDuplicate = new("FINANCE.EXPENSE_CATEGORY_NAME_DUPLICATE", "Another category has this name.", ErrorKind.Conflict);
    public static readonly Error NotFound = new("FINANCE.EXPENSE_NOT_FOUND", "The expense was not found.", ErrorKind.NotFound);
    public static readonly Error NotReversible = new("FINANCE.EXPENSE_NOT_REVERSIBLE", "Only an expense that counts can be reversed, and only once.", ErrorKind.Unprocessable);
    public static readonly Error NotPending = new("FINANCE.EXPENSE_NOT_PENDING", "The expense was already approved or rejected.", ErrorKind.Unprocessable);
    public static readonly Error SelfApproval = new("FINANCE.EXPENSE_SELF_APPROVAL_FORBIDDEN", "Another person has to decide about your expense.", ErrorKind.Forbidden);
    public static readonly Error PayerSessionNotOpen = new("FINANCE.PAYER_SESSION_NOT_OPEN", "Whoever recorded the expense has no open cash session to pay it from. They open one first.", ErrorKind.Unprocessable);
    public static readonly Error SessionNotOpen = new("FINANCE.CASH_SESSION_NOT_OPEN", "Open your cash session first: the money goes through your drawer.", ErrorKind.Unprocessable);
    public static readonly Error NotEnoughCash = new("FINANCE.INSUFFICIENT_DRAWER_CASH", "There is not that much cash in the drawer.", ErrorKind.Unprocessable);
    public static readonly Error CashDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to take cash from a drawer.", ErrorKind.Forbidden);
    public static readonly Error AttachmentInvalid = new("FINANCE.ATTACHMENT_INVALID", "Attach a photo or a PDF of at most 10 MB.", ErrorKind.Unprocessable);
    public static readonly Error AttachmentLimit = new("FINANCE.ATTACHMENT_LIMIT_EXCEEDED", "An expense has at most 5 attachments.", ErrorKind.Unprocessable);
    public static readonly Error AttachmentNotChecked = new("FINANCE.ATTACHMENT_NOT_CHECKED", "The file could not be stored or checked. Try again in a few minutes.", ErrorKind.Unavailable);
    public static readonly Error AttachmentUnavailable = new("FINANCE.ATTACHMENT_UNAVAILABLE", "The file cannot be opened. Tell the person who looks after the server.", ErrorKind.Unavailable);
}
