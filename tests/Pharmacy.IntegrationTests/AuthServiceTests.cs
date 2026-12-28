using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

public sealed class AuthServiceTests(PostgreSqlFixture db) : IClassFixture<PostgreSqlFixture>
{
    private const string Password = "Nile-Pharma-2026";
    private static readonly ECDsa SigningKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private sealed class MutableClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Guid _org = Guid.CreateVersion7();
    private readonly MutableClock _clock = new(new DateTimeOffset(2026, 11, 11, 8, 0, 0, TimeSpan.Zero));

    private AuthService Auth => new(db.ConnectionString, new TokenService(SigningKey, "pharmacy", _clock), MfaKey.CreateRandom(), _clock);

    private UserStore Users => new(db.ConnectionString, _clock);

    private static string UniqueEmail() => $"user{Guid.NewGuid():N}@example.eg";

    private async Task<(Guid UserId, string Email)> ActiveUserAsync()
    {
        var email = UniqueEmail();
        var id = await Users.CreateActiveUserAsync(_org, email, "Test User", Password);
        return (id, email);
    }

    private async Task<string> StatusOfAsync(Guid userId)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT status FROM identity.users WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", userId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private async Task<(DateTime? RevokedAt, string? Reason)> SessionAsync(Guid sessionId)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT revoked_at, revoke_reason FROM identity.sessions WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", sessionId);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.IsDBNull(0) ? null : reader.GetDateTime(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    [Fact] // US-01-02-AC1
    public async Task Login_with_a_mixed_case_padded_email_issues_tokens_and_a_session()
    {
        var (userId, email) = await ActiveUserAsync();

        var result = await Auth.LoginAsync($"  {email.ToUpperInvariant()} ", Password, "10.0.0.1", "test");

        result.IsSuccess.Should().BeTrue();
        var login = result.Value!.Session!;
        login.ExpiresInSeconds.Should().Be(900);
        login.RefreshToken.Should().NotBeNullOrWhiteSpace();
        (await SessionAsync(login.SessionId)).RevokedAt.Should().BeNull();

        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(login.AccessToken, new TokenValidationParameters
        {
            ValidIssuer = "pharmacy",
            ValidAudience = "pharmacy",
            IssuerSigningKey = new ECDsaSecurityKey(SigningKey),
            LifetimeValidator = (_, _, _, _) => true,
        });
        validation.IsValid.Should().BeTrue();
        validation.Claims["sub"].Should().Be(userId.ToString());
        validation.Claims["org"].Should().Be(_org.ToString());
        validation.Claims["sid"].Should().Be(login.SessionId.ToString());
    }

    [Fact] // US-01-02-AC2: identical failures for wrong password, unknown e-mail and deactivated user
    public async Task Failures_do_not_reveal_whether_the_account_exists()
    {
        var (_, email) = await ActiveUserAsync();
        var (deactivatedId, deactivatedEmail) = await ActiveUserAsync();
        await Users.SetStatusAsync(deactivatedId, "Deactivated");

        var wrongPassword = await Auth.LoginAsync(email, "Wrong-Pass-123", null, null);
        var unknown = await Auth.LoginAsync(UniqueEmail(), Password, null, null);
        var deactivated = await Auth.LoginAsync(deactivatedEmail, Password, null, null);

        foreach (var result in new[] { wrongPassword, unknown, deactivated })
        {
            result.Error!.Code.Should().Be("IDENTITY.INVALID_CREDENTIALS");
            result.Error.Kind.Should().Be(ErrorKind.Unauthenticated);
            result.Error.Message.Should().Be(wrongPassword.Error!.Message);
        }
    }

    [Fact] // US-01-07-AC1, AC2, AC3
    public async Task Five_failures_lock_the_account_for_fifteen_minutes()
    {
        var (userId, email) = await ActiveUserAsync();
        for (var i = 0; i < 4; i++)
        {
            (await Auth.LoginAsync(email, "Wrong-Pass-123", null, null)).Error!.Code.Should().Be("IDENTITY.INVALID_CREDENTIALS");
        }

        var fifth = await Auth.LoginAsync(email, "Wrong-Pass-123", null, null);
        fifth.Error!.Code.Should().Be("IDENTITY.ACCOUNT_LOCKED");
        fifth.Error.Kind.Should().Be(ErrorKind.Locked);
        (await StatusOfAsync(userId)).Should().Be("Locked");

        _clock.Now = _clock.Now.AddMinutes(5);
        var duringLock = await Auth.LoginAsync(email, Password, null, null);
        duringLock.Error!.Code.Should().Be("IDENTITY.ACCOUNT_LOCKED");
        duringLock.Error.Message.Should().Contain("600"); // retry after ≤ 10 minutes

        _clock.Now = _clock.Now.AddMinutes(10).AddSeconds(1);
        (await Auth.LoginAsync(email, Password, null, null)).IsSuccess.Should().BeTrue();
        (await StatusOfAsync(userId)).Should().Be("Active");
    }

    [Fact] // US-01-07-AC4
    public async Task Unknown_emails_lock_exactly_like_real_accounts()
    {
        var email = UniqueEmail();
        for (var i = 0; i < 4; i++)
        {
            (await Auth.LoginAsync(email, "x", null, null)).Error!.Code.Should().Be("IDENTITY.INVALID_CREDENTIALS");
        }

        (await Auth.LoginAsync(email, "x", null, null)).Error!.Code.Should().Be("IDENTITY.ACCOUNT_LOCKED");
        (await Auth.LoginAsync(email, "x", null, null)).Error!.Code.Should().Be("IDENTITY.ACCOUNT_LOCKED");
    }

    [Fact] // US-01-02-AC5
    public async Task The_eleventh_session_revokes_the_least_recently_active_one()
    {
        var (_, email) = await ActiveUserAsync();
        var sessions = new List<Guid>();
        for (var i = 0; i < 10; i++)
        {
            _clock.Now = _clock.Now.AddMinutes(1);
            sessions.Add((await Auth.LoginAsync(email, Password, null, null)).Value!.Session!.SessionId);
        }

        _clock.Now = _clock.Now.AddMinutes(1);
        await Auth.LoginAsync(email, Password, null, null);

        (await SessionAsync(sessions[0])).Reason.Should().Be("SessionLimit");
        (await SessionAsync(sessions[1])).RevokedAt.Should().BeNull();
    }

    [Fact] // US-01-03-AC1, AC2 (CS-12)
    public async Task Refresh_rotates_and_reuse_of_an_old_token_revokes_the_session()
    {
        var (_, email) = await ActiveUserAsync();
        var login = (await Auth.LoginAsync(email, Password, null, null)).Value!.Session!;

        var second = (await Auth.RefreshAsync(login.RefreshToken)).Value!;
        var third = (await Auth.RefreshAsync(second.RefreshToken)).Value!;
        third.RefreshToken.Should().NotBe(second.RefreshToken);

        var reused = await Auth.RefreshAsync(login.RefreshToken);
        reused.Error!.Code.Should().Be("IDENTITY.REFRESH_TOKEN_REUSED");
        (await SessionAsync(login.SessionId)).Reason.Should().Be("TokenReuse");
        (await Auth.RefreshAsync(third.RefreshToken)).Error!.Code.Should().Be("IDENTITY.REFRESH_TOKEN_INVALID");
    }

    [Fact] // US-01-03-AC3: absolute expiry 30 days
    public async Task A_family_older_than_thirty_days_is_refused()
    {
        var (_, email) = await ActiveUserAsync();
        var login = (await Auth.LoginAsync(email, Password, null, null)).Value!.Session!;
        var token = login.RefreshToken;
        for (var day = 0; day < 30; day++)
        {
            _clock.Now = _clock.Now.AddDays(1);
            var refreshed = await Auth.RefreshAsync(token);
            if (!refreshed.IsSuccess)
            {
                break;
            }

            token = refreshed.Value!.RefreshToken;
        }

        _clock.Now = _clock.Now.AddSeconds(1);
        (await Auth.RefreshAsync(token)).Error!.Code.Should().Be("IDENTITY.REFRESH_TOKEN_INVALID");
        (await SessionAsync(login.SessionId)).Reason.Should().Be("Expired");
    }

    [Fact] // US-01-03-AC5: sliding expiry 14 days
    public async Task A_token_unused_for_more_than_fourteen_days_is_refused()
    {
        var (_, email) = await ActiveUserAsync();
        var login = (await Auth.LoginAsync(email, Password, null, null)).Value!.Session!;

        _clock.Now = _clock.Now.AddDays(14).AddSeconds(1);

        (await Auth.RefreshAsync(login.RefreshToken)).Error!.Code.Should().Be("IDENTITY.REFRESH_TOKEN_INVALID");
    }

    [Fact] // US-01-03-AC4
    public async Task Refresh_is_refused_for_a_deactivated_user()
    {
        var (userId, email) = await ActiveUserAsync();
        var login = (await Auth.LoginAsync(email, Password, null, null)).Value!.Session!;
        await Users.SetStatusAsync(userId, "Deactivated");

        (await Auth.RefreshAsync(login.RefreshToken)).Error!.Code.Should().Be("IDENTITY.REFRESH_TOKEN_INVALID");
    }

    [Fact] // US-01-03-AC6 / TS-01-017: exactly one of two concurrent refreshes succeeds
    public async Task Concurrent_refresh_with_the_same_token_succeeds_once()
    {
        for (var run = 0; run < 20; run++)
        {
            var (_, email) = await ActiveUserAsync();
            var login = (await Auth.LoginAsync(email, Password, null, null)).Value!.Session!;

            var results = await Task.WhenAll(Auth.RefreshAsync(login.RefreshToken), Auth.RefreshAsync(login.RefreshToken));

            results.Count(r => r.IsSuccess).Should().Be(1);
            results.Single(r => !r.IsSuccess).Error!.Code.Should().Be("IDENTITY.REFRESH_TOKEN_REUSED");
        }
    }

    [Fact]
    public async Task Logout_revokes_the_session_and_its_refresh_token()
    {
        var (_, email) = await ActiveUserAsync();
        var login = (await Auth.LoginAsync(email, Password, null, null)).Value!.Session!;

        await Auth.LogoutAsync(login.SessionId);

        (await SessionAsync(login.SessionId)).Reason.Should().Be("Logout");
        (await Auth.RefreshAsync(login.RefreshToken)).Error!.Code.Should().Be("IDENTITY.REFRESH_TOKEN_INVALID");
    }
}
