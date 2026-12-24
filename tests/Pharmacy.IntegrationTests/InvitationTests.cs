using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

public sealed class InvitationTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Chosen = "Delta-Clinic-77";

    private async Task<ApiResponse> InviteAsync(TestUser actor, string email, string role = SystemRoles.Cashier, Guid? branchId = null, bool allBranches = false, string? language = null)
        => await actor.PostAsync("/api/v1/users/invitations", new
        {
            email,
            fullName = "Sara Adel",
            preferredLanguage = language,
            roleIds = new[] { await pharmacy.RoleIdAsync(role) },
            branches = allBranches ? [] : new[] { new { branchId = branchId ?? pharmacy.BranchId, isDefault = true } },
            allBranches,
        });

    private static string NewEmail() => $"sara{Guid.NewGuid():N}@example.eg";

    private Task<ApiResponse> AcceptAsync(string token, string password = Chosen) => pharmacy.AnonymousAsync("/api/v1/auth/invitations/accept", new { token, password });

    [Fact] // US-01-11-AC1, AC2, TS-01-054, TS-01-055 (API part)
    public async Task An_invited_user_chooses_a_password_and_signs_in()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var email = NewEmail();

        var invited = await InviteAsync(manager, email);

        invited.Status.Should().Be(201);
        invited["status"].GetString().Should().Be("Invited");
        var id = invited["userId"].GetGuid();
        (await pharmacy.LastEmailAsync(email)).Should().Contain("مرحبًا Sara Adel").And.Contain("صيدلية النور").And.Contain("/accept-invitation?token=");
        (await pharmacy.ScalarAsync<bool>("SELECT expires_at - issued_at = interval '72 hours' FROM identity.user_tokens WHERE user_id = @u AND kind = 'Invitation'", ("u", id))).Should().BeTrue();
        (await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'IDENTITY.USER_CREATED' AND entity_id = @u", ("u", id)))
            .Should().Contain("CASHIER").And.Contain(pharmacy.BranchId.ToString());
        (await pharmacy.LoginAsync(email, Chosen)).Status.Should().Be(401);

        var token = await pharmacy.LastTokenAsync(email);
        var info = await pharmacy.AnonymousAsync("/api/v1/auth/invitations/validate", new { token });
        info["email"].GetString().Should().Be("s***@example.eg");
        info["organizationName"].GetString().Should().Be("صيدلية النور");

        var weak = await AcceptAsync(token, "abc");
        weak["errors"].GetProperty("password")[0].GetString().Should().Be("IDENTITY.PASSWORD_TOO_SHORT");
        (await AcceptAsync(token)).Status.Should().Be(204);
        (await AcceptAsync(token)).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");

        (await pharmacy.LoginAsync(email, Chosen))["restriction"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await pharmacy.AuditCountAsync("IDENTITY.USER_ACTIVATED", id)).Should().Be(1);
    }

    [Fact] // US-01-11-AC3, AC4, AC5, TS-01-056, TS-01-057
    public async Task Resend_replaces_the_link_and_revoke_ends_it()
    {
        var email = NewEmail();
        var id = (await InviteAsync(pharmacy.Owner, email, language: "en"))["userId"].GetGuid();
        (await pharmacy.LastEmailAsync(email)).Should().Contain("created an account for you");
        var first = await pharmacy.LastTokenAsync(email);

        (await pharmacy.Owner.PostAsync($"/api/v1/users/{id}/invitation/resend")).Status.Should().Be(204);
        (await AcceptAsync(first)).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");
        (await pharmacy.AuditCountAsync("IDENTITY.INVITATION_RESENT", id)).Should().Be(1);

        await pharmacy.ExecuteAsync("UPDATE identity.user_tokens SET expires_at = now() - interval '1 second' WHERE user_id = @u", ("u", id));
        (await AcceptAsync(await pharmacy.LastTokenAsync(email))).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");
        (await pharmacy.Owner.GetAsync($"/api/v1/users/{id}"))["status"].GetString().Should().Be("Invited");

        await pharmacy.Owner.PostAsync($"/api/v1/users/{id}/invitation/resend");
        var last = await pharmacy.LastTokenAsync(email);
        (await pharmacy.Owner.DeleteAsync($"/api/v1/users/{id}/invitation")).Status.Should().Be(204);
        (await AcceptAsync(last)).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");
        (await pharmacy.Owner.GetAsync($"/api/v1/users/{id}"))["status"].GetString().Should().Be("Deactivated");
        (await pharmacy.AuditCountAsync("IDENTITY.USER_DEACTIVATED", id)).Should().Be(1);

        (await pharmacy.Owner.PostAsync($"/api/v1/users/{id}/invitation/resend")).Code.Should().Be("IDENTITY.INVALID_STATUS_TRANSITION");
        (await pharmacy.Owner.DeleteAsync($"/api/v1/users/{Guid.NewGuid()}/invitation")).Code.Should().Be("IDENTITY.USER_NOT_FOUND");
    }

    [Fact] // US-01-11-AC6, AC7, AC8, TS-01-058, TS-01-059
    public async Task Escalation_scope_permission_and_duplicates_are_refused()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var email = NewEmail();

        (await InviteAsync(manager, email, SystemRoles.Owner)).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await InviteAsync(manager, email, branchId: pharmacy.OtherBranchId)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await InviteAsync(manager, email, allBranches: true)).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await InviteAsync(await pharmacy.UserAsync(SystemRoles.Pharmacist), email)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.users WHERE email = @e", ("e", email))).Should().Be(0);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.emails WHERE recipient = @e", ("e", email))).Should().Be(0);

        (await InviteAsync(manager, email)).Status.Should().Be(201);
        (await InviteAsync(manager, email.ToUpperInvariant())).Code.Should().Be("IDENTITY.EMAIL_ALREADY_EXISTS");
    }

    [Fact] // FR-01-018
    public async Task Guessing_tokens_is_limited_per_ip()
    {
        for (var i = 0; i < 10; i++) await pharmacy.AnonymousAsync("/api/v1/auth/invitations/validate", new { token = "x" }, "10.78.0.1");

        (await pharmacy.AnonymousAsync("/api/v1/auth/invitations/accept", new { token = "x", password = Chosen }, "10.78.0.1")).Status.Should().Be(429);
    }
}
