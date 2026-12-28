using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;

namespace Pharmacy.IntegrationTests;

/// <summary>Two-step sign-in (US-01-18, US-01-19), and the ways somebody could try to get around it.</summary>
public sealed class MfaTests : IClassFixture<TestPharmacy>, IDisposable
{
    private readonly TestPharmacy _pharmacy;

    public MfaTests(TestPharmacy pharmacy)
    {
        _pharmacy = pharmacy;
        // The clock stands still, so a code cannot become too old in the middle of a test.
        _pharmacy.Factory.Clock.Now = DateTimeOffset.UtcNow;
    }

    public void Dispose() => _pharmacy.Factory.Clock.Now = null;

    private Task<string> OutcomesAsync(TestUser user)
        => _pharmacy.ScalarAsync<string>("SELECT string_agg(outcome, ',' ORDER BY occurred_at, id) FROM identity.login_attempts WHERE user_id = @u", ("u", user.Id));

    private Task<long> SessionsAsync(TestUser user) => _pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.sessions WHERE user_id = @u AND revoked_at IS NULL", ("u", user.Id));

    private Task RequireAsync(bool on)
        => _pharmacy.ExecuteAsync(on
            ? "INSERT INTO org.organization_settings (organization_id, key, value, updated_by) VALUES (@o, 'RequireMfaForOwnerAndManager', 'true', gen_random_uuid())"
            : "DELETE FROM org.organization_settings WHERE organization_id = @o AND key = 'RequireMfaForOwnerAndManager'", ("o", _pharmacy.OrganizationId));

