using System.Net;
using System.Net.Mail;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.BuildingBlocks.Infrastructure.Email;

/// <summary>Configuration section <c>Email</c>. Without <see cref="SmtpHost"/> e-mails stay queued and nothing fails.</summary>
public sealed record EmailOptions
{
    public string? SmtpHost { get; init; }

    public int SmtpPort { get; init; } = 587;

    public bool UseTls { get; init; } = true;

    public string? SmtpUser { get; init; }

    public string? SmtpPassword { get; init; }

    public string From { get; init; } = "pharmacy@localhost";
}

/// <summary>
/// Sends the queued e-mails. An attempt is recorded before sending, so a crash in the middle leads to a retry and never
/// to an endless loop. Waits 1, 2, 4 ... 64, then 120 minutes between attempts: 20 attempts cover more than 24 hours (NFR-01-014).
/// An e-mail with waiting times of its own follows those (FR-10-034).
/// </summary>
public sealed class EmailJob(Db db, EmailOptions options, TimeProvider clock) : IBackgroundJob
{
    public const int MaxAttempts = 20;
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);

    private sealed record Item(Guid Id, string Recipient, string Subject, string Body, int Attempts, int MostAttempts);

    public string Name => "platform.send-emails";

    public TimeSpan Interval => TimeSpan.Zero; // every tick of the job host

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.SmtpHost))
        {
            return;
        }

        // After a failure the rest waits for the next tick: the server is probably down, and other jobs must run too.
        while (await TakeNextAsync(cancellationToken) is { } email && await SendAsync(email, cancellationToken))
        {
        }
    }

    private async Task<Item?> TakeNextAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.FirstAsync("""
            UPDATE platform.emails SET attempts = attempts + 1, next_attempt_at = @now + make_interval(mins => COALESCE(retry_minutes[attempts + 1], LEAST(120, (2 ^ LEAST(attempts, 10))::int)))
            WHERE id = (SELECT id FROM platform.emails WHERE status = 'Queued' AND next_attempt_at <= @now ORDER BY next_attempt_at, id LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING id, recipient, subject, body, attempts, COALESCE(cardinality(retry_minutes) + 1, @most)
            """, r => new Item(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5)), ("now", now), ("most", MaxAttempts));
    }

    private async Task<bool> SendAsync(Item email, CancellationToken cancellationToken)
    {
        string? error = null;
        try
        {
            using var client = new SmtpClient(options.SmtpHost, options.SmtpPort) { EnableSsl = options.UseTls };
            if (!string.IsNullOrEmpty(options.SmtpUser))
            {
                client.Credentials = new NetworkCredential(options.SmtpUser, options.SmtpPassword);
            }

            using var message = new MailMessage(options.From, email.Recipient, email.Subject, email.Body);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            await client.SendMailAsync(message, timeout.Token);
        }
#pragma warning disable CA1031 // Whatever goes wrong with one e-mail is recorded on it; the job itself must go on.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            error = ex.Message;
        }

        var status = error is null ? "Sent" : email.Attempts >= email.MostAttempts ? "Failed" : "Queued";
        await using var s = await db.OpenAsync(cancellationToken);
        await s.ExecuteAsync("""
            UPDATE platform.emails SET status = @status, last_error = @error, body = CASE WHEN @status = 'Queued' THEN body END,
                   sent_at = CASE WHEN @status = 'Sent' THEN @now END
            WHERE id = @id
            """, ("status", status), ("error", error), ("now", clock.GetUtcNow().UtcDateTime), ("id", email.Id));
        return error is null;
    }
}
