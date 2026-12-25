using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

public sealed class PasswordResetTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string NewPassword = "Delta-Clinic-77";

    private Task<ApiResponse> ForgotAsync(string email, string? ip = null) => pharmacy.AnonymousAsync("/api/v1/auth/password/forgot", new { email }, ip);

    private Task<ApiResponse> ResetAsync(string token, string newPassword = NewPassword) => pharmacy.AnonymousAsync("/api/v1/auth/password/reset", new { token, newPassword });

    private async Task<string> RequestTokenAsync(TestUser user)
    {
        (await ForgotAsync(user.Email)).Status.Should().Be(202);
        return await pharmacy.LastTokenAsync(user.Email);
    }

    [Fact] // US-01-06-AC1, TS-01-026
    public async Task Forgot_replaces_the_previous_token_and_queues_an_email_in_the_users_language()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var first = await RequestTokenAsync(user);
        (await pharmacy.LastEmailAsync(user.Email)).Should().Contain("كلمة مرور جديدة");
        await pharmacy.ExecuteAsync("UPDATE identity.users SET preferred_language = 'en' WHERE id = @u", ("u", user.Id));

        var response = await ForgotAsync($" {user.Email.ToUpperInvariant()} ");

        response.Status.Should().Be(202);
        response.Text.Should().Be("""{"status":"accepted"}""");
        (await pharmacy.LastEmailAsync(user.Email)).Should().Contain("choose a new password");
        var second = await pharmacy.LastTokenAsync(user.Email);
        second.Should().HaveLength(43).And.NotBe(first);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.user_tokens WHERE user_id = @u AND invalidated_at IS NOT NULL", ("u", user.Id))).Should().Be(1);
        (await pharmacy.ScalarAsync<bool>("SELECT expires_at - issued_at = interval '30 minutes' AND token_hash <> @t FROM identity.user_tokens WHERE user_id = @u AND invalidated_at IS NULL",
            ("u", user.Id), ("t", second))).Should().BeTrue("only the hash is stored");
        (await pharmacy.AuditCountAsync("IDENTITY.PASSWORD_RESET_REQUESTED", user.Id)).Should().Be(2);
        (await ResetAsync(first)).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");
    }

    [Fact] // US-01-06-AC2, TS-01-027
    public async Task Unknown_invited_and_deactivated_emails_get_the_same_answer_and_no_email()
    {
        var invited = await pharmacy.UserAsync(SystemRoles.Cashier);
        var deactivated = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Invited' WHERE id = @u", ("u", invited.Id));
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", deactivated.Id));

        foreach (var email in new[] { "nobody@example.eg", invited.Email, deactivated.Email })
        {
            var response = await ForgotAsync(email);
            response.Status.Should().Be(202);
            response.Text.Should().Be("""{"status":"accepted"}""");
            (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.emails WHERE recipient = @r", ("r", email))).Should().Be(0);
        }

        (await ForgotAsync("not-an-email")).Body.GetProperty("errors").GetProperty("email")[0].GetString().Should().Be("IDENTITY.EMAIL_INVALID");
    }

    [Fact] // US-01-06-AC3, TS-01-028
    public async Task Reset_sets_the_password_unlocks_the_user_and_ends_every_session()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var second = await pharmacy.SignInAsync(user.Id, user.Email);
        for (var i = 0; i < 5; i++) await pharmacy.LoginAsync(user.Email, "Wrong-Pass-123");
        (await pharmacy.LoginAsync(user.Email)).Status.Should().Be(423);

        (await ResetAsync(await RequestTokenAsync(user))).Status.Should().Be(204);

        (await user.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
        (await second.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.sessions WHERE user_id = @u AND revoke_reason = 'PasswordReset'", ("u", user.Id))).Should().Be(2);
        (await pharmacy.LoginAsync(user.Email)).Status.Should().Be(401);
        (await pharmacy.LoginAsync(user.Email, NewPassword)).Status.Should().Be(200);
        (await pharmacy.AuditCountAsync("IDENTITY.PASSWORD_RESET_COMPLETED", user.Id)).Should().Be(1);
        (await pharmacy.LastEmailAsync(user.Email)).Should().Contain("تم تغيير كلمة مرور حسابك").And.NotContain(NewPassword);
    }

    [Fact] // US-01-06-AC4, AC5, TS-01-029
    public async Task Used_and_expired_tokens_are_refused_and_a_bad_password_keeps_the_token()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var token = await RequestTokenAsync(user);
        await pharmacy.ExecuteAsync("UPDATE identity.user_tokens SET expires_at = now() - interval '1 second' WHERE user_id = @u", ("u", user.Id));
        (await ResetAsync(token)).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");
        (await ResetAsync("")).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");

        token = await RequestTokenAsync(user);
        var reused = await ResetAsync(token, TestPharmacy.Password);
        reused.Status.Should().Be(400);
        reused.Body.GetProperty("errors").GetProperty("newPassword")[0].GetString().Should().Be("IDENTITY.PASSWORD_REUSED");

        (await ResetAsync(token)).Status.Should().Be(204);
        (await ResetAsync(token, "Another-Pass-88")).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");
        (await pharmacy.LoginAsync(user.Email, NewPassword)).Status.Should().Be(200);
    }

    [Fact] // single use, also under parallel use
    public async Task Two_simultaneous_resets_with_one_token_succeed_once()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var token = await RequestTokenAsync(user);

        var responses = await Task.WhenAll(ResetAsync(token, "Delta-Clinic-77"), ResetAsync(token, "Delta-Clinic-78"));

        responses.Select(r => r.Status).Should().BeEquivalentTo([204, 400]);
    }

    [Fact] // US-01-06-AC6, TS-01-030
    public async Task The_fourth_request_within_an_hour_is_refused()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        for (var i = 0; i < 3; i++) (await ForgotAsync(user.Email)).Status.Should().Be(202);

        var fourth = await ForgotAsync(user.Email);

        fourth.Status.Should().Be(429);
        fourth.Code.Should().Be("COMMON.RATE_LIMITED");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.emails WHERE recipient = @r", ("r", user.Email))).Should().Be(3);
    }

    [Fact] // FR-01-018: 10 per hour per IP
    public async Task Forgot_and_reset_are_limited_per_ip()
    {
        for (var i = 0; i < 10; i++)
        {
            (await ForgotAsync($"nobody{i}@example.eg", "10.77.0.1")).Status.Should().Be(202);
            (await pharmacy.AnonymousAsync("/api/v1/auth/password/reset", new { token = "x", newPassword = NewPassword }, "10.77.0.1")).Status.Should().Be(400);
        }

        (await ForgotAsync("nobody10@example.eg", "10.77.0.1")).Status.Should().Be(429);
        (await pharmacy.AnonymousAsync("/api/v1/auth/password/reset", new { token = "x", newPassword = NewPassword }, "10.77.0.1")).Status.Should().Be(429);
    }

    [Fact] // BR-01-014: whoever asked for the link before could otherwise take the account over
    public async Task Changing_the_password_ends_an_earlier_link()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var token = await RequestTokenAsync(user);

        (await user.PostAsync("/api/v1/auth/password/change", new { currentPassword = TestPharmacy.Password, newPassword = "Alex-Harbour-55" })).Status.Should().Be(204);

        (await ResetAsync(token)).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");
        (await pharmacy.LoginAsync(user.Email, "Alex-Harbour-55")).Status.Should().Be(200);
    }
}