    [Fact] // US-01-18-AC1, TS-01-084
    public async Task The_factor_counts_after_the_first_code_and_its_secret_is_encrypted()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);

        var started = await user.PostAsync(MfaData.Enroll, new { currentPassword = TestPharmacy.Password });
        var secret = started["secret"].GetString()!;
        started["otpauthUri"].GetString().Should().StartWith("otpauth://totp/").And.Contain($"secret={secret}");
        secret.Should().HaveLength(32, "160 bits in base32");
        (await user.GetAsync("/api/v1/auth/mfa"))["enabled"].GetBoolean().Should().BeFalse();
        (await _pharmacy.LoginAsync(user.Email))["mfaRequired"].GetBoolean().Should().BeFalse("nothing was confirmed yet");

        var authenticator = new Authenticator(_pharmacy, secret);
        (await user.PostAsync(MfaData.Confirm, new { code = authenticator.WrongCode() })).Code.Should().Be("IDENTITY.MFA_CODE_INVALID");
        var confirmed = await user.PostAsync(MfaData.Confirm, new { code = authenticator.Code() });

        var codes = confirmed["codes"].EnumerateArray().Select(c => c.GetString()!).ToList();
        codes.Should().HaveCount(10).And.OnlyHaveUniqueItems().And.OnlyContain(c => c.Length == 11);
        var stored = await _pharmacy.ScalarAsync<byte[]>("SELECT encrypted_secret FROM identity.user_mfa_factors WHERE user_id = @u", ("u", user.Id));
        Convert.ToHexString(stored).Should().NotContain(Convert.ToHexString(Encoding.ASCII.GetBytes(secret)));
        Base32.Encode(stored.AsSpan(28)).Should().NotBe(secret);
        (await _pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.mfa_recovery_codes WHERE user_id = @u AND code_hash = ANY (@plain)",
            ("u", user.Id), ("plain", codes.SelectMany(c => new[] { TokenService.Hash(c), TokenService.Hash(c.Replace("-", "", StringComparison.Ordinal)) }).ToArray()))).Should().Be(0, "a plain hash of 50 bits can be guessed");

        var status = await user.GetAsync("/api/v1/auth/mfa");
        (status["enabled"].GetBoolean(), status["recoveryCodesLeft"].GetInt32()).Should().Be((true, 10));
        status.Text.Should().NotContain(codes[0]).And.NotContain(secret);
        (await user.GetAsync("/api/v1/auth/me"))["mfaEnabled"].GetBoolean().Should().BeTrue();
        (await _pharmacy.AuditCountAsync("IDENTITY.MFA_ENABLED", user.Id)).Should().Be(1);
        (await user.PostAsync(MfaData.Enroll, new { currentPassword = TestPharmacy.Password })).Code.Should().Be("IDENTITY.MFA_ALREADY_ENABLED");
        (await user.PostAsync(MfaData.Confirm, new { code = authenticator.Code(1) })).Code.Should().Be("IDENTITY.MFA_ALREADY_ENABLED");
    }

    [Fact] // An open session at the counter must not be enough to lock its owner out
    public async Task Enrolling_needs_the_password_and_ends_the_other_sessions()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var other = await _pharmacy.SignInAsync(user.Id, user.Email);

        (await user.PostAsync(MfaData.Enroll, new { currentPassword = "Wrong-Pass-123" })).Code.Should().Be("IDENTITY.CURRENT_PASSWORD_INVALID");
        (await user.PostAsync(MfaData.Enroll)).Status.Should().Be(400);
        await user.UseAuthenticatorAsync();

        (await user.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);
        (await other.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED", "it was opened with a password alone");
    }

    [Fact] // An enrollment that somebody started long ago
    public async Task A_started_enrollment_ends_after_a_quarter_of_an_hour()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var started = await user.PostAsync(MfaData.Enroll, new { currentPassword = TestPharmacy.Password });
        var authenticator = new Authenticator(_pharmacy, started["secret"].GetString()!);
        await _pharmacy.ExecuteAsync("UPDATE identity.user_mfa_factors SET created_at = created_at - interval '16 minutes' WHERE user_id = @u", ("u", user.Id));

        (await user.PostAsync(MfaData.Confirm, new { code = authenticator.Code() })).Code.Should().Be("IDENTITY.MFA_CODE_INVALID");
    }

    [Fact] // US-01-18-AC2, TS-01-085
    public async Task Only_the_second_step_gives_a_session_and_no_code_works_twice()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var authenticator = await user.UseAuthenticatorAsync();
        var before = await SessionsAsync(user);

        using (var client = _pharmacy.Client())
        using (var first = await client.PostAsync(new Uri("/api/v1/auth/login", UriKind.Relative), System.Net.Http.Json.JsonContent.Create(new { email = user.Email, password = TestPharmacy.Password })))
        {
            first.Headers.Contains("Set-Cookie").Should().BeFalse();
            var text = await first.Content.ReadAsStringAsync();
            text.Should().Contain("mfaToken").And.NotContain("accessToken").And.NotContain("sessionId");
        }

        var token = await _pharmacy.FirstStepAsync(user);
        (await SessionsAsync(user)).Should().Be(before);
        var second = await _pharmacy.SecondStepAsync(token, authenticator.Code());

        second.Status.Should().Be(200, second.Text);
        second["expiresIn"].GetInt32().Should().Be(900);
        (await new TestUser(_pharmacy, user.Id, user.Email, second["accessToken"].GetString()!).GetAsync("/api/v1/auth/me")).Status.Should().Be(200);
        (await SessionsAsync(user)).Should().Be(before + 1);
        (await OutcomesAsync(user)).Should().EndWith("MfaRequired,Succeeded");

        // The same code in a new sign-in, the code of the step before, and the same token again.
        var again = await _pharmacy.FirstStepAsync(user);
        (await _pharmacy.SecondStepAsync(again, authenticator.Code())).Code.Should().Be("IDENTITY.MFA_CODE_INVALID");
        (await _pharmacy.SecondStepAsync(again, authenticator.Code(-1))).Code.Should().Be("IDENTITY.MFA_CODE_INVALID");
        (await _pharmacy.SecondStepAsync(token, authenticator.Code(1))).Status.Should().Be(401, "the token was used");
        (await _pharmacy.SecondStepAsync(again, authenticator.Code(1))).Status.Should().Be(200);
    }

    [Fact] // US-01-18-AC2, AC3: the same code at the same moment, in one sign-in and in several
    public async Task Of_many_simultaneous_requests_with_one_code_one_gets_a_session()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var authenticator = await user.UseAuthenticatorAsync();
        var before = await SessionsAsync(user);
        var tokens = new[] { await _pharmacy.FirstStepAsync(user), await _pharmacy.FirstStepAsync(user) };

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => _pharmacy.SecondStepAsync(tokens[i % 2], authenticator.Code())));

        answers.Count(a => a.Status == 200).Should().Be(1);
        (await SessionsAsync(user)).Should().Be(before + 1);

        // A recovery code too.
        await _pharmacy.ExecuteAsync("UPDATE identity.login_locks SET failed_count = 0, locked_until = NULL");
        await _pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Active', locked_until = NULL WHERE id = @u", ("u", user.Id));
        tokens = [await _pharmacy.FirstStepAsync(user), await _pharmacy.FirstStepAsync(user)];
        answers = await Task.WhenAll(tokens.Select(t => _pharmacy.SecondStepAsync(t, authenticator.RecoveryCodes[0])));
        answers.Count(a => a.Status == 200).Should().Be(1);
    }

    [Fact] // US-01-18-AC3, TS-01-086
    public async Task An_expired_challenge_and_a_used_recovery_code_give_no_session()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var authenticator = await user.UseAuthenticatorAsync();

        var expired = await _pharmacy.FirstStepAsync(user);
        _pharmacy.Factory.Clock.Now += TimeSpan.FromMinutes(5);
        var late = await _pharmacy.SecondStepAsync(expired, authenticator.Code());
        (late.Status, late.Code).Should().Be((401, "IDENTITY.MFA_CODE_INVALID"));

        var typed = authenticator.RecoveryCodes[3].ToLowerInvariant().Replace('-', ' ');
        (await _pharmacy.SecondStepAsync(await _pharmacy.FirstStepAsync(user), typed)).Status.Should().Be(200);
        (await _pharmacy.AuditCountAsync("IDENTITY.MFA_RECOVERY_CODE_USED", user.Id)).Should().Be(1);
        var used = await _pharmacy.SecondStepAsync(await _pharmacy.FirstStepAsync(user), authenticator.RecoveryCodes[3]);
        (used.Status, used.Code).Should().Be((400, "IDENTITY.MFA_CODE_INVALID"));
        (await user.GetAsync("/api/v1/auth/mfa"))["recoveryCodesLeft"].GetInt32().Should().Be(9);

        (await _pharmacy.SecondStepAsync("unknown", authenticator.Code())).Status.Should().Be(401);
        (await _pharmacy.SecondStepAsync("", "")).Code.Should().Be("COMMON.VALIDATION_FAILED");
    }

    [Fact] // US-01-18-AC3, TS-01-086
    public async Task Five_wrong_codes_end_the_challenge_and_lock_the_account()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var authenticator = await user.UseAuthenticatorAsync();
        var token = await _pharmacy.FirstStepAsync(user);

        for (var i = 0; i < 4; i++)
        {
            (await _pharmacy.SecondStepAsync(token, authenticator.WrongCode())).Status.Should().Be(400);
        }

        var fifth = await _pharmacy.SecondStepAsync(token, authenticator.WrongCode());
        (fifth.Status, fifth.Code).Should().Be((401, "IDENTITY.MFA_CODE_INVALID"));
        (await _pharmacy.SecondStepAsync(token, authenticator.Code())).Status.Should().Be(423, "also with the right code");
        (await _pharmacy.LoginAsync(user.Email)).Code.Should().Be("IDENTITY.ACCOUNT_LOCKED");
        (await _pharmacy.AuditCountAsync("IDENTITY.ACCOUNT_LOCKED", user.Id)).Should().Be(1);
        (await OutcomesAsync(user)).Should().Contain("MfaFailed,MfaFailed,MfaFailed,MfaFailed,Locked");

        // After the lockout the old challenge is over, and a new sign-in works.
        _pharmacy.Factory.Clock.Now += TimeSpan.FromMinutes(16);
        (await _pharmacy.SecondStepAsync(await _pharmacy.FirstStepAsync(user), authenticator.Code())).Status.Should().Be(200);
    }

    [Fact] // Whoever knows the password must not get new tries by signing in again and again
    public async Task A_right_password_does_not_forgive_wrong_codes()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var authenticator = await user.UseAuthenticatorAsync();
        var statuses = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            var first = await _pharmacy.LoginAsync(user.Email);
            first.Status.Should().Be(200);
            statuses.Add((await _pharmacy.SecondStepAsync(first["mfaToken"].GetString()!, authenticator.WrongCode())).Status);
        }

        statuses.Should().Equal(400, 400, 400, 400, 423);
        (await _pharmacy.LoginAsync(user.Email)).Status.Should().Be(423);
    }

    [Fact] // A changed password also ends sign-ins that wait for the code
    public async Task A_challenge_ends_with_the_password_it_was_given_for()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var authenticator = await user.UseAuthenticatorAsync();
        var token = await _pharmacy.FirstStepAsync(user);

        (await user.PostAsync("/api/v1/auth/password/change", new { currentPassword = TestPharmacy.Password, newPassword = "Delta-Clinic-77" })).Status.Should().Be(204);

        (await _pharmacy.SecondStepAsync(token, authenticator.Code())).Status.Should().Be(401);
    }

    [Fact] // A reset password, by link or by the administrator, does not replace the second factor
    public async Task A_new_password_is_not_a_way_around_the_code()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var authenticator = await user.UseAuthenticatorAsync();

        var reset = await _pharmacy.Owner.PostAsync($"/api/v1/users/{user.Id}/password-reset", new { mode = "temporaryPassword" });
        var first = await _pharmacy.LoginAsync(user.Email, reset["temporaryPassword"].GetString()!);

        first["mfaRequired"].GetBoolean().Should().BeTrue();
        (await _pharmacy.SecondStepAsync(first["mfaToken"].GetString()!, authenticator.Code()))["restriction"].GetString().Should().Be("PasswordChangeRequired");
    }

    [Fact] // US-01-18-AC4, TS-01-087
    public async Task Enrolling_needs_a_session_without_a_temporary_password()
    {
        using var client = _pharmacy.Client();
        using var anonymous = await client.PostAsync(new Uri(MfaData.Enroll, UriKind.Relative), null);
        ((int)anonymous.StatusCode).Should().Be(401);

        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        await _pharmacy.ExecuteAsync("UPDATE identity.users SET must_change_password = true WHERE id = @u", ("u", user.Id));
        var restricted = await user.PostAsync(MfaData.Enroll, new { currentPassword = TestPharmacy.Password });
        (restricted.Status, restricted.Code).Should().Be((403, "IDENTITY.PASSWORD_CHANGE_REQUIRED"));
    }

    [Fact] // US-01-19-AC1, TS-01-088
    public async Task The_rule_leaves_owners_and_managers_only_the_enrollment()
    {
        var manager = await _pharmacy.UserAsync(SystemRoles.Manager); // signed in before the rule
        var cashier = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var deputy = await _pharmacy.CustomUserAsync("identity.users.reset-password", "identity.users.read");
        await RequireAsync(true);
        try
        {
            foreach (var user in new[] { _pharmacy.Owner, manager, deputy })
            {
                var denied = await user.GetAsync("/api/v1/users");
                (denied.Status, denied.Code).Should().Be((403, "IDENTITY.MFA_ENROLLMENT_REQUIRED"), user.Email);
                (await user.PostAsync("/api/v1/auth/password/change", new { currentPassword = "x", newPassword = "y" })).Code.Should().Be("IDENTITY.MFA_ENROLLMENT_REQUIRED");
                (await user.GetAsync("/api/v1/auth/me"))["restriction"].GetString().Should().Be("MfaEnrollmentRequired");
                (await user.GetAsync("/api/v1/auth/mfa"))["requiredByPolicy"].GetBoolean().Should().BeTrue();
            }

            (await cashier.GetAsync("/api/v1/me/branches")).Status.Should().Be(200, "the rule is about owners and managers");
            (await _pharmacy.LoginAsync(manager.Email))["mfaRequired"].GetBoolean().Should().BeFalse("they sign in to enroll");

            await manager.UseAuthenticatorAsync();
            (await manager.GetAsync("/api/v1/users")).Status.Should().Be(200);
            (await manager.PostAsync("/api/v1/auth/logout")).Status.Should().Be(204);
        }
        finally
        {
            await RequireAsync(false);
        }
    }

    [Fact] // BR-01-023, US-01-19-AC1: a new manager, or an owner after reset-owner-password, has both duties. One must not block the other
    public async Task Whoever_must_change_the_password_and_enroll_does_one_after_the_other()
    {
        var manager = await _pharmacy.UserAsync(SystemRoles.Manager);
        await _pharmacy.ExecuteAsync("UPDATE identity.users SET must_change_password = true WHERE id = @u", ("u", manager.Id));
        await RequireAsync(true);
        try
        {
            (await manager.GetAsync("/api/v1/auth/me"))["restriction"].GetString().Should().Be("PasswordChangeRequired");
            (await manager.PostAsync(MfaData.Enroll, new { currentPassword = TestPharmacy.Password })).Code.Should().Be("IDENTITY.PASSWORD_CHANGE_REQUIRED");
            var changed = await manager.PostAsync("/api/v1/auth/password/change", new { currentPassword = TestPharmacy.Password, newPassword = "Delta-Clinic-77" });
            changed.Status.Should().Be(204, changed.Text);

            (await manager.GetAsync("/api/v1/auth/me"))["restriction"].GetString().Should().Be("MfaEnrollmentRequired");
            (await manager.GetAsync("/api/v1/users")).Code.Should().Be("IDENTITY.MFA_ENROLLMENT_REQUIRED");
            (await manager.PostAsync(MfaData.Enroll, new { currentPassword = "Delta-Clinic-77" })).Status.Should().Be(200);
        }
        finally
        {
            await RequireAsync(false);
        }
    }

    [Fact] // US-01-18-AC1: whoever finds an open session with a started enrollment must not guess the first code and get the recovery codes
    public async Task The_first_code_cannot_be_guessed()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var started = await user.PostAsync(MfaData.Enroll, new { currentPassword = TestPharmacy.Password });
        var authenticator = new Authenticator(_pharmacy, started["secret"].GetString()!);
        for (var i = 0; i < 10; i++)
        {
            (await user.PostAsync(MfaData.Confirm, new { code = authenticator.WrongCode() })).Status.Should().Be(400);
        }

        var stopped = await user.PostAsync(MfaData.Confirm, new { code = authenticator.Code() });

        (stopped.Status, stopped.Code).Should().Be((429, "COMMON.RATE_LIMITED"));
        (await user.GetAsync("/api/v1/auth/mfa"))["enabled"].GetBoolean().Should().BeFalse();
    }

    [Fact] // US-01-19-AC2, TS-01-089
    public async Task New_recovery_codes_replace_the_old_ones_and_the_factor_can_be_turned_off()
    {
        var manager = await _pharmacy.UserAsync(SystemRoles.Manager);
        var authenticator = await manager.UseAuthenticatorAsync();
        const string Recovery = "/api/v1/auth/mfa/recovery-codes";

        (await manager.PostAsync(Recovery, new { currentPassword = "Wrong-Pass-123", code = authenticator.Code() })).Code.Should().Be("IDENTITY.CURRENT_PASSWORD_INVALID");
        (await manager.PostAsync(Recovery, new { currentPassword = TestPharmacy.Password, code = authenticator.WrongCode() })).Code.Should().Be("IDENTITY.MFA_CODE_INVALID");
        var replaced = await manager.PostAsync(Recovery, new { currentPassword = TestPharmacy.Password, code = authenticator.Code() });
        replaced["codes"].GetArrayLength().Should().Be(10);
        (await _pharmacy.AuditCountAsync("IDENTITY.MFA_RECOVERY_CODES_REPLACED", manager.Id)).Should().Be(1);
        (await _pharmacy.SecondStepAsync(await _pharmacy.FirstStepAsync(manager), authenticator.RecoveryCodes[0])).Code.Should().Be("IDENTITY.MFA_CODE_INVALID");

        Task<ApiResponse> DisableAsync(string code) => manager.SendAsync(HttpMethod.Delete, "/api/v1/auth/mfa/totp", new { currentPassword = TestPharmacy.Password, code });
        await RequireAsync(true);
        var blocked = await DisableAsync(replaced["codes"][0].GetString()!);
        await RequireAsync(false);
        (blocked.Status, blocked.Code).Should().Be((409, "IDENTITY.MFA_REQUIRED_BY_POLICY"));

        (await DisableAsync(authenticator.WrongCode())).Code.Should().Be("IDENTITY.MFA_CODE_INVALID");
        (await DisableAsync(authenticator.Code(1))).Status.Should().Be(204);
        (await _pharmacy.AuditCountAsync("IDENTITY.MFA_DISABLED", manager.Id)).Should().Be(1);
        (await _pharmacy.LastEmailAsync(manager.Email)).Should().Contain("«حسابي»");
        (await _pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.user_mfa_factors WHERE user_id = @u", ("u", manager.Id))).Should().Be(0);
        (await _pharmacy.LoginAsync(manager.Email))["mfaRequired"].GetBoolean().Should().BeFalse();
        (await DisableAsync("123456")).Code.Should().Be("IDENTITY.MFA_NOT_ENABLED");
    }

    [Fact] // US-01-19-AC3, TS-01-090
    public async Task An_administrator_removes_the_factor_of_somebody_who_lost_it()
    {
        var manager = await _pharmacy.UserAsync(SystemRoles.Manager);
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var authenticator = await user.UseAuthenticatorAsync();
        (await _pharmacy.Owner.GetAsync($"/api/v1/users/{user.Id}"))["mfaEnabled"].GetBoolean().Should().BeTrue();
        var token = await _pharmacy.FirstStepAsync(user);

        (await manager.DeleteAsync($"/api/v1/users/{user.Id}/mfa")).Status.Should().Be(204);

        (await user.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
        (await _pharmacy.ScalarAsync<string>("SELECT DISTINCT revoke_reason FROM identity.sessions WHERE user_id = @u", ("u", user.Id))).Should().Be("MfaReset");
        (await _pharmacy.SecondStepAsync(token, authenticator.Code())).Status.Should().Be(401);
        (await _pharmacy.LoginAsync(user.Email))["mfaRequired"].GetBoolean().Should().BeFalse();
        var audit = await _pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'IDENTITY.MFA_RESET' AND entity_id = @u", ("u", user.Id));
        JsonSerializer.Deserialize<JsonElement>(audit).EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("by", "revokedSessions");
        (await _pharmacy.LastEmailAsync(user.Email)).Should().Contain("«حسابي»");

        (await manager.DeleteAsync($"/api/v1/users/{user.Id}/mfa")).Status.Should().Be(204, "repeating it changes nothing");
        (await _pharmacy.AuditCountAsync("IDENTITY.MFA_RESET", user.Id)).Should().Be(1);
    }

    [Fact] // US-01-19-AC4, TS-01-091. The user of another pharmacy: OtherOrganizationTests
    public async Task Others_cannot_remove_a_factor()
    {
        var owner = await _pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);
        await owner.UseAuthenticatorAsync();
        var manager = await _pharmacy.UserAsync(SystemRoles.Manager);
        var helpDesk = await _pharmacy.CustomUserAsync("identity.users.reset-password");
        var distant = await _pharmacy.UserAsync(SystemRoles.Cashier, branches: _pharmacy.OtherBranchId);

        (await (await _pharmacy.UserAsync(SystemRoles.Pharmacist)).DeleteAsync($"/api/v1/users/{owner.Id}/mfa")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await manager.DeleteAsync($"/api/v1/users/{owner.Id}/mfa")).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await manager.DeleteAsync($"/api/v1/users/{distant.Id}/mfa")).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await manager.DeleteAsync($"/api/v1/users/{manager.Id}/mfa")).Code.Should().Be("IDENTITY.SELF_MODIFICATION_FORBIDDEN", "that would turn it off without a code");
        (await manager.DeleteAsync($"/api/v1/users/{Guid.NewGuid()}/mfa")).Code.Should().Be("IDENTITY.USER_NOT_FOUND");
        (await helpDesk.DeleteAsync($"/api/v1/users/{manager.Id}/mfa")).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await owner.GetAsync("/api/v1/auth/mfa"))["enabled"].GetBoolean().Should().BeTrue();
    }

    [Fact] // BR-01-023, US-01-17: an approval is a sign-in for one operation
    public async Task An_approval_at_the_counter_needs_the_code_too()
    {
        var cashier = await _pharmacy.UserAsync(SystemRoles.Cashier);
        var manager = await _pharmacy.UserAsync(SystemRoles.Manager);
        Task<ApiResponse> AskAsync(string? code) => cashier.PostAsync($"/api/v1/branches/{_pharmacy.BranchId}/auth/override",
            new { overriderEmail = manager.Email, password = TestPharmacy.Password, code, permission = "sales.sales.void", contextType = OverrideContexts.SaleVoid, contextHash = new string('b', 64) });

        await RequireAsync(true);
        (await AskAsync(null)).Code.Should().Be("IDENTITY.OVERRIDE_DENIED", "the manager still has to enroll");
        await RequireAsync(false);

        var authenticator = await manager.UseAuthenticatorAsync();
        var missing = await AskAsync(null);
        var wrong = await AskAsync(authenticator.WrongCode());
        (missing.Status, missing.Code, missing["title"].GetString()).Should().Be((403, "IDENTITY.OVERRIDE_DENIED", wrong["title"].GetString()), "the answer does not tell that the password was right");
        (await AskAsync(authenticator.Code())).Status.Should().Be(200);
        (await AskAsync(authenticator.Code())).Status.Should().Be(403, "the code was used");
        (await _pharmacy.SecondStepAsync(await _pharmacy.FirstStepAsync(manager), authenticator.Code())).Status.Should().Be(400, "also for a sign-in");
        (await _pharmacy.ScalarAsync<string>("SELECT string_agg(after_json->>'refusal', ',' ORDER BY occurred_at, id) FROM platform.audit_logs WHERE action = 'IDENTITY.OVERRIDE_DENIED' AND entity_id = @u", ("u", manager.Id)))
            .Should().Be("IDENTITY.MFA_ENROLLMENT_REQUIRED,MfaCodeMissing,IDENTITY.MFA_CODE_INVALID,IDENTITY.MFA_CODE_INVALID");
    }

    [Fact] // docs/operations/RUNBOOK.md: the owner lost the telephone, or the key of the server is gone
    public async Task The_operator_lets_a_locked_out_owner_in_again()
    {
        var owner = await _pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);
        await owner.UseAuthenticatorAsync();

        // Encrypted with another key: the code cannot be checked, and nobody gets in without it.
        await _pharmacy.ExecuteAsync("UPDATE identity.user_mfa_factors SET encrypted_secret = @s WHERE user_id = @u", ("u", owner.Id), ("s", MfaKey.CreateRandom().Encrypt(Totp.CreateSecret(), owner.Id)));
        var refused = await _pharmacy.SecondStepAsync(await _pharmacy.FirstStepAsync(owner), "123456");
        (refused.Status, refused.Code).Should().Be((503, "IDENTITY.MFA_NOT_AVAILABLE"));

        var password = (await _pharmacy.Factory.Services.GetRequiredService<PasswordResets>().ResetOwnerByOperatorAsync(owner.Email, CancellationToken.None)).Value!;

        var signedIn = await _pharmacy.LoginAsync(owner.Email, password);
        (signedIn["mfaRequired"].GetBoolean(), signedIn["restriction"].GetString()).Should().Be((false, "PasswordChangeRequired"));
        (await _pharmacy.ScalarAsync<string>("SELECT actor_type || ' ' || (after_json->>'by') FROM platform.audit_logs WHERE action = 'IDENTITY.MFA_RESET' AND entity_id = @u", ("u", owner.Id))).Should().Be("System operator");
    }

    [Fact] // A secret copied into the row of somebody else is worthless
    public void An_encrypted_secret_belongs_to_one_user_and_one_key()
    {
        var (key, user, secret) = (MfaKey.CreateRandom(), Guid.NewGuid(), Totp.CreateSecret());
        var encrypted = key.Encrypt(secret, user);

        key.Decrypt(encrypted, user).Should().Equal(secret);
        key.Decrypt(encrypted, Guid.NewGuid()).Should().BeNull();
        MfaKey.CreateRandom().Decrypt(encrypted, user).Should().BeNull();
        encrypted[^1] ^= 1;
        key.Decrypt(encrypted, user).Should().BeNull();
        key.Encrypt(secret, user).Should().NotEqual(key.Encrypt(secret, user));
    }

    [Fact] // Old challenges do not stay for good
    public async Task The_daily_clean_up_deletes_old_challenges()
    {
        var user = await _pharmacy.UserAsync(SystemRoles.Cashier);
        await user.UseAuthenticatorAsync();
        await _pharmacy.FirstStepAsync(user);
        await _pharmacy.FirstStepAsync(user);
        await _pharmacy.ExecuteAsync("UPDATE identity.mfa_challenges SET expires_at = expires_at - interval '2 days' WHERE id = (SELECT id FROM identity.mfa_challenges WHERE user_id = @u LIMIT 1)", ("u", user.Id));

        await _pharmacy.Factory.Services.GetServices<Pharmacy.BuildingBlocks.Infrastructure.Jobs.IBackgroundJob>().Single(j => j.Name == "identity.sign-in-cleanup").RunAsync(default);

        (await _pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.mfa_challenges WHERE user_id = @u", ("u", user.Id))).Should().Be(1);
    }
}
