using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.BuildingBlocks.Infrastructure.Email;

/// <summary>Outgoing e-mails (plain text). <see cref="EmailJob"/> sends them.</summary>
public static class OutgoingEmails
{
    /// <summary>Queues an e-mail in the session's transaction, so it is sent only when the business change commits.</summary>
    public static Task EnqueueAsync(DbSession s, Guid organizationId, string recipient, string subject, string body, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.ExecuteAsync("""
            INSERT INTO platform.emails (id, organization_id, recipient, subject, body, next_attempt_at, created_at)
            VALUES (@id, @o, @to, @subject, @body, @now, @now)
            """, ("id", Guid.CreateVersion7()), ("o", organizationId), ("to", recipient), ("subject", subject.ReplaceLineEndings(" ")), ("body", body), ("now", now));
    }
}
