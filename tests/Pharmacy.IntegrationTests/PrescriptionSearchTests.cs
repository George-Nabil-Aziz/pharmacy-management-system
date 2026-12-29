using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

namespace Pharmacy.IntegrationTests;

/// <summary>T-6.6: lists, history and expiry of prescriptions (US-08-09, US-08-11).</summary>
public sealed class PrescriptionSearchTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private Task<ApiResponse> ListAsync(string query) => pharmacy.Owner.GetAsync($"{pharmacy.Prescriptions()}?{query}");

    private static List<string?> Numbers(ApiResponse list) => [.. list["items"].EnumerateArray().Select(i => i.Text("number"))];

    [Fact] // US-08-09-AC1, TS-08-046, FR-08-021
    public async Task Filter_the_list()
    {
        var patient = await pharmacy.PatientAsync("List Patient");
        var prescriber = (await pharmacy.Owner.PostAsync("/api/v1/prescribers", new { fullName = "Dr. List" })).Id;
        var medicine = await pharmacy.MedicineIdAsync();
        var today = PrescriptionData.Today;
        var numbers = new List<string?>();
        for (var day = 0; day < 5; day++)
        {
            var created = await pharmacy.PrescriptionAsync(new
            {
                patientId = patient, prescriberId = prescriber, prescriber = (object?)null, prescriptionDate = today.AddDays(-day), notes = "zzsecret",
                items = new object[] { PrescriptionData.Item(medicine), new { freeTextMedicineName = "zzsecret", prescribedQuantity = 1, prescribedUnit = "Pack" } },
            });
            numbers.Add(created["number"].GetString());
            if (day < 3)
            {
                await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_items SET dispensed_quantity_base_units = 40 WHERE prescription_id = @p AND medicine_id IS NOT NULL", ("p", created.Id));
                await pharmacy.SetStatusAsync(created.Id, "PartiallyDispensed");
            }

            if (day == 0)
            {
                await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_items SET is_removed = true WHERE prescription_id = @p AND medicine_id IS NULL", ("p", created.Id));
            }
        }

        var mine = $"patientId={patient}";
        var logged = await pharmacy.AccessLogCountAsync(patient);
        var page = await ListAsync($"{mine}&status=PartiallyDispensed&hasRemaining=true&page=1&pageSize=1");
        page.Status.Should().Be(200, page.Text);
        page["totalCount"].GetInt64().Should().Be(2);
        var row = page["items"].EnumerateArray().Single();
        (row.Text("number"), row.Text("patientName"), row.Text("prescriberName"), row.GetProperty("itemCount").GetInt32(), row.GetProperty("remainingItemCount").GetInt32())
            .Should().Be((numbers[1], "List Patient", "Dr. List", 2, 1));
        page.Text.Should().NotContain("zzsecret");

        Numbers(await ListAsync($"{mine}&hasRemaining=false")).Should().Equal(numbers[0]);
        Numbers(await ListAsync(mine)).Should().Equal(numbers, "the newest prescription date comes first");
        Numbers(await ListAsync($"{mine}&sort=prescriptionDate")).Should().Equal(Enumerable.Reverse(numbers));
        Numbers(await ListAsync($"{mine}&sort=number")).Should().Equal(numbers);
        Numbers(await ListAsync($"{mine}&sort=-createdAt&pageSize=2&page=2")).Should().Equal(numbers[2], numbers[1]);
        Numbers(await ListAsync($"{mine}&dateFrom={today.AddDays(-3).Iso()}&dateTo={today.AddDays(-2).Iso()}")).Should().Equal(numbers[2], numbers[3]);
        Numbers(await ListAsync($"{mine}&createdFrom={today.Iso()}&createdTo={today.Iso()}")).Should().HaveCount(5);
        Numbers(await ListAsync($"{mine}&createdTo={today.AddDays(-1).Iso()}")).Should().BeEmpty();
        Numbers(await ListAsync($"prescriberId={prescriber}")).Should().HaveCount(5);
        Numbers(await ListAsync($"number={numbers[4]}")).Should().Equal(numbers[4]);
        Numbers(await ListAsync($"number={numbers[4]![..^1]}")).Should().BeEmpty("a number is searched exactly");
        (await pharmacy.AccessLogCountAsync(patient)).Should().Be(logged + 9, "every list of one patient is logged, and the lists of a prescriber or a number are not");

        foreach (var (query, field) in new[] { ("status=Open", "status"), ("sort=patient", "sort"), ("dateFrom=2026-02-01&dateTo=2026-01-01", "dateFrom"), ("createdFrom=2026-02-01&createdTo=2026-01-01", "createdFrom") })
        {
            (await ListAsync(query)).FieldError(field).Should().Be("PRESCRIPTIONS.QUERY_INVALID");
        }

        (await ListAsync("pageSize=101")).Status.Should().Be(400);
    }

    [Fact] // US-07-11-AC2, FR-07-017: the filter of the branch list is no way around the permission and the access log
    public async Task The_branch_list_of_one_patient_is_medical_data_too()
    {
        var patient = await pharmacy.PatientAsync();
        var prescription = await pharmacy.Owner.RegisterAsync(new { patientId = patient });
        var logged = await pharmacy.AccessLogCountAsync(patient);
        var (list, ofPatient) = (pharmacy.Prescriptions(), $"{pharmacy.Prescriptions()}?patientId={patient}");

        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var denied = await cashier.GetAsync(ofPatient);
        (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (await cashier.GetAsync(list)).Status.Should().Be(200, "the list of the branch stays open");
        (await pharmacy.AccessLogCountAsync(patient)).Should().Be(logged);

        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        Numbers(await pharmacist.GetAsync(ofPatient)).Should().Equal(prescription["number"].GetString());
        (await pharmacy.ScalarAsync<string>("SELECT concat_ws(' ', array_to_string(data_categories, ','), user_id, branch_id) FROM patients.patient_access_logs WHERE patient_id = @p ORDER BY seq DESC LIMIT 1", ("p", patient)))
            .Should().Be($"Prescriptions {pharmacist.Id} {pharmacy.BranchId}");
        (await pharmacist.GetAsync($"{list}?patientId={Guid.NewGuid()}")).Code.Should().Be("PATIENTS.NOT_FOUND");
    }

    [Fact] // US-08-09-AC4, TS-08-049, FR-08-025
    public async Task The_prescriptions_of_a_patient_come_from_the_users_branches_only()
    {
        var patient = await pharmacy.PatientAsync();
        await pharmacy.Owner.RegisterAsync(new { patientId = patient });
        await pharmacy.Owner.RegisterAsync(new { patientId = patient }, pharmacy.OtherBranchId);
        var url = $"/api/v1/patients/{patient}/prescriptions";

        (await pharmacy.Owner.GetAsync(url))["totalCount"].GetInt64().Should().Be(2);
        var mine = await (await pharmacy.UserAsync(SystemRoles.Pharmacist)).GetAsync(url);
        mine["totalCount"].GetInt64().Should().Be(1);
        mine["items"][0].GetProperty("branchId").GetGuid().Should().Be(pharmacy.BranchId);
        (await pharmacy.Owner.GetAsync($"/api/v1/patients/{Guid.NewGuid()}/prescriptions")).Code.Should().Be("PATIENTS.NOT_FOUND");
    }

    [Fact] // US-08-09-AC3, TS-08-048
    public async Task The_status_history_is_kept_and_cannot_be_changed()
    {
        var patient = await pharmacy.PatientAsync();
        var prescription = await pharmacy.PrescriptionAsync(new { patientId = patient, items = new[] { PrescriptionData.Item(await pharmacy.MedicineIdAsync()) } });
        var url = $"{pharmacy.Prescriptions()}/{prescription.Id}";
        var submitted = await pharmacy.Owner.PostAsync($"{url}/submit", ifMatch: prescription.ETag);
        await pharmacy.Owner.PostAsync($"{url}/cancel", new { reason = "Registered twice" }, submitted.ETag);
        var logged = await pharmacy.AccessLogCountAsync(patient);

        var history = await pharmacy.Owner.GetAsync($"{url}/history");
        history.Body.EnumerateArray().Select(h => (h.Text("fromStatus"), h.Text("toStatus"), h.Text("changedByName"), h.Text("reason"))).Should().Equal(
            (null, "Draft", "Omar Owner", null), ("Draft", "PendingVerification", "Omar Owner", null), ("PendingVerification", "Cancelled", "Omar Owner", "Registered twice"));
        (await pharmacy.AccessLogCountAsync(patient)).Should().Be(logged + 1);
        (await pharmacy.Owner.GetAsync($"{pharmacy.Prescriptions(pharmacy.OtherBranchId)}/{prescription.Id}/history")).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");

        foreach (var sql in new[] { "UPDATE prescriptions.prescription_status_history SET reason = 'x'", "DELETE FROM prescriptions.prescription_status_history" })
        {
            var change = () => pharmacy.ExecuteAsync(sql);
            await change.Should().ThrowAsync<PostgresException>().WithMessage("*append-only*");
        }
    }

    /// <summary>Runs the job as the scheduler does, at a time of the day in Cairo.</summary>
    private async Task RunJobAsync(DateOnly day, TimeOnly time)
    {
        var cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        var clock = new FixedClock(new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(time), cairo), TimeSpan.Zero));
        var services = pharmacy.Factory.Services;
        var job = new ExpiryJob(services.GetRequiredService<Db>(), services.GetRequiredService<IBranchDirectory>(), clock, NullLogger<ExpiryJob>.Instance);
        await pharmacy.ExecuteAsync("DELETE FROM platform.job_runs");
        await new JobScheduler([job], new PostgresJobRunStore(pharmacy.ConnectionString), clock, NullLogger<JobScheduler>.Instance).RunDueJobsAsync();
        (await pharmacy.ScalarAsync<string>("SELECT last_status || coalesce(last_error, '') FROM platform.job_runs WHERE name = 'prescriptions.expiry'")).Should().Be("Succeeded");
    }

    private Task<string> StatusAsync(Guid id) => pharmacy.ScalarAsync<string>("SELECT status FROM prescriptions.prescriptions WHERE id = @id", ("id", id));

    [Fact] // US-08-11-AC1, AC2, AC4, TS-08-058, TS-08-059, TS-08-061
    public async Task The_job_expires_open_prescriptions_after_their_last_day()
    {
        var today = PrescriptionData.Today;
        var ids = new Dictionary<string, Guid>();
        foreach (var status in new[] { "Draft", "PendingVerification", "Verified", "PartiallyDispensed", "FullyDispensed", "Cancelled" })
        {
            ids[status] = (await pharmacy.PrescriptionAsync(new { prescriptionDate = today.AddDays(-30) })).Id;
            await pharmacy.SetStatusAsync(ids[status], status);
        }

        await RunJobAsync(today, new TimeOnly(23, 59));
        foreach (var (status, id) in ids) (await StatusAsync(id)).Should().Be(status, "today is the last valid day");

        await using (var connection = new NpgsqlConnection(pharmacy.ConnectionString))
        {
            await connection.OpenAsync();
            await using var busy = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand("SELECT 1 FROM prescriptions.prescriptions WHERE id = @id FOR UPDATE", connection, busy);
            command.Parameters.AddWithValue("id", ids["Draft"]);
            await command.ExecuteScalarAsync();
            await RunJobAsync(today.AddDays(1), new TimeOnly(0, 30));
            (await StatusAsync(ids["Draft"])).Should().Be("Draft", "somebody is changing it");
        }

        await RunJobAsync(today.AddDays(1), new TimeOnly(1, 0));
        await RunJobAsync(today.AddDays(1), new TimeOnly(1, 30));
        foreach (var (status, id) in ids)
        {
            var open = status is not ("FullyDispensed" or "Cancelled");
            (await StatusAsync(id)).Should().Be(open ? "Expired" : status);
            (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM prescriptions.prescription_status_history WHERE prescription_id = @id AND to_status = 'Expired' AND from_status = @s AND changed_by IS NULL AND reason = 'Validity ended'",
                ("id", id), ("s", status))).Should().Be(open ? 1 : 0);
        }

        var expired = await pharmacy.Owner.GetAsync($"{pharmacy.Prescriptions()}/{ids["Verified"]}");
        (await pharmacy.Owner.PatchAsync($"{pharmacy.Prescriptions()}/{ids["Verified"]}", new { notes = "x" }, expired.ETag)).Code.Should().Be("PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
        (await pharmacy.Owner.PostAsync($"{pharmacy.Prescriptions()}/{ids["Verified"]}/cancel", new { reason = "Expired anyway" }, expired.ETag)).Code.Should().Be("PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
    }
}
