using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>US-01-10 / US-02-10: one evaluator for every endpoint. The matrix is generated from the endpoint table, so new endpoints are covered automatically.</summary>
public sealed partial class AuthorizationTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    // NFR-G-07 (as amended by OD-01-06): the only routes that work without signing in.
    private static readonly HashSet<string> Anonymous = new(StringComparer.Ordinal)
    {
        "/health/live", "/health/ready", "/test/throw",
        "POST /api/v1/auth/login", "POST /api/v1/auth/login/mfa", "POST /api/v1/auth/refresh",
        "POST /api/v1/auth/logout", // ends only the session whose cookie or token is presented; 204 without either (US-01-04-AC2)
        "POST /api/v1/auth/password/forgot", "POST /api/v1/auth/password/reset",
        "POST /api/v1/auth/invitations/validate", "POST /api/v1/auth/invitations/accept", "POST /api/v1/auth/email/confirm",
    };

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex RouteParameter();

    private List<RouteEndpoint> Endpoints()
    {
        using var client = pharmacy.Client();
        return [.. pharmacy.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => !e.RoutePattern.RawText!.StartsWith("/test/unprotected", StringComparison.Ordinal))];
    }

    private static string Path(RouteEndpoint e) => "/" + e.RoutePattern.RawText!.TrimStart('/').TrimEnd('/');

    private static string Method(RouteEndpoint e) => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods[0] ?? "GET";

    private static string Url(RouteEndpoint e, Guid branchId)
        => RouteParameter().Replace(Path(e).Replace("{branchId}", branchId.ToString(), StringComparison.Ordinal), Guid.NewGuid().ToString());

    [Fact] // TS-01-047, AT-08
    public void Every_endpoint_declares_a_policy_or_is_on_the_anonymous_list()
    {
        foreach (var endpoint in Endpoints())
        {
            var name = $"{Method(endpoint)} {Path(endpoint)}";
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            {
                (Anonymous.Contains(name) || Anonymous.Contains(Path(endpoint))).Should().BeTrue($"{name} is anonymous but not on the allow-list");
                continue;
            }

            var policy = endpoint.Metadata.GetMetadata<AccessPolicy>();
            policy.Should().NotBeNull($"{name} must call RequirePermission or RequireSignedIn");
            foreach (var permission in new[] { policy!.Permission, policy.OrPermission }.OfType<string>())
            {
                PermissionCatalog.OrganizationPermissions.Should().Contain(p => p.Code == permission, $"{name} uses it");
            }
        }
    }

    [Fact] // AT-09
    public void Branch_routes_use_the_branchId_parameter_so_the_branch_check_applies()
    {
        foreach (var endpoint in Endpoints().Where(e => Path(e).StartsWith("/api/v1/branches/{", StringComparison.Ordinal)))
        {
            Path(endpoint).Should().StartWith("/api/v1/branches/{branchId}");
        }
    }

    [Fact] // TS-01-047
    public async Task An_endpoint_without_a_policy_is_denied_even_to_the_owner()
    {
        var response = await pharmacy.Owner.GetAsync("/test/unprotected");

        response.Status.Should().Be(403);
        response.Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }

    /* The part of these criteria that denies the permission; the part about another organization is deferred (D-03):
       US-03-01-AC6, US-03-02-AC7, US-03-04-AC9, US-03-05-AC7, US-03-06-AC9, US-03-09-AC4, US-03-10-AC4, US-04-11-AC8, US-04-12-AC6, US-04-13-AC7, US-06-01-AC6, US-06-02-AC5, US-06-04-AC5, US-06-08-AC6, US-06-11-AC5,
       US-09-04-AC6, US-09-06-AC4, US-09-09-AC3, US-09-11-AC3, US-09-12-AC3, US-09-17-AC3, US-09-21-AC3 (TS-09-029, TS-09-042, TS-09-061, TS-09-069, TS-09-073, TS-09-093),
       US-08-02-AC4, US-08-03-AC6, US-08-06-AC4, US-08-08-AC7, US-08-09-AC5, US-08-10-AC4, US-10-02-AC7 */
    [Fact] // TS-01-053, TS-01-048: endpoint x system role
    public async Task Every_role_without_the_permission_is_denied_on_every_endpoint()
    {
        var endpoints = Endpoints().Where(e => e.Metadata.GetMetadata<AccessPolicy>()?.Permission is not null).ToList();
        endpoints.Should().NotBeEmpty();
        foreach (var role in SystemRoles.All.Select(r => r.Code))
        {
            var user = await pharmacy.UserAsync(role);
            var denied = endpoints.Where(e => !e.Metadata.GetMetadata<AccessPolicy>()!.Allows(SystemRoles.PermissionsOf(role).Contains));
            await Parallel.ForEachAsync(denied, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (endpoint, _) =>
            {
                var response = await user.SendAsync(new HttpMethod(Method(endpoint)), Url(endpoint, pharmacy.BranchId));
                response.Status.Should().Be(403, $"{role} must not call {Method(endpoint)} {Path(endpoint)}");
                response.Code.Should().Be("IDENTITY.PERMISSION_DENIED");
            });
        }
    }

    /* Unknown branch (404), then permission, then branch scope: US-02-10-AC3. The branch part of: US-04-11-AC8, US-04-12-AC6, US-04-13-AC7, US-06-01-AC7, US-06-02-AC6, US-06-04-AC5, US-06-08-AC6, US-06-11-AC5, US-08-03-AC6, US-08-06-AC4, US-08-09-AC5, US-09-04-AC6, US-09-06-AC5, US-09-09-AC3, US-09-11-AC3, US-09-12-AC3, US-09-17-AC3, US-09-20-AC3 */
    [Theory] // TS-01-049, TS-02-053, TS-02-057 (CS-07)
    [InlineData(SystemRoles.Manager)]
    [InlineData(SystemRoles.Pharmacist)]
    [InlineData(SystemRoles.Cashier)]
    [InlineData(SystemRoles.Inventory)]
    [InlineData(SystemRoles.Accountant)]
    public async Task A_user_of_one_branch_is_denied_on_every_route_of_another_branch(string role)
    {
        var user = await pharmacy.UserAsync(role);
        var routes = Endpoints().Where(e => Path(e).Contains("{branchId}", StringComparison.Ordinal)).ToList();
        routes.Should().NotBeEmpty();
        await Parallel.ForEachAsync(routes, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (endpoint, _) =>
        {
            var name = $"{Method(endpoint)} {Path(endpoint)}";
            var allowed = endpoint.Metadata.GetMetadata<AccessPolicy>()!.Allows(SystemRoles.PermissionsOf(role).Contains);
            var other = await user.SendAsync(new HttpMethod(Method(endpoint)), Url(endpoint, pharmacy.OtherBranchId));
            other.Status.Should().Be(403, name);
            other.Code.Should().Be(allowed ? "IDENTITY.BRANCH_ACCESS_DENIED" : "IDENTITY.PERMISSION_DENIED", name);

            var unknown = await user.SendAsync(new HttpMethod(Method(endpoint)), Url(endpoint, Guid.NewGuid()));
            unknown.Status.Should().Be(404, name);
            unknown.Code.Should().Be("ORG.BRANCH_NOT_FOUND", name);
        });
    }

    [Fact] // US-03-12-AC4: every role may read medicines, so the user here has none (another organization: D-03)
    public async Task A_user_without_a_role_reads_no_medicines()
    {
        var medicine = await pharmacy.MedicineAsync();
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.ExecuteAsync("DELETE FROM identity.user_roles WHERE user_id = @u", ("u", user.Id));

        foreach (var url in new[] { CatalogData.Medicines, $"{CatalogData.Medicines}/{medicine.Id}" })
        {
            (await user.GetAsync(url)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        }
    }

    [Fact] // TS-01-051 (US-01-10-AC5)
    public async Task Organization_wide_scope_reaches_every_branch_and_an_unassigned_user_reaches_none()
    {
        var accountant = await pharmacy.UserAsync(SystemRoles.Accountant, allBranches: true);
        foreach (var branch in new[] { pharmacy.BranchId, pharmacy.OtherBranchId })
        {
            (await accountant.GetAsync($"/test/branches/{branch}")).Status.Should().Be(200);
        }

        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await cashier.GetAsync($"/test/branches/{pharmacy.BranchId}")).Status.Should().Be(200);
        await pharmacy.ExecuteAsync("DELETE FROM identity.user_branches WHERE user_id = @u", ("u", cashier.Id));
        (await cashier.GetAsync($"/test/branches/{pharmacy.BranchId}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED", "a change applies to the next request, without signing in again (US-01-10-AC7)");
    }

    [Fact] // More requests than the 50 connections of the test pool: none may wait for a connection while holding one
    public async Task Many_simultaneous_requests_do_not_exhaust_the_connection_pool()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => pharmacy.Owner.GetAsync("/api/v1/auth/me")));

        responses.Should().OnlyContain(r => r.Status == 200);
    }

    [Fact]
    public async Task A_malformed_branch_id_is_not_found()
        => (await pharmacy.Owner.GetAsync("/test/branches/not-a-guid")).Status.Should().Be(404);

    [Fact] // US-01-12-AC2, BR-01-023
    public async Task A_user_who_must_change_the_password_can_only_do_that()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Manager);
        await pharmacy.ExecuteAsync("UPDATE identity.users SET must_change_password = true WHERE id = @u", ("u", user.Id));

        (await user.GetAsync("/api/v1/roles")).Code.Should().Be("IDENTITY.PASSWORD_CHANGE_REQUIRED");
        (await user.GetAsync("/api/v1/auth/me"))["restriction"].GetString().Should().Be("PasswordChangeRequired");

        (await user.PostAsync("/api/v1/auth/password/change", new { currentPassword = TestPharmacy.Password, newPassword = "Delta-Clinic-77" })).Status.Should().Be(204);
        (await user.GetAsync("/api/v1/roles")).Status.Should().Be(200);
    }

    [Fact] // US-01-07 edge case: otherwise anyone could throw a colleague out by typing wrong passwords
    public async Task A_lockout_does_not_end_the_existing_session()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Locked', locked_until = now() + interval '15 minutes' WHERE id = @u", ("u", user.Id));

        (await user.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);
    }

    [Theory] // BR-01-004, BR-G-30
    [InlineData("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u")]
    [InlineData("UPDATE identity.sessions SET revoked_at = now() WHERE user_id = @u")]
    public async Task An_access_token_stops_working_when_the_user_or_session_ends(string sql)
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await user.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);

        await pharmacy.ExecuteAsync(sql, ("u", user.Id));

        var response = await user.GetAsync("/api/v1/auth/me");
        response.Status.Should().Be(401);
        response.Code.Should().Be("IDENTITY.SESSION_REVOKED");
    }
}
