using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>What a patient bought and which prescriptions they have (US-07-10, US-07-11).</summary>
public sealed class PatientHistoryTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private static string Url(Guid patient, string part) => $"/api/v1/patients/{patient}/{part}";

    private Task<string> LogAsync(Guid patient) => pharmacy.ScalarAsync<string>("""
        SELECT coalesce(string_agg(concat_ws(' ', access_type, array_to_string(data_categories, ','), user_id, endpoint), '|' ORDER BY seq), '')
        FROM patients.patient_access_logs WHERE patient_id = @p AND access_type <> 'AllergyCheck'
        """, ("p", patient));

    private static List<JsonElement> Items(ApiResponse page)
    {
        page.Status.Should().Be(200, page.Text);
        return [.. page["items"].EnumerateArray()];
    }

    private static async Task<ApiResponse> SellAsync(TestUser user, Guid branch, Guid patient, decimal total, params object[] lines)
    {
        var open = await user.GetAsync($"/api/v1/branches/{branch}/cash-sessions/current");
        var session = open.Status == 200 && open.Body.ValueKind == JsonValueKind.Object && open.Body.TryGetProperty("id", out var id) ? id.GetGuid()
            : (await user.PostAsync($"/api/v1/branches/{branch}/cash-sessions", new { openingFloat = 100 }, key: CashDrawer.NewKey())).Id;
        return Completed(await user.PostAsync($"/api/v1/branches/{branch}/sales", new { cashSessionId = session, patientId = patient, lines, payments = new[] { Cash(total) }, expectedTotal = total }, key: CashDrawer.NewKey()));
    }

    [Fact] // US-07-10-AC1, AC2, US-07-06 (its sales), TS-07-069, TS-07-070
    public async Task The_medication_history_comes_from_the_sales_of_all_branches()
    {
        var owner = pharmacy.Owner;
        var (patient, somebodyElse) = (await pharmacy.PatientAsync(), await pharmacy.PatientAsync());
        var (medicine, prescribed) = (await pharmacy.InStockAsync(200), await pharmacy.InStockAsync(200));
        await pharmacy.BatchAsync(medicine, 100, branch: pharmacy.OtherBranchId);
        var rx = await pharmacy.VerifiedAsync(patient, PrescriptionData.Item(prescribed, 3));

        var first = await SellAsync(owner, pharmacy.BranchId, patient, 20, Line(medicine, 2));
        var elsewhere = await SellAsync(owner, pharmacy.OtherBranchId, patient, 10, Line(medicine));
        var dispensed = await SellAsync(owner, pharmacy.BranchId, patient, 10, rx.Dispense(prescribed));
        var voided = await SellAsync(owner, pharmacy.BranchId, patient, 10, Line(medicine));
        await SellAsync(owner, pharmacy.BranchId, somebodyElse, 10, Line(medicine));
        (await owner.VoidAsync(voided.Id)).Status.Should().Be(200);
        var drawer = new CashDrawer(owner, pharmacy.BranchId, (await owner.GetAsync($"/api/v1/branches/{pharmacy.BranchId}/cash-sessions/current")).Id);
        Completed(await drawer.ReturnAsync(first.Id, [first.Back(10)]));

        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var page = await pharmacist.GetAsync(Url(patient, "medication-history"));

        var lines = Items(page);
        page["totalCount"].GetInt64().Should().Be(3);
        lines.Select(l => l.GetProperty("saleId").GetGuid()).Should().Equal([dispensed.Id, elsewhere.Id, first.Id], "newest first, without the voided sale");
        lines.Select(l => (l.GetProperty("quantityBaseUnits").GetInt32(), l.GetProperty("returnedQuantityBaseUnits").GetInt32())).Should().Equal((10, 0), (10, 0), (20, 10));
        lines[1].Text("branchName").Should().Be("فرع الإسكندرية", "the history covers the organization");
        lines[2].Text("saleNumber").Should().Be(first["invoiceNumber"].GetString());
        lines[2].Text("date").Should().Be(first["businessDate"].GetString());
        lines[2].GetProperty("medicineId").GetGuid().Should().Be(medicine);
        lines[0].GetProperty("prescriptionId").GetGuid().Should().Be(rx.Id);
        lines[0].Text("prescriptionNumber").Should().Be(rx["number"].GetString());
        lines[1].IsNull("prescriptionId").Should().BeTrue();
        (await LogAsync(patient)).Should().EndWith($"View MedicationHistory {pharmacist.Id} GET /api/v1/patients/{{patientId:guid}}/medication-history");

        var all = Items(await pharmacist.GetAsync(Url(patient, "medication-history?includeVoided=true")));
        all.Should().HaveCount(4);
        all.Where(l => l.GetProperty("isVoided").GetBoolean()).Select(l => l.GetProperty("saleId").GetGuid()).Should().Equal(voided.Id);

        // A complete return is shown with nothing left, and a renamed or inactive medicine with its old name.
        Completed(await drawer.ReturnAsync(first.Id, [first.Back(10)]));
        var name = lines[2].Text("medicineNameEn");
        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET trade_name_en = 'Renamed' WHERE id = @m", ("m", medicine));
        (await pharmacy.Owner.PostAsync($"{CatalogData.Medicines}/{medicine}/deactivate", new { reason = "No longer sold", acknowledgeStock = true })).Status.Should().Be(200);
        var returned = Items(await pharmacist.GetAsync(Url(patient, "medication-history")))[2];
        (returned.GetProperty("quantityBaseUnits").GetInt32(), returned.GetProperty("returnedQuantityBaseUnits").GetInt32(), returned.Text("medicineNameEn")).Should().Be((20, 20, name));
    }

    [Fact] // US-07-10-AC3, TS-07-071
    public async Task Histories_are_read_only()
    {
        var patient = await pharmacy.PatientAsync();
        foreach (var part in new[] { "medication-history", "purchase-history" })
        {
            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
            {
                (await pharmacy.Owner.SendAsync(method, Url(patient, part), method == HttpMethod.Delete ? null : new { })).Status.Should().Be(405);
            }
        }
    }

    [Fact] // US-07-10-AC4, AC6 (the other branch), TS-07-072, TS-07-074
    public async Task The_purchase_history_has_no_medicines_and_only_the_own_branches()
    {
        var (patient, medicine) = (await pharmacy.PatientAsync(), await pharmacy.InStockAsync(100));
        await pharmacy.BatchAsync(medicine, 100, branch: pharmacy.OtherBranchId);
        var here = await SellAsync(pharmacy.Owner, pharmacy.BranchId, patient, 20, Line(medicine, 2));
        var elsewhere = await SellAsync(pharmacy.Owner, pharmacy.OtherBranchId, patient, 10, Line(medicine));
        var before = await LogAsync(patient);
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);

        var page = await manager.GetAsync(Url(patient, "purchase-history"));

        var only = Items(page).Should().ContainSingle().Subject;
        page["totalCount"].GetInt64().Should().Be(1);
        only.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "saleNumber", "date", "branchId", "branchName", "totalAmount", "status");
        (only.GetProperty("id").GetGuid(), only.Text("saleNumber"), only.GetProperty("totalAmount").GetDecimal(), only.Text("status")).Should().Be((here.Id, here["invoiceNumber"].GetString(), 20m, "Completed"));
        Items(await pharmacy.Owner.GetAsync(Url(patient, "purchase-history"))).Select(s => s.GetProperty("id").GetGuid()).Should().Equal(elsewhere.Id, here.Id);
        (await LogAsync(patient)).Should().Be(before, "no medicine is shown");
        (await manager.GetAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/sales/{elsewhere.Id}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
    }

    [Fact] // US-07-10-AC5, TS-07-073
    public async Task Each_history_needs_its_permissions()
    {
        var patient = await pharmacy.PatientAsync();
        var (cashier, accountant) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Accountant));

        var medical = await cashier.GetAsync(Url(patient, "medication-history"));
        (medical.Status, medical.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (await accountant.GetAsync(Url(patient, "purchase-history"))).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "an accountant sees sales but no patients");
        (await (await pharmacy.UserAsync(SystemRoles.Inventory)).GetAsync(Url(patient, "purchase-history"))).Status.Should().Be(403);
        (await LogAsync(patient)).Should().BeEmpty();
    }

    [Fact] // US-07-10 validation rules and error scenarios, US-07-11-AC1 edge case
    public async Task Periods_and_pages_are_checked()
    {
        var patient = await pharmacy.PatientAsync();
        var today = PrescriptionData.Today;
        foreach (var part in new[] { "medication-history", "purchase-history" })
        {
            foreach (var query in new[] { $"from={today.AddYears(-5).AddDays(-1).Iso()}", $"from={today.Iso()}&to={today.AddDays(-1).Iso()}", "pageSize=101" })
            {
                (await pharmacy.Owner.GetAsync(Url(patient, $"{part}?{query}"))).Code.Should().Be("COMMON.VALIDATION_FAILED", $"{part} {query}");
            }

            (await pharmacy.Owner.GetAsync(Url(Guid.NewGuid(), part))).Code.Should().Be("PATIENTS.NOT_FOUND");
            Items(await pharmacy.Owner.GetAsync(Url(patient, $"{part}?from={today.AddYears(-5).Iso()}&to={today.Iso()}"))).Should().BeEmpty();
        }
    }

    [Fact] // US-07-10 and US-07-11 error scenarios, US-07-05-AC2
    public async Task Without_a_log_entry_no_history_is_shown()
    {
        var (patient, medicine) = (await pharmacy.PatientAsync(), await pharmacy.InStockAsync(100));
        var rx = await pharmacy.PrescriptionAsync(new { patientId = patient });
        var sale = await SellAsync(pharmacy.Owner, pharmacy.BranchId, patient, 10, Line(medicine));
        await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            foreach (var part in new[] { "medication-history", "prescriptions" })
            {
                var refused = await pharmacy.Owner.GetAsync(Url(patient, part));
                (refused.Status, refused.Code).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE"));
                refused.Text.Should().NotContain(sale["invoiceNumber"].GetString()).And.NotContain(rx["number"].GetString());
            }
        }
        finally
        {
            await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }
    }

    [Fact] // US-07-11-AC1, AC3, TS-07-075, TS-07-077
    public async Task Prescriptions_are_listed_with_their_progress()
    {
        var patient = await pharmacy.PatientAsync();
        var (one, two) = (await pharmacy.InStockAsync(100), await pharmacy.InStockAsync(100));
        var partly = await pharmacy.VerifiedAsync(patient, PrescriptionData.Item(one, 1), PrescriptionData.Item(two, 2));
        await SellAsync(pharmacy.Owner, pharmacy.BranchId, patient, 10, partly.Dispense(one));
        var verified = await pharmacy.VerifiedAsync(patient, PrescriptionData.Item(one, 1));
        var cancelled = await pharmacy.PrescriptionAsync(new { patientId = patient });
        await pharmacy.SetStatusAsync(cancelled.Id, "Cancelled");
        var before = await LogAsync(patient);
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);

        var page = await pharmacist.GetAsync(Url(patient, "prescriptions"));

        var items = Items(page);
        items.Select(i => (i.GetProperty("id").GetGuid(), i.Text("status"), i.GetProperty("itemCount").GetInt32(), i.GetProperty("remainingItemCount").GetInt32()))
            .Should().Equal((cancelled.Id, "Cancelled", 0, 0), (verified.Id, "Verified", 1, 1), (partly.Id, "PartiallyDispensed", 2, 1));
        (items[2].Text("number"), items[2].Text("prescriptionDate"), items[2].Text("prescriberName")).Should().Be((partly["number"].GetString(), PrescriptionData.Today.Iso(), "Dr. Ahmed Samir"));
        items[0].EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["id", "branchId", "number", "prescriptionDate", "status", "patientId", "patientName", "prescriberName", "itemCount", "remainingItemCount"], "no images, notes or medicines");
        (await LogAsync(patient)).Should().Be($"{before}|View Prescriptions {pharmacist.Id} GET /api/v1/patients/{{patientId:guid}}/prescriptions");
        Items(await pharmacist.GetAsync(Url(patient, "prescriptions?status=Verified"))).Should().ContainSingle();
        (await pharmacist.GetAsync(Url(patient, "prescriptions?status=Lost"))).Code.Should().Be("COMMON.VALIDATION_FAILED");

        // An empty list says something about the patient too.
        var nothing = await pharmacy.PatientAsync();
        Items(await pharmacist.GetAsync(Url(nothing, "prescriptions"))).Should().BeEmpty();
        (await LogAsync(nothing)).Should().Contain("View Prescriptions");
    }

    [Fact] // US-07-11-AC2, TS-07-076
    public async Task Prescriptions_of_a_patient_need_both_permissions()
    {
        var patient = await pharmacy.PatientAsync();
        var denied = await (await pharmacy.UserAsync(SystemRoles.Cashier)).GetAsync(Url(patient, "prescriptions")); // reads prescriptions, but no medical data
        (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));

        // No system role reads medical data without prescriptions, so this takes the permission away from the owner.
        await using var factory = pharmacy.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            var loader = services.Last(s => s.ServiceType == typeof(IActorLoader));
            services.AddSingleton<IActorLoader>(sp => new Without("prescriptions.prescriptions.read", (IActorLoader)(loader.ImplementationInstance ?? loader.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, loader.ImplementationType!))));
        }));
        using var client = factory.CreateClient();
        var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u AND revoked_at IS NULL LIMIT 1", ("u", pharmacy.OwnerId));
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.Services.GetRequiredService<TokenService>().CreateAccessToken(pharmacy.OwnerId, pharmacy.OrganizationId, session));
        using var answer = await client.GetAsync(new Uri(Url(patient, "prescriptions"), UriKind.Relative));
        (await TestUser.ReadAsync(answer)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await LogAsync(patient)).Should().BeEmpty();
    }

    private sealed class Without(string permission, IActorLoader inner) : IActorLoader
    {
        public async Task<Actor?> LoadAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken)
            => await inner.LoadAsync(userId, sessionId, cancellationToken) is { } actor ? actor with { Permissions = actor.Permissions.Where(p => p != permission).ToHashSet() } : null;
    }
}
