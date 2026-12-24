using System.Data.Common;
using FluentAssertions;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Organization.Infrastructure;
using Pharmacy.Modules.Organization.Infrastructure.DocumentNumbers;

namespace Pharmacy.IntegrationTests;

/// <summary>US-02-05 (organization profile) and US-02-06 (branches).</summary>
public sealed class OrganizationProfileTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Profile = "/api/v1/organization";
    private const string Branches = "/api/v1/branches";

    private static object OrganizationBody(string legalName = "Nile Pharmacies LLC", string? tax = "123456789", string phone = "+20 2 2555 0000") => new
    {
        nameAr = "صيدليات النيل", nameEn = "Nile Pharmacies", legalName, taxRegistrationNumber = tax, commercialRegistrationNumber = "CR-1/2",
        governorate = "Cairo", city = "Nasr City", addressLine = "12 Abbas El Akkad St.", phone, email = "info@nile-pharma.example",
    };

    private static object BranchBody(string code, string? timeZone = null, string phone = "+2034440000", string governorate = "Alexandria", string nameEn = "Alexandria Branch") => new
    {
        code, nameAr = "فرع الإسكندرية", nameEn, governorate, city = "Alexandria", addressLine = "5 El Horreya Road", phone, timeZone, licenseExpiryDate = "2020-01-31",
    };

    private static string NewCode() => "T" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private static IEnumerable<string?> Codes(ApiResponse response) => response["errors"].EnumerateObject().SelectMany(e => e.Value.EnumerateArray()).Select(c => c.GetString());

    [Fact] // US-02-05-AC1/AC2/AC3, TS-02-025, TS-02-026
    public async Task The_owner_reads_and_updates_the_profile_and_a_stale_etag_is_refused()
    {
        var read = await pharmacy.Owner.GetAsync(Profile);
        read.Status.Should().Be(200);
        read["nameAr"].GetString().Should().NotBeNullOrEmpty();
        read["taxRegistrationNumberVerificationStatus"].GetString().Should().Be("Unverified");
        read["commercialRegistrationNumberVerificationStatus"].GetString().Should().Be("Unverified");

        var updated = await pharmacy.Owner.PutAsync(Profile, OrganizationBody(), read.ETag);
        updated.Status.Should().Be(200);
        updated.ETag.Should().NotBe(read.ETag);
        updated["legalName"].GetString().Should().Be("Nile Pharmacies LLC");
        updated["phone"].GetString().Should().Be("+20225550000");
        (await pharmacy.ScalarAsync<string>("SELECT after_json ->> 'legalName' FROM platform.audit_logs WHERE action = 'ORG.ORGANIZATION_UPDATED' ORDER BY occurred_at DESC LIMIT 1")).Should().Be("Nile Pharmacies LLC");
        (await pharmacy.ScalarAsync<bool>("SELECT before_json ? 'legalName' FROM platform.audit_logs WHERE action = 'ORG.ORGANIZATION_UPDATED' ORDER BY occurred_at DESC LIMIT 1")).Should().BeTrue();

        var stale = await pharmacy.Owner.PutAsync(Profile, OrganizationBody("Other"), read.ETag);
        stale.Status.Should().Be(412);
        stale.Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        (await pharmacy.Owner.PutAsync(Profile, OrganizationBody("Other"))).Status.Should().Be(428);
        (await pharmacy.Owner.GetAsync(Profile))["legalName"].GetString().Should().Be("Nile Pharmacies LLC");

        // edge case: optional registration numbers can be cleared
        var cleared = await pharmacy.Owner.PutAsync(Profile, OrganizationBody(tax: " "), updated.ETag);
        cleared["taxRegistrationNumber"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Fact] // US-02-05-AC4, TS-02-027
    public async Task Invalid_profile_fields_are_reported()
    {
        var response = await pharmacy.Owner.PutAsync(Profile, OrganizationBody(tax: "12345AB", phone: "12345"), "\"1\"");

        response.Status.Should().Be(400);
        response.Code.Should().Be("COMMON.VALIDATION_FAILED");
        Codes(response).Should().BeEquivalentTo("ORG.TAX_REGISTRATION_NUMBER_INVALID", "ORG.PHONE_INVALID");
    }

    [Fact] // US-02-06-AC1, TS-02-030
    public async Task A_new_branch_gets_the_default_time_zone_and_settings()
    {
        var code = NewCode();

        var created = await pharmacy.Owner.PostAsync(Branches, BranchBody(code.ToLowerInvariant()));

        created.Status.Should().Be(201);
        created["code"].GetString().Should().Be(code);
        created["status"].GetString().Should().Be("Active");
        created["timeZone"].GetString().Should().Be("Africa/Cairo");
        created["licenseExpiryDate"].GetString().Should().Be("2020-01-31");
        (await pharmacy.AuditCountAsync("ORG.BRANCH_CREATED", created.Id)).Should().Be(1);
        var settings = await pharmacy.Owner.GetAsync($"{Branches}/{created.Id}/settings");
        settings["items"].EnumerateArray().Should().OnlyContain(i => i.GetProperty("source").GetString() != "Branch");
        (await pharmacy.Owner.GetAsync($"{Branches}/{created.Id}")).ETag.Should().Be(created.ETag);
    }

    [Fact] // US-02-06-AC2, TS-02-031
    public async Task A_code_is_unique_without_regard_to_case_also_for_simultaneous_requests()
    {
        (await pharmacy.Owner.PostAsync(Branches, BranchBody("alx02"))).Code.Should().Be("ORG.BRANCH_CODE_DUPLICATE");

        var code = NewCode();
        var statuses = (await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => pharmacy.Owner.PostAsync(Branches, BranchBody(code))))).Select(r => r.Status);
        statuses.Should().BeEquivalentTo([201, 409, 409, 409, 409]);
    }

    [Fact] // US-02-06-AC3, TS-02-032
    public async Task The_code_can_change_until_the_first_document_number()
    {
        var branch = await pharmacy.Owner.PostAsync(Branches, BranchBody(NewCode()));
        var code = NewCode();

        var renamed = await pharmacy.Owner.PutAsync($"{Branches}/{branch.Id}", BranchBody(code, "Africa/Cairo"), branch.ETag);
        renamed.Status.Should().Be(200);
        renamed["code"].GetString().Should().Be(code);
        (await pharmacy.AuditCountAsync("ORG.BRANCH_UPDATED", branch.Id)).Should().Be(1);

        await using (var connection = new NpgsqlConnection(pharmacy.ConnectionString))
        {
            await connection.OpenAsync();
            await using var tx = await connection.BeginTransactionAsync();
            await DocumentNumberService.NextAsync(connection, tx, pharmacy.OrganizationId, branch.Id, code, "INV", 2026);
            await tx.CommitAsync();
        }

        var refused = await pharmacy.Owner.PutAsync($"{Branches}/{branch.Id}", BranchBody(NewCode(), "Africa/Cairo"), renamed.ETag);
        refused.Status.Should().Be(409);
        refused.Code.Should().Be("ORG.BRANCH_CODE_IMMUTABLE");
        (await pharmacy.Owner.PutAsync($"{Branches}/{branch.Id}", BranchBody(code, "Africa/Cairo", nameEn: "New name"), renamed.ETag)).Status.Should().Be(200, "other fields can still change");
        (await pharmacy.Owner.PutAsync($"{Branches}/{branch.Id}", BranchBody(code, "Africa/Cairo"), renamed.ETag)).Status.Should().Be(412);
        (await pharmacy.Owner.PutAsync($"{Branches}/{branch.Id}", BranchBody(code, "Africa/Cairo"))).Status.Should().Be(428);
    }

    private sealed class OpenSession : IOpenCashSessionCheck
    {
        public bool IsOpen { get; set; } = true;

        public Task<bool> HasOpenSessionAsync(DbTransaction transaction, Guid organizationId, Guid branchId, CancellationToken cancellationToken) => Task.FromResult(IsOpen);
    }

    [Fact] // US-02-06-AC4, TS-02-033; Sales registers the real check
    public async Task The_time_zone_cannot_change_while_a_cash_session_is_open()
    {
        var branch = await pharmacy.Owner.PostAsync(Branches, BranchBody(NewCode()));
        var session = new OpenSession();
        var service = new BranchService(new Db(pharmacy.ConnectionString), TimeProvider.System, [session]);
        var actor = new BuildingBlocks.Application.Actor(pharmacy.OwnerId, pharmacy.OrganizationId, Guid.NewGuid(), "Owner", new HashSet<string>(), new HashSet<string>(), true, [], false);
        var request = new BranchRequest(branch["code"].GetString(), "فرع", "Branch", "Alexandria", "Alexandria", "5 El Horreya Road", "+2034440000", null, "Europe/London", null, null, null);

        var blocked = await service.UpdateAsync(actor, branch.Id, request, branch.ETag!, CancellationToken.None);
        blocked.Error!.Code.Should().Be("ORG.TIME_ZONE_CHANGE_BLOCKED");

        session.IsOpen = false;
        (await service.UpdateAsync(actor, branch.Id, request, branch.ETag!, CancellationToken.None)).Value!.TimeZone.Should().Be("Europe/London");
    }

    [Fact] // US-02-06-AC5, TS-02-034
    public async Task Invalid_branch_fields_are_all_reported()
    {
        var response = await pharmacy.Owner.PostAsync(Branches, BranchBody("1AB", "Mars/Base", "12345", "Atlantis"));

        response.Status.Should().Be(400);
        Codes(response).Should().BeEquivalentTo("ORG.BRANCH_CODE_INVALID", "ORG.TIME_ZONE_INVALID", "ORG.PHONE_INVALID", "ORG.ADDRESS_INVALID");
    }

    [Fact] // US-02-05-AC6, US-02-06-AC6/AC7, TS-02-029, TS-02-035 (the generated matrix covers the other roles)
    public async Task A_manager_sees_only_the_assigned_branches_and_cannot_create_one()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);

        (await manager.PostAsync(Branches, BranchBody(NewCode()))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        var list = await manager.GetAsync(Branches);
        list["items"].EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).Should().Equal(pharmacy.BranchId);
        list["totalCount"].GetInt32().Should().Be(1);
        (await manager.GetAsync($"{Branches}/{pharmacy.OtherBranchId}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await manager.PutAsync(Profile, OrganizationBody(), "\"1\"")).Status.Should().Be(403);

        var all = await pharmacy.Owner.GetAsync($"{Branches}?status=Active&pageSize=100");
        all["items"].EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).Should().Contain([pharmacy.BranchId, pharmacy.OtherBranchId]);
    }
}
