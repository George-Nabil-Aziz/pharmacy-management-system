using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Email;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>The e-mails of this module, in the language of the user who receives them.</summary>
internal static class IdentityEmails
{
    public static Task QueuePasswordResetAsync(DbSession s, Account to, string publicUrl, string token, DateTime now)
    {
        var link = $"{publicUrl.TrimEnd('/')}/reset-password?token={token}";
        return to.Language == "en"
            ? QueueAsync(s, to, now, "Reset your password", $"""
                Hello {to.FullName},

                Use this link to choose a new password. It works once and only for 30 minutes:
                {link}

                If you did not ask for it, ignore this e-mail; your password stays the same.
                """)
            : QueueAsync(s, to, now, "إعادة تعيين كلمة المرور", $"""
                مرحبًا {to.FullName}،

                استخدم هذا الرابط لاختيار كلمة مرور جديدة. الرابط يعمل مرة واحدة ولمدة 30 دقيقة فقط:
                {link}

                إذا لم تطلب ذلك فتجاهل هذه الرسالة، ولن تتغير كلمة المرور.
                """);
    }

    public static Task QueueInvitationAsync(DbSession s, Account to, string? organization, string publicUrl, string token, DateTime now)
    {
        var link = $"{publicUrl.TrimEnd('/')}/accept-invitation?token={token}";
        return to.Language == "en"
            ? QueueAsync(s, to, now, $"Invitation to {organization}", $"""
                Hello {to.FullName},

                {organization} created an account for you. Use this link to choose your password. It works once and only for 72 hours:
                {link}
                """)
            : QueueAsync(s, to, now, $"دعوة للانضمام إلى {organization}", $"""
                مرحبًا {to.FullName}،

                أنشأت {organization} حسابًا لك. استخدم هذا الرابط لاختيار كلمة المرور. الرابط يعمل مرة واحدة ولمدة 72 ساعة فقط:
                {link}
                """);
    }

    /// <summary>Security notice after any change of the password. It never contains the password.</summary>
    public static Task QueuePasswordChangedAsync(DbSession s, Account to, DateTime now)
        => to.Language == "en"
            ? QueueAsync(s, to, now, "Your password was changed", $"""
                Hello {to.FullName},

                The password of your pharmacy account was changed. If this was not you, tell your manager immediately.
                """)
            : QueueAsync(s, to, now, "تم تغيير كلمة المرور", $"""
                مرحبًا {to.FullName}،

                تم تغيير كلمة مرور حسابك في نظام الصيدلية. إذا لم تكن أنت من غيّرها فأبلغ المدير فورًا.
                """);

    private static Task QueueAsync(DbSession s, Account to, DateTime now, string subject, string body)
        => OutgoingEmails.EnqueueAsync(s, to.OrganizationId, to.Email, subject, body, now);
}
