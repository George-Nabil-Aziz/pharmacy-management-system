using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.BuildingBlocks.Infrastructure.Email;

/// <summary>Outgoing e-mails (plain text). <see cref="EmailJob"/> sends them.</summary>
public static class OutgoingEmails
{
    /// <summary>Queues an e-mail in the session's transaction, so it is sent only when the business change commits.</summary>
    /// <param name="retryMinutes">The minutes to wait after each failed attempt; after the last one the e-mail is given up. Null: attempts for more than a day.</param>
    public static Task EnqueueAsync(DbSession s, Guid organizationId, string recipient, string subject, string body, DateTime now, int[]? retryMinutes = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.ExecuteAsync("""
            INSERT INTO platform.emails (id, organization_id, recipient, subject, body, next_attempt_at, created_at, retry_minutes)
            VALUES (@id, @o, @to, @subject, @body, @now, @now, @retry)
            """, ("id", Guid.CreateVersion7()), ("o", organizationId), ("to", recipient), ("subject", subject.ReplaceLineEndings(" ")), ("body", body), ("now", now), ("retry", retryMinutes));
    }
}
