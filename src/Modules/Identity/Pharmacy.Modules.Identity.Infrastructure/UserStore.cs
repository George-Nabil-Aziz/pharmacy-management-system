using Microsoft.AspNetCore.Identity;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>Creates and updates user accounts. Passwords are hashed with ASP.NET Core Identity's PBKDF2 hasher.</summary>
public sealed class UserStore(string connectionString, TimeProvider clock)
{
    internal static readonly PasswordHasher<object> Hasher = new();

    /// <summary>Creates an active user with a password that satisfies the policy (used by the bootstrap command and tests).</summary>
    public async Task<Guid> CreateActiveUserAsync(Guid organizationId, string email, string fullName, string password, bool mustChangePassword = false, CancellationToken cancellationToken = default)
    {
        var normalized = EmailAddress.Normalize(email);
        var violations = PasswordPolicy.Check(password, normalized);
        if (violations.Count > 0)
        {
            throw new ArgumentException($"The password does not meet the policy: {string.Join(", ", violations)}", nameof(password));
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        var id = await InsertActiveUserAsync(connection, tx, organizationId, normalized, fullName, password, mustChangePassword, clock.GetUtcNow().UtcDateTime, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return id;
    }

    /// <summary>True when the (normalized) e-mail already belongs to a user on the platform.</summary>
    public static async Task<bool> EmailInUseAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string email, CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand("SELECT 1 FROM identity.users WHERE email = @email", connection, tx);
        command.Parameters.AddWithValue("email", EmailAddress.Normalize(email));
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    /// <summary>Inserts an active user on the caller's transaction (used when creating a user is part of a larger change).</summary>
    public static async Task<Guid> InsertActiveUserAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid organizationId, string email, string fullName, string password, bool mustChangePassword, DateTime now, CancellationToken cancellationToken = default)
    {
        var id = Guid.CreateVersion7();
        await using var command = new NpgsqlCommand("""
            INSERT INTO identity.users (id, organization_id, email, full_name, password_hash, status, must_change_password, security_stamp, created_at, updated_at)
            VALUES (@id, @org, @email, @name, @hash, 'Active', @mustChange, @stamp, @now, @now)
            """, connection, tx);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("org", organizationId);
        command.Parameters.AddWithValue("email", EmailAddress.Normalize(email));
        command.Parameters.AddWithValue("name", fullName);
        command.Parameters.AddWithValue("hash", Hasher.HashPassword(new object(), password));
        command.Parameters.AddWithValue("mustChange", mustChangePassword);
        command.Parameters.AddWithValue("stamp", Guid.NewGuid());
        command.Parameters.AddWithValue("now", now);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return id;
    }

    public sealed record UserProfile(Guid Id, Guid OrganizationId, string Email, string FullName, string Status, bool MustChangePassword);

    public async Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT id, organization_id, email, full_name, status, must_change_password FROM identity.users WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new UserProfile(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetBoolean(5))
            : null;
    }

    /// <summary>Changes the account status. Deactivation revokes every session immediately (BR-G-30).</summary>
    public async Task SetStatusAsync(Guid userId, string status, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        await using (var update = new NpgsqlCommand("UPDATE identity.users SET status = @s, updated_at = @now, security_stamp = @stamp WHERE id = @id", connection, tx))
        {
            update.Parameters.AddWithValue("s", status);
            update.Parameters.AddWithValue("now", now);
            update.Parameters.AddWithValue("stamp", Guid.NewGuid());
            update.Parameters.AddWithValue("id", userId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        if (status == "Deactivated")
        {
            await using var revoke = new NpgsqlCommand(
                "UPDATE identity.sessions SET revoked_at = @now, revoke_reason = 'UserDeactivated' WHERE user_id = @id AND revoked_at IS NULL", connection, tx);
            revoke.Parameters.AddWithValue("now", now);
            revoke.Parameters.AddWithValue("id", userId);
            await revoke.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }
}
