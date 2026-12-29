using System.Globalization;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Email;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

/// <summary>
/// The texts of notification e-mails. An e-mail leaves the pharmacy, so it only says what kind of thing happened, never a name, an amount or a
/// stock value; those are behind the sign-in (BR-10-009, FR-10-034).
/// </summary>
internal static class NotificationEmails
{
    /// <summary>After 1, 5 and 30 minutes; then it is given up, because the notification is in the program anyway (FR-10-034).</summary>
    private static readonly int[] RetryMinutes = [1, 5, 30];

    public static Task QueueAsync(DbSession s, Guid organizationId, UserContact to, NotificationRoute route, string publicUrl, DateTime now)
    {
        var title = ServerTexts.NotificationTitle(to.Language, route.Key);
        return QueueAsync(s, organizationId, to, title, title, $"{publicUrl.TrimEnd('/')}/notifications", now);
    }

    public static Task QueueDigestAsync(DbSession s, Guid organizationId, UserContact to, IReadOnlyList<(NotificationRoute Route, int Count)> types, Guid digestId, string publicUrl, DateTime now)
        => QueueAsync(s, organizationId, to, ServerTexts.NotificationTitle(to.Language, NotificationRoutes.Digest.Key),
            string.Join('\n', types.Select(t => string.Create(CultureInfo.InvariantCulture, $"- {ServerTexts.NotificationTitle(to.Language, t.Route.Key)}: {t.Count}"))), $"{publicUrl.TrimEnd('/')}/notifications?digest={digestId}", now);

    private static Task QueueAsync(DbSession s, Guid organizationId, UserContact to, string subject, string content, string link, DateTime now)
        => OutgoingEmails.EnqueueAsync(s, organizationId, to.Email, subject, to.Language == "en"
            ? $"""
                Hello {to.FullName},

                {content}

                The details are in the pharmacy program:
                {link}

                If you do not want these e-mails, turn them off under "My account".
                """
            : $"""
                مرحبًا {to.FullName}،

                {content}

                التفاصيل داخل نظام الصيدلية:
                {link}

                إذا كنت لا تريد هذه الرسائل فأوقفها من صفحة «حسابي».
                """, now, RetryMinutes);
}
