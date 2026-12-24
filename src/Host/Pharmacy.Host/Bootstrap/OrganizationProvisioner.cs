using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Infrastructure;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;

namespace Pharmacy.Host.Bootstrap;

public sealed record OrganizationDefinition(string Name, string? LegalName);

public sealed record BranchDefinition(string Code, string Name, string TimeZone);

public sealed record OwnerDefinition(string Email, string FullName, string TemporaryPassword);

public sealed record ProvisioningDefinition(OrganizationDefinition Organization, BranchDefinition Branch, OwnerDefinition Owner);

public sealed record ProvisioningResult(Guid OrganizationId, Guid BranchId, Guid OwnerUserId);

/// <summary>
/// Creates the pharmacy (organization), its branch and the Owner account in one transaction (US-02-04-AC1/AC8).
/// The Owner signs in with the temporary password and must change it (US-01-12). The first release serves one
/// organization, so a second one is refused unless explicitly allowed (ADR-011, DEFERRED-SCOPE D-01).
/// Settings are not written: absent rows mean the registry defaults apply.
/// </summary>
public sealed partial class OrganizationProvisioner(string connectionString, TimeProvider clock)
{
    [GeneratedRegex("^[A-Z0-9]{3,8}$")]
    private static partial Regex BranchCodePattern();

    public async Task<Result<ProvisioningResult>> ProvisionAsync(ProvisioningDefinition definition, bool allowAdditionalOrganization, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var invalid = Validate(definition);
        if (invalid is not null)
        {
            return Result<ProvisioningResult>.Failure(invalid);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);

        await using (var existing = new NpgsqlCommand("SELECT count(*) FROM org.organizations", connection, tx))
        {
            if (!allowAdditionalOrganization && (long)(await existing.ExecuteScalarAsync(cancellationToken))! > 0)
            {
                return Result<ProvisioningResult>.Failure(new Error("ORG.ALREADY_PROVISIONED",
                    "The pharmacy is already set up. Adding another organization is not part of the first release.", ErrorKind.Conflict));
            }
        }

        if (await UserStore.EmailInUseAsync(connection, tx, definition.Owner.Email, cancellationToken))
        {
            return Result<ProvisioningResult>.Failure(new Error("ORG.OWNER_EMAIL_IN_USE", "This e-mail already belongs to a user.", ErrorKind.Conflict));
        }

        var organizationId = Guid.CreateVersion7();
        var branchId = Guid.CreateVersion7();

        await using (var org = new NpgsqlCommand("INSERT INTO org.organizations (id, name, legal_name, created_at) VALUES (@id, @name, @legal, @now)", connection, tx))
        {
            org.Parameters.AddWithValue("id", organizationId);
            org.Parameters.AddWithValue("name", definition.Organization.Name.Trim());
            org.Parameters.AddWithValue("legal", (object?)definition.Organization.LegalName?.Trim() ?? DBNull.Value);
            org.Parameters.AddWithValue("now", now);
            await org.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var branch = new NpgsqlCommand("INSERT INTO org.branches (id, organization_id, code, name, time_zone, created_at) VALUES (@id, @org, @code, @name, @tz, @now)", connection, tx))
        {
            branch.Parameters.AddWithValue("id", branchId);
            branch.Parameters.AddWithValue("org", organizationId);
            branch.Parameters.AddWithValue("code", definition.Branch.Code);
            branch.Parameters.AddWithValue("name", definition.Branch.Name.Trim());
            branch.Parameters.AddWithValue("tz", definition.Branch.TimeZone);
            branch.Parameters.AddWithValue("now", now);
            await branch.ExecuteNonQueryAsync(cancellationToken);
        }

        var ownerId = await UserStore.InsertActiveUserAsync(connection, tx, organizationId, definition.Owner.Email, definition.Owner.FullName.Trim(),
            definition.Owner.TemporaryPassword, mustChangePassword: true, now, cancellationToken);

        var session = new DbSession(connection, tx, ownsConnection: false, cancellationToken);
        await RoleStore.SeedSystemRolesAsync(session, organizationId);
        await RoleStore.AssignSystemRoleAsync(session, organizationId, ownerId, SystemRoles.Owner);
        await session.ExecuteAsync("UPDATE identity.users SET all_branches = true WHERE id = @u", ("u", ownerId));
        await CatalogSeed.SeedAsync(session, organizationId);

        var after = JsonSerializer.Serialize(new { organization = definition.Organization.Name, branch = definition.Branch.Code, ownerUserId = ownerId });
        await AuditWriter.WriteAsync(connection, tx, new AuditEntry(organizationId, branchId, ownerId, "ORG.ORGANIZATION_PROVISIONED", "Organization", organizationId,
            null, after, Guid.NewGuid().ToString("N")), cancellationToken);

        await tx.CommitAsync(cancellationToken);
        return Result<ProvisioningResult>.Success(new ProvisioningResult(organizationId, branchId, ownerId));
    }

    private static Error? Validate(ProvisioningDefinition definition)
    {
        var errors = new Dictionary<string, List<string>>();
        void Add(string field, string code)
        {
            if (!errors.TryGetValue(field, out var list))
            {
                errors[field] = list = [];
            }

            list.Add(code);
        }

        if (string.IsNullOrWhiteSpace(definition.Organization.Name)) Add("organization.name", "COMMON.REQUIRED");
        if (string.IsNullOrWhiteSpace(definition.Branch.Name)) Add("branch.name", "COMMON.REQUIRED");
        if (!BranchCodePattern().IsMatch(definition.Branch.Code ?? string.Empty)) Add("branch.code", "ORG.BRANCH_CODE_INVALID");
        if (!IsKnownTimeZone(definition.Branch.TimeZone)) Add("branch.timeZone", "ORG.TIME_ZONE_INVALID");
        if (string.IsNullOrWhiteSpace(definition.Owner.FullName)) Add("owner.fullName", "COMMON.REQUIRED");
        var email = EmailAddress.Normalize(definition.Owner.Email);
        if (email.Length is < 3 or > 254 || !email.Contains('@', StringComparison.Ordinal)) Add("owner.email", "COMMON.EMAIL_INVALID");
        foreach (var violation in PasswordPolicy.Check(definition.Owner.TemporaryPassword ?? string.Empty, email))
        {
            Add("owner.temporaryPassword", violation);
        }

        return errors.Count == 0
            ? null
            : new Error("COMMON.VALIDATION_FAILED", "Validation failed.", ErrorKind.Validation, errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));
    }

    private static bool IsKnownTimeZone(string? id)
    {
        // Accept IANA ids only (e.g. Africa/Cairo); Windows ids and free text such as "Cairo" are refused.
        if (string.IsNullOrWhiteSpace(id) || !id.Contains('/', StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
    }
}
