using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;

namespace Pharmacy.IntegrationTests;

/// <summary>What the person who looks after the server relies on (docs/operations).</summary>
public sealed class OperatorTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private Task<BuildingBlocks.Domain.Result<string>> ResetAsync(string email)
        => pharmacy.Factory.Services.GetRequiredService<PasswordResets>().ResetOwnerByOperatorAsync(email, CancellationToken.None);

    [Fact] // docs/operations/RUNBOOK.md "Forgotten owner password"; SPEC-10 §8.3 row 5
    public async Task The_operator_gives_an_owner_a_temporary_password()
    {
        var owner = await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);
        for (var i = 0; i < 5; i++) await pharmacy.LoginAsync(owner.Email, "Wrong-Pass-123");
        (await pharmacy.LoginAsync(owner.Email)).Code.Should().Be("IDENTITY.ACCOUNT_LOCKED");

        var password = (await ResetAsync(owner.Email.ToUpperInvariant())).Value!;

        (await pharmacy.LoginAsync(owner.Email)).Status.Should().Be(401, "the old password is gone");
        (await pharmacy.LoginAsync(owner.Email, password))["restriction"].GetString().Should().Be("PasswordChangeRequired");
        (await owner.GetAsync("/api/v1/auth/me")).Status.Should().Be(401, "every session has ended");
        (await pharmacy.ScalarAsync<string>("SELECT actor_type || ' ' || (after_json->>'by') FROM platform.audit_logs WHERE action = 'IDENTITY.PASSWORD_RESET_COMPLETED' AND entity_id = @u", ("u", owner.Id)))
            .Should().Be("System operator");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE strpos(coalesce(after_json::text, ''), @p) > 0", ("p", password))).Should().Be(0);
    }

    [Theory]
    [InlineData(SystemRoles.Manager)]
    [InlineData(null)]
    public async Task The_operator_command_is_only_for_owners(string? role)
    {
        var user = role is null ? null : await pharmacy.UserAsync(role);

        (await ResetAsync(user?.Email ?? "nobody@example.eg")).Error!.Code.Should().Be("IDENTITY.USER_NOT_FOUND");

        if (user is not null)
        {
            (await user.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);
            (await pharmacy.AuditCountAsync("IDENTITY.PASSWORD_RESET_COMPLETED", user.Id)).Should().Be(0);
        }
    }

    [Fact]
    public async Task The_password_does_not_change_when_the_reset_cannot_be_audited()
    {
        var owner = await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);

        await pharmacy.DuringAsync("platform.audit_logs", Faults.Error, () => FluentActions.Awaiting(() => ResetAsync(owner.Email)).Should().ThrowAsync<Exception>());

        (await pharmacy.LoginAsync(owner.Email)).Status.Should().Be(200);
    }

    [Fact] // docs/operations/RUNBOOK.md "Audit log": the reason must be in the log file, because the user only sees a general message
    public async Task A_failed_audit_entry_is_an_error_in_the_log_file()
    {
        var folder = Directory.CreateTempSubdirectory("pms-log-").FullName;
        try
        {
            using (var factory = pharmacy.Factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Serilog:Using:0"] = "Serilog.Sinks.File", // the settings that install.ps1 writes
                ["Serilog:WriteTo:0:Name"] = "File",
                ["Serilog:WriteTo:0:Args:path"] = Path.Combine(folder, "api-.log"),
                ["Serilog:WriteTo:0:Args:rollingInterval"] = "Day",
                ["Serilog:WriteTo:0:Args:formatter"] = "Serilog.Formatting.Compact.CompactJsonFormatter, Serilog.Formatting.Compact",
            }))))
            {
                using var client = factory.CreateClient();
                var token = factory.Services.GetRequiredService<TokenService>();
                var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u AND revoked_at IS NULL LIMIT 1", ("u", pharmacy.OwnerId));
                client.DefaultRequestHeaders.Authorization = new("Bearer", token.CreateAccessToken(pharmacy.OwnerId, pharmacy.OrganizationId, session));
                var user = await pharmacy.UserAsync(SystemRoles.Cashier);
                await pharmacy.DuringAsync("platform.audit_logs", Faults.Error, async () =>
                {
                    using var body = System.Net.Http.Json.JsonContent.Create(new { mode = "temporaryPassword" });
                    using var response = await client.PostAsync(new Uri($"/api/v1/users/{user.Id}/password-reset", UriKind.Relative), body);
                    (await response.Content.ReadAsStringAsync()).Should().Contain("AUDIT.WRITE_FAILED");
                });
            }

            var log = await File.ReadAllTextAsync(Directory.GetFiles(folder).Should().ContainSingle().Subject);
            log.Split('\n').Should().Contain(l => l.Contains("\"@l\":\"Error\"", StringComparison.Ordinal) && l.Contains("IDENTITY.PASSWORD_RESET_COMPLETED", StringComparison.Ordinal)
                && l.Contains("injected fault", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
