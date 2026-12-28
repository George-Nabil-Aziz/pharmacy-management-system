namespace Pharmacy.BuildingBlocks.Application;

/// <summary>
/// The signed-in user of the current request with everything needed for authorization, loaded from the database on
/// every request (never from the client or the token), so a change applies to the next call (FR-01-025).
/// </summary>
/// <param name="Roles">Codes of the system roles. Custom roles have no code: what they allow is in <paramref name="Permissions"/>.</param>
public sealed record Actor(
    Guid UserId,
    Guid OrganizationId,
    Guid SessionId,
    string FullName,
    IReadOnlySet<string> Roles,
    IReadOnlySet<string> Permissions,
    bool AllBranches,
    IReadOnlyList<ActorBranch> Branches,
    bool MustChangePassword,
    string CorrelationId = "")
{
    /// <summary>All branches of the organization, used to tell an unknown branch (404) from an unassigned one (403).</summary>
    public IReadOnlySet<Guid> OrganizationBranchIds { get; init; } = new HashSet<Guid>();

    /// <summary>The highest discount limit of the user's custom roles (US-01-09); the limits of system roles are a setting.</summary>
    public decimal CustomRoleDiscountPercent { get; init; }

    /// <summary>Signs in with a second factor (US-01-18).</summary>
    public bool MfaEnabled { get; init; }

    /// <summary>The rule of the pharmacy for two-step sign-in is about the roles of this user, whether it is turned on or not (US-01-19).</summary>
    public bool MfaExpected { get; init; }

    /// <summary>The rule is on and the user has no second factor yet: only the enrollment is allowed (BR-01-023).</summary>
    public bool MfaEnrollmentRequired { get; init; }

    public bool IsOwner => Roles.Contains("OWNER");

    public bool Can(string permission) => Permissions.Contains(permission);

    public bool HasBranch(Guid branchId) => Branches.Any(b => b.Id == branchId);
}

/// <summary>An active branch in the user's scope.</summary>
public sealed record ActorBranch(Guid Id, string Code, string Name, string TimeZone, bool IsDefault);

/// <summary>Loads the <see cref="Actor"/> of an access token. Returns null when the user or the session is no longer active.</summary>
public interface IActorLoader
{
    Task<Actor?> LoadAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken);

    /// <summary>For work that goes on after the request, when the user may have signed out. Null when the user is no longer active.</summary>
    Task<Actor?> LoadAsync(Guid userId, CancellationToken cancellationToken);
}
