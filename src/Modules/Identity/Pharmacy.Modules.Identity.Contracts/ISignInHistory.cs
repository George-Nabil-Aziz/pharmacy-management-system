namespace Pharmacy.Modules.Identity.Contracts;

/// <param name="Succeeded">False for a wrong password or code, also while the account was locked.</param>
public sealed record SignInAttempt(Guid Id, Guid UserId, DateTimeOffset At, bool Succeeded);

/// <summary>Sign-ins of known users. They are not in the audit log (SPEC-01 §8.3), so whoever looks for unusual ones asks here.</summary>
public interface ISignInHistory
{
    /// <summary>In the order of time. A right password that still waits for its second factor is neither a success nor a failure and is left out.</summary>
    Task<IReadOnlyList<SignInAttempt>> ListAsync(Guid organizationId, DateTimeOffset from, DateTimeOffset until, CancellationToken cancellationToken);
}
