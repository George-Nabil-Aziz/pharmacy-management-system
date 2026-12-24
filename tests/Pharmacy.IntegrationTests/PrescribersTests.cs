using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>T-6.4: prescribers (US-08-02).</summary>
public sealed class PrescribersTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = "/api/v1/prescribers";

    private async Task<ApiResponse> CreateAsync(object body)
    {
        var response = await pharmacy.Owner.PostAsync(Url, body);
        response.Status.Should().Be(201, response.Text);
        return response;
    }

    private async Task<List<string?>> SearchAsync(string query)
        => [.. (await pharmacy.Owner.GetAsync($"{Url}?{query}"))["items"].EnumerateArray().Select(p => p.Text("fullName"))];

    [Fact] // US-08-02-AC1, TS-08-005
    public async Task Create_a_prescriber()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var created = await pharmacist.PostAsync(Url, new { fullName = " Dr. Hany Create ", specialty = "Internal Medicine", phone = "0100 123-4567", licenseNumber = "12345" });

        created.Status.Should().Be(201, created.Text);
        created["fullName"].GetString().Should().Be("Dr. Hany Create");
        created["phone"].GetString().Should().Be("01001234567");
        created["isActive"].GetBoolean().Should().BeTrue();
        created["licenseVerified"].GetBoolean().Should().BeFalse();
        created.Body.TryGetProperty("warnings", out _).Should().BeFalse();
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.PRESCRIBER_CREATED", created.Id)).Should().Be(1);

        var duplicate = await pharmacist.PostAsync(Url, new { fullName = "dr hany create", phone = "01001234567" });
        duplicate.Status.Should().Be(201);
        duplicate["warnings"][0].GetString().Should().Be("PRESCRIPTIONS.POSSIBLE_DUPLICATE_PRESCRIBER");
    }

    [Fact] // US-08-02-AC2, TS-08-006
    public async Task Search_by_name_phone_and_license()
    {
        await CreateAsync(new { fullName = "Dr. Ahméd Search", phone = "0223000111", licenseNumber = "ZX-901" });
        await CreateAsync(new { fullName = "Ahmed Search Two" });
        await CreateAsync(new { fullName = "د. أحمد البحث" });
        var gone = await CreateAsync(new { fullName = "Ahmed Search Gone" });
        (await pharmacy.Owner.PostAsync($"{Url}/{gone.Id}/deactivate", ifMatch: gone.ETag)).Status.Should().Be(200);

        (await SearchAsync("q=ahmed sea")).Should().BeEquivalentTo("Dr. Ahméd Search", "Ahmed Search Two");
        (await SearchAsync("q=AHMED search&includeInactive=true")).Should().HaveCount(3);
        (await SearchAsync("q=" + Uri.EscapeDataString("احمد"))).Should().Equal("د. أحمد البحث");
        (await SearchAsync("q=02230")).Should().Equal("Dr. Ahméd Search");
        (await SearchAsync("q=zx-9")).Should().Equal("Dr. Ahméd Search");
        (await SearchAsync("q=hmed")).Should().BeEmpty("only the beginning of a word counts");
        (await SearchAsync("q=%25")).Should().BeEmpty();

        await pharmacy.ExecuteAsync("""
            INSERT INTO prescriptions.prescribers (id, organization_id, full_name, normalized_name, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), @o, 'Many ' || n, 'many ' || n, now(), @u, now(), @u FROM generate_series(1, 25) n
            """, ("o", pharmacy.OrganizationId), ("u", pharmacy.OwnerId));
        var many = await pharmacy.Owner.GetAsync($"{Url}?q=many&pageSize=100");
        many["items"].GetArrayLength().Should().Be(20);
        many["totalCount"].GetInt64().Should().Be(25);
    }

    [Theory] // US-08-02-AC3, VR-08-005, VR-08-006, TS-08-007
    [InlineData("fullName", 0, "PRESCRIPTIONS.PRESCRIBER_NAME_REQUIRED")]
    [InlineData("fullName", 1, "PRESCRIPTIONS.PRESCRIBER_NAME_REQUIRED")]
    [InlineData("fullName", 2, null)]
    [InlineData("fullName", 150, null)]
    [InlineData("fullName", 151, "PRESCRIPTIONS.FIELD_TOO_LONG")]
    [InlineData("specialty", 101, "PRESCRIPTIONS.FIELD_TOO_LONG")]
    [InlineData("clinicName", 151, "PRESCRIPTIONS.FIELD_TOO_LONG")]
    [InlineData("phone", 31, "PRESCRIPTIONS.FIELD_TOO_LONG")]
    [InlineData("licenseNumber", 51, "PRESCRIPTIONS.FIELD_TOO_LONG")]
    public async Task Field_limits(string field, int length, string? code)
    {
        var body = new Dictionary<string, string> { ["fullName"] = "Dr. Limits" };
        body[field] = " " + new string('x', length);

        (await pharmacy.Owner.PostAsync(Url, body)).FieldError(field).Should().Be(code);
    }

    [Fact] // US-08-02 error scenarios, VR-08-012
    public async Task Update_and_deactivate()
    {
        var created = await CreateAsync(new { fullName = "Dr. Update", phone = "0111", specialty = "ENT" });
        var url = $"{Url}/{created.Id}";

        (await pharmacy.Owner.PatchAsync(url, new { phone = "0222" })).Status.Should().Be(428);
        var updated = await pharmacy.Owner.PatchAsync(url, new { phone = "0222", specialty = (string?)null }, created.ETag);
        updated.Status.Should().Be(200, updated.Text);
        (updated["fullName"].GetString(), updated["phone"].GetString(), updated.Body.IsNull("specialty")).Should().Be(("Dr. Update", "0222", true));
        (await pharmacy.Owner.PatchAsync(url, new { phone = "0333" }, created.ETag)).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        (await pharmacy.Owner.PatchAsync(url, new { isActive = false }, updated.ETag)).FieldError("isActive").Should().Be("PRESCRIPTIONS.FIELD_READ_ONLY");
        (await pharmacy.Owner.PatchAsync(url, new { fullName = 5 }, updated.ETag)).FieldError("fullName").Should().Be("COMMON.VALUE_INVALID");
        (await pharmacy.Owner.PatchAsync($"{Url}/{Guid.NewGuid()}", new { }, "\"1\"")).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");
        (await pharmacy.ScalarAsync<string>("SELECT before_json::text || after_json::text FROM platform.audit_logs WHERE action = 'PRESCRIPTIONS.PRESCRIBER_UPDATED' AND entity_id = @e", ("e", created.Id)))
            .Should().Contain("0111").And.Contain("0222").And.NotContain("fullName");

        var deactivated = await pharmacy.Owner.PostAsync($"{url}/deactivate", ifMatch: updated.ETag);
        deactivated["isActive"].GetBoolean().Should().BeFalse();
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.PRESCRIBER_DEACTIVATED", created.Id)).Should().Be(1);
        (await pharmacy.Owner.PostAsync($"{url}/deactivate", ifMatch: deactivated.ETag)).Code.Should().Be("PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
    }

    [Fact] // US-08-02-AC5, TS-08-009
    public async Task A_deactivated_prescriber_stays_on_old_prescriptions_only()
    {
        var prescriber = await CreateAsync(new { fullName = "Dr. Snapshot", licenseNumber = "L1" });
        var old = await pharmacy.PrescriptionAsync(new { prescriberId = prescriber.Id, prescriber = (object?)null });
        var renamed = await pharmacy.Owner.PatchAsync($"{Url}/{prescriber.Id}", new { fullName = "Dr. Renamed" }, prescriber.ETag);
        await pharmacy.Owner.PostAsync($"{Url}/{prescriber.Id}/deactivate", ifMatch: renamed.ETag);

        var refused = await pharmacy.Owner.RegisterAsync(new { prescriberId = prescriber.Id, prescriber = (object?)null });
        (refused.Status, refused.Code).Should().Be((422, "PRESCRIPTIONS.PRESCRIBER_INVALID"));

        var shown = await pharmacy.Owner.GetAsync($"{pharmacy.Prescriptions()}/{old.Id}");
        shown["prescriberNameSnapshot"].GetString().Should().Be("Dr. Snapshot");
        shown["prescriberLicenseSnapshot"].GetString().Should().Be("L1");
        (await pharmacy.Owner.PatchAsync($"{pharmacy.Prescriptions()}/{old.Id}", new { notes = "Call the clinic" }, shown.ETag)).Status.Should().Be(200, "the prescriber did not change");
    }

    [Fact] // US-08-02-AC4, TS-08-008
    public async Task A_cashier_adds_prescribers_but_cannot_change_them()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var created = await cashier.PostAsync(Url, new { fullName = "Dr. Kept As Is" });
        created.Status.Should().Be(201, created.Text);

        var update = await cashier.PatchAsync($"{Url}/{created.Id}", new { fullName = "Dr. Changed" }, created.ETag);
        var deactivate = await cashier.PostAsync($"{Url}/{created.Id}/deactivate", null, created.ETag);

        (update.Status, update.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (deactivate.Status, deactivate.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (await pharmacy.ScalarAsync<bool>("SELECT is_active AND full_name = 'Dr. Kept As Is' FROM prescriptions.prescribers WHERE id = @id", ("id", created.Id))).Should().BeTrue();
    }
}
