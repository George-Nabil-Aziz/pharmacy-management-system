using System.Security.Cryptography;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;

namespace Pharmacy.Modules.Finance.Infrastructure.Expenses;

/// <summary>
/// Photos and PDFs of receipts (FR-09-034). When a malware scanner is configured the file is checked before it is accepted; without an answer
/// it is refused, so a file that is stored was always checked.
/// </summary>
public sealed class ExpenseAttachments(Db db, IFileStorage storage, IMalwareScanner scanner, TimeProvider clock)
{
    private const int MaxCount = 5;
    private const long MaxBytes = 10L * 1024 * 1024;

    /// <param name="content">Can be read twice.</param>
    public async Task<Result<ExpenseView>> AddAsync(Actor actor, Guid branchId, Guid expenseId, Stream content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(content);
        var header = new byte[16];
        var read = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        var type = FileValidator.Detect(FilePurpose.SupplierDocument, header.AsSpan(0, read), content.Length, MaxBytes);
        if (!type.IsSuccess)
        {
            return Result<ExpenseView>.Failure(ExpenseErrors.AttachmentInvalid);
        }

        try
        {
            if (scanner.IsEnabled)
            {
                content.Position = 0;
                var verdict = (await scanner.ScanAsync(content, ct)).Verdict;
                if (verdict != ScanVerdict.Clean)
                {
                    return Result<ExpenseView>.Failure(verdict == ScanVerdict.NoAnswer ? ExpenseErrors.AttachmentNotChecked : ExpenseErrors.AttachmentInvalid);
                }
            }

            content.Position = 0;
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, ct)); // the backup needs it
            return await db.TransactAsync(async s =>
            {
                await s.ExecuteAsync("SELECT 1 FROM finance.expenses WHERE organization_id = @o AND branch_id = @b AND id = @id FOR UPDATE", ("o", actor.OrganizationId), ("b", branchId), ("id", expenseId)); // two uploads at once could both be the fifth
                var expense = await ExpenseView.FindAsync(s, actor.OrganizationId, branchId, expenseId);
                if (expense is null || expense.Attachments.Count >= MaxCount)
                {
                    return Result<ExpenseView>.Failure(expense is null ? ExpenseErrors.NotFound : ExpenseErrors.AttachmentLimit);
                }

                var id = Guid.CreateVersion7();
                content.Position = 0;
                var file = await storage.SaveAsync(content, ct); // last, so a refusal stores nothing
                await s.ExecuteAsync("""
                    INSERT INTO finance.expense_attachments (id, organization_id, expense_id, file_id, content_type, size_bytes, sha256, created_at, created_by) VALUES (@id, @o, @e, @file, @type, @size, @hash, @now, @u)
                    """, ("id", id), ("o", actor.OrganizationId), ("e", expenseId), ("file", file), ("type", type.Value), ("size", content.Length), ("hash", hash), ("now", clock.GetUtcNow()), ("u", actor.UserId));
                await s.AuditAsync(actor, "FINANCE.EXPENSE_CHANGED", "Expense", expenseId, after: new { attachmentId = id, contentType = type.Value }, branchId: branchId);
                return Result<ExpenseView>.Success((await ExpenseView.FindAsync(s, actor.OrganizationId, branchId, expenseId))!);
            }, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<ExpenseView>.Failure(ExpenseErrors.AttachmentNotChecked);
        }
    }

    /// <summary>The caller sends and disposes the content.</summary>
    public async Task<Result<(Stream Content, string ContentType)>> OpenAsync(Actor actor, Guid branchId, Guid expenseId, Guid attachmentId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        var found = await s.QueryAsync("""
            SELECT a.file_id, a.content_type FROM finance.expense_attachments a JOIN finance.expenses e ON e.organization_id = a.organization_id AND e.id = a.expense_id
            WHERE a.organization_id = @o AND e.branch_id = @b AND e.id = @e AND a.id = @id
            """, r => (File: r.GetGuid(0), Type: r.GetString(1)), ("o", actor.OrganizationId), ("b", branchId), ("e", expenseId), ("id", attachmentId));
        if (found is not [var file])
        {
            return Result<(Stream, string)>.Failure(ExpenseErrors.NotFound);
        }

        try
        {
            return Result<(Stream, string)>.Success((await storage.OpenReadAsync(file.File, ct), file.Type));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<(Stream, string)>.Failure(ExpenseErrors.AttachmentUnavailable);
        }
    }
}
