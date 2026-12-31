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

    public static Task QueueConfirmationAsync(DbSession s, Account to, string publicUrl, string token, DateTime now)
    {
        var link = $"{publicUrl.TrimEnd('/')}/confirm-email?token={token}";
        return to.Language == "en"
            ? QueueAsync(s, to, now, "Confirm your e-mail address", $"""
                Hello {to.FullName},

                Use this link to confirm that this address is yours, so that the pharmacy program may send you notifications. It works once and only for 24 hours:
                {link}

                If you did not ask for it, ignore this e-mail.
                """)
            : QueueAsync(s, to, now, "تأكيد البريد الإلكتروني", $"""
                مرحبًا {to.FullName}،

                استخدم هذا الرابط لتأكيد أن هذا البريد لك، حتى يستطيع نظام الصيدلية إرسال الإشعارات إليك. الرابط يعمل مرة واحدة ولمدة 24 ساعة فقط:
                {link}

                إذا لم تطلب ذلك فتجاهل هذه الرسالة.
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

    /// <summary>Security notice when an account needs only its password again (SPEC-01 §17).</summary>
    public static Task QueueMfaRemovedAsync(DbSession s, Account to, DateTime now)
        => to.Language == "en"
            ? QueueAsync(s, to, now, "Two-step sign-in was turned off", $"""
                Hello {to.FullName},

                Two-step sign-in was turned off for your pharmacy account, so the password alone is enough again. You can turn it on under "My account".
                If you did not expect this, change your password and tell your manager immediately.
                """)
            : QueueAsync(s, to, now, "تم إيقاف التحقق بخطوتين", $"""
                مرحبًا {to.FullName}،

                أُوقف التحقق بخطوتين لحسابك في نظام الصيدلية، فأصبحت كلمة المرور وحدها كافية للدخول. يمكنك تشغيله من صفحة «حسابي».
                إذا لم تكن تتوقع ذلك فغيّر كلمة المرور وأبلغ المدير فورًا.
                """);

    /// <summary>Security notice after CS-12: a refresh token was used twice, so somebody may have a copy of it.</summary>
    public static Task QueueTokenReusedAsync(DbSession s, Account to, DateTime now)
        => to.Language == "en"
            ? QueueAsync(s, to, now, "You were signed out for your security", $"""
                Hello {to.FullName},

                One of your sessions in the pharmacy system was used in an unusual way, so we ended it. Sign in again to continue.
                If you did not notice anything unusual on your device, change your password and tell your manager.
                """)
            : QueueAsync(s, to, now, "تم إنهاء جلستك حفاظًا على أمان حسابك", $"""
                مرحبًا {to.FullName}،

                استُخدمت إحدى جلساتك في نظام الصيدلية بطريقة غير معتادة، فأنهيناها. سجّل الدخول مرة أخرى للمتابعة.
                إذا لم تلاحظ شيئًا غير معتاد على جهازك فغيّر كلمة المرور وأبلغ المدير.
                """);

    private static Task QueueAsync(DbSession s, Account to, DateTime now, string subject, string body)
        => OutgoingEmails.EnqueueAsync(s, to.OrganizationId, to.Email, subject, body, now);
}
