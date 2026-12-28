using System.Security.Cryptography;
using FluentAssertions;
using Npgsql;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

public sealed class ChangePasswordTests(PostgreSqlFixture db) : IClassFixture<PostgreSqlFixture>
{
    private const string Original = "Nile-Pharma-2026";
    private readonly Guid _org = Guid.CreateVersion7();

    private AuthService Auth => new(db.ConnectionString, new TokenService(ECDsa.Create(ECCurve.NamedCurves.nistP256), "pharmacy", TimeProvider.System), MfaKey.CreateRandom(), TimeProvider.System);

    private async Task<(Guid UserId, string Email)> UserAsync(bool mustChange = false)
    {
        var email = $"user{Guid.NewGuid():N}@example.eg";
        var id = await new UserStore(db.ConnectionString, TimeProvider.System).CreateActiveUserAsync(_org, email, "Test", Original, mustChange);
        return (id, email);
    }

    private async Task<string?> RevokeReasonAsync(Guid sessionId)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT revoke_reason FROM identity.sessions WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", sessionId);
        return await command.ExecuteScalarAsync() as string;
    }

    [Fact] // US-01-05-AC1
    public async Task Changing_the_password_keeps_this_session_and_revokes_the_others()
    {
        var (userId, email) = await UserAsync(mustChange: true);
        var current = (await Auth.LoginAsync(email, Original, null, null)).Value!.Session!;
        var other = (await Auth.LoginAsync(email, Original, null, null)).Value!.Session!;

        var result = await Auth.ChangePasswordAsync(userId, current.SessionId, Original, "Delta-Clinic-77");

        result.IsSuccess.Should().BeTrue();
        (await RevokeReasonAsync(other.SessionId)).Should().Be("PasswordChanged");
        (await RevokeReasonAsync(current.SessionId)).Should().BeNull();
        (await Auth.LoginAsync(email, Original, null, null)).IsSuccess.Should().BeFalse();
        (await Auth.LoginAsync(email, "Delta-Clinic-77", null, null)).IsSuccess.Should().BeTrue();
        (await new UserStore(db.ConnectionString, TimeProvider.System).GetProfileAsync(userId))!.MustChangePassword.Should().BeFalse();
    }

    [Fact] // US-01-05-AC2
    public async Task Policy_violations_are_returned_as_field_errors()
    {
        var (userId, email) = await UserAsync();
        var session = (await Auth.LoginAsync(email, Original, null, null)).Value!.Session!;

        var result = await Auth.ChangePasswordAsync(userId, session.SessionId, Original, "abc");

        result.Error!.Code.Should().Be("COMMON.VALIDATION_FAILED");
        result.Error.FieldErrors!["newPassword"].Should().Contain("IDENTITY.PASSWORD_TOO_SHORT");
    }

    [Fact] // US-01-05-AC3: the last 5 passwords (including the current one) cannot be reused
    public async Task The_last_five_passwords_cannot_be_reused()
    {
        var (userId, email) = await UserAsync();
        var session = (await Auth.LoginAsync(email, Original, null, null)).Value!.Session!;
        string[] sequence = ["Rotation-Pass-01", "Rotation-Pass-02", "Rotation-Pass-03", "Rotation-Pass-04", "Rotation-Pass-05"];
        var previous = Original;
        foreach (var next in sequence)
        {
            (await Auth.ChangePasswordAsync(userId, session.SessionId, previous, next)).IsSuccess.Should().BeTrue();
            previous = next;
        }

        var reused = await Auth.ChangePasswordAsync(userId, session.SessionId, previous, "Rotation-Pass-01");
        reused.Error!.FieldErrors!["newPassword"].Should().Contain("IDENTITY.PASSWORD_REUSED");

        // The original password is now 6 changes back and may be used again.
        (await Auth.ChangePasswordAsync(userId, session.SessionId, previous, Original)).IsSuccess.Should().BeTrue();
    }

    [Fact] // US-01-05-AC4
    public async Task A_wrong_current_password_is_refused_without_revoking_sessions()
    {
        var (userId, email) = await UserAsync();
        var current = (await Auth.LoginAsync(email, Original, null, null)).Value!.Session!;
        var other = (await Auth.LoginAsync(email, Original, null, null)).Value!.Session!;

        var result = await Auth.ChangePasswordAsync(userId, current.SessionId, "Not-My-Password-1", "Delta-Clinic-77");

        result.Error!.Code.Should().Be("IDENTITY.CURRENT_PASSWORD_INVALID");
        (await RevokeReasonAsync(other.SessionId)).Should().BeNull();
    }

    [Fact] // US-01-05-AC4: wrong current passwords count toward the lockout
    public async Task Five_wrong_current_passwords_lock_the_account()
    {
        var (userId, email) = await UserAsync();
        var session = (await Auth.LoginAsync(email, Original, null, null)).Value!.Session!;
        for (var i = 0; i < 5; i++)
        {
            await Auth.ChangePasswordAsync(userId, session.SessionId, "Not-My-Password-1", "Delta-Clinic-77");
        }

        (await Auth.LoginAsync(email, Original, null, null)).Error!.Code.Should().Be("IDENTITY.ACCOUNT_LOCKED");
    }
}
