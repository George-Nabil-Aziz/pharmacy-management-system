using System.Security.Cryptography;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>Setting a password: policy, history and temporary passwords (FR-01-012).</summary>
internal static class UserPasswords
{
    // Without characters that are easily confused when read aloud or copied by hand (0/O, 1/l/I).
    private const string TemporaryAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";

    /// <summary>
    /// Stores the new password when it meets the policy and is none of the last 5; otherwise returns the field error.
    /// </summary>
    public static async Task<Error?> ChangeAsync(DbSession s, Guid userId, string email, string? currentHash, string newPassword, string field, DateTime now)
    {
        var violations = PasswordPolicy.Check(newPassword, email).ToList();
        if (violations.Count == 0 && await IsRecentAsync(s, userId, currentHash, newPassword))
        {
            violations.Add("IDENTITY.PASSWORD_REUSED");
        }

        if (violations.Count > 0)
        {
            return new Error("COMMON.VALIDATION_FAILED", "The new password does not meet the password rules.", ErrorKind.Validation,
                new Dictionary<string, string[]> { [field] = [.. violations] });
        }

        await StoreAsync(s, userId, currentHash, newPassword, mustChange: false, now);
        return null;
    }

    public static async Task StoreAsync(DbSession s, Guid userId, string? currentHash, string newPassword, bool mustChange, DateTime now)
    {
        if (currentHash is not null)
        {
            await s.ExecuteAsync("INSERT INTO identity.password_history (user_id, password_hash, created_at) VALUES (@u, @h, @now)",
                ("u", userId), ("h", currentHash), ("now", now));
        }

        await s.ExecuteAsync("UPDATE identity.users SET password_hash = @h, must_change_password = @m, security_stamp = @stamp, updated_at = @now WHERE id = @u",
            ("h", Hash(newPassword)), ("m", mustChange), ("stamp", Guid.NewGuid()), ("now", now), ("u", userId));
    }

    public static string Hash(string password) => UserStore.Hasher.HashPassword(new object(), password);

    /// <summary>12 random characters that meet the policy (US-01-12-AC1).</summary>
    public static string GenerateTemporary(string email)
    {
        string password;
        do
        {
            password = RandomNumberGenerator.GetString(TemporaryAlphabet, 12);
        }
        while (PasswordPolicy.Check(password, email).Count > 0);

        return password;
    }

    private static async Task<bool> IsRecentAsync(DbSession s, Guid userId, string? currentHash, string candidate)
    {
        if (currentHash is not null && Credentials.Matches(currentHash, candidate))
        {
            return true;
        }

        var history = await s.QueryAsync("SELECT password_hash FROM identity.password_history WHERE user_id = @u ORDER BY created_at DESC LIMIT @n",
            r => r.GetString(0), ("u", userId), ("n", PasswordPolicy.HistoryDepth - 1));
        return history.Any(h => Credentials.Matches(h, candidate));
    }
}
