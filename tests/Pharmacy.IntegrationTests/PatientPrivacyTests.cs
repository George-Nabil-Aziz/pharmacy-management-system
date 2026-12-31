using System.Net.Http.Headers;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Privacy settings and the optional national ID (US-07-13).</summary>
public sealed class PatientPrivacyTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Settings = "/api/v1/settings/organization";
    private const string Url = "/api/v1/patients";
    private const string Number = "29001011234567";
    private const string Masked = "••••••••••4567";

    private Task CollectAsync(bool value) => pharmacy.SetAsync(Settings, "CollectNationalId", value);

    private static object Body(string? nationalId, string name = "Mona Private") => nationalId is null ? new { fullName = name, mobilePhone = "01098765432", confirmNotDuplicate = true } : new { fullName = name, mobilePhone = "01098765432", nationalId, confirmNotDuplicate = true };

    private async Task<ApiResponse> PatientAsync(string? nationalId = Number)
    {
        var created = await pharmacy.Owner.PostAsync(Url, Body(nationalId));
        created.Status.Should().Be(201, created.Text);
        return created;
    }

    private Task<string> RevealsAsync(Guid patient) => pharmacy.ScalarAsync<string>(
        "SELECT coalesce(string_agg(access_type || ' ' || array_to_string(data_categories, ',') || ' ' || user_id, '|' ORDER BY seq), '') FROM patients.patient_access_logs WHERE patient_id = @p", ("p", patient));

    [Fact] // US-07-13-AC1, TS-07-084
    public async Task A_changed_alert_mode_is_audited_and_applies_to_the_next_sale()
    {
        var (patient, ingredient, medicine) = (await pharmacy.PatientAsync(), await pharmacy.IngredientAsync(), await pharmacy.InStockAsync(100));
        var url = $"{CatalogData.Medicines}/{medicine}";
        (await pharmacy.Owner.PutAsync($"{url}/ingredients", new[] { new { activeIngredientId = ingredient, strengthValue = 5, strengthUnit = "mg", sortOrder = 1 } }, (await pharmacy.Owner.GetAsync(url)).ETag)).Status.Should().Be(200);
        await pharmacy.Owner.PostAsync($"{Url}/{patient}/consents", new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" });
        var allergy = await pharmacy.Owner.PostAsync($"{Url}/{patient}/allergies", new { activeIngredientId = ingredient, severity = "Severe", source = "PatientReported" });
        var drawer = await CashDrawer.OpenAsync(pharmacy.Owner);
        Task<ApiResponse> Sell() => pharmacy.Owner.PostAsync(pharmacy.Url(), new
        {
            cashSessionId = drawer.Id, patientId = patient, lines = new[] { Line(medicine) }, payments = new[] { Cash(10) }, expectedTotal = 10,
            allergyAcknowledgements = new[] { new { medicineId = medicine, allergyId = allergy.Id, reasonCode = "PrescriberConfirmed" } },
        }, key: CashDrawer.NewKey());
        Completed(await Sell());

        await pharmacy.SetAsync(Settings, "AllergyAlertMode", "Block");
        try
        {
            var refused = await Sell();
            (refused.Status, refused.Code).Should().Be((422, "PATIENTS.ALLERGY_BLOCKED"));
            (await pharmacy.ScalarAsync<string>("SELECT before_json::text || after_json::text FROM platform.audit_logs WHERE action = 'SETTINGS.ORGANIZATION_SETTING_CHANGED' AND after_json::text LIKE '%AllergyAlertMode%' ORDER BY occurred_at DESC LIMIT 1"))
                .Should().Contain("Warn").And.Contain("Block");
            (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.allergy_alert_acknowledgements WHERE patient_id = @p", ("p", patient))).Should().Be(1, "earlier acknowledgements stay");
        }
        finally
        {
            await pharmacy.SetAsync(Settings, "AllergyAlertMode", "Warn");
        }

        var settings = await pharmacy.Owner.GetAsync(Settings);
        (await pharmacy.Owner.PatchAsync(Settings, new { values = new { AllergyAlertMode = "Ignore" } }, settings.ETag)).Status.Should().Be(400);
    }

    [Fact] // US-07-13-AC2, TS-07-085
    public async Task Only_who_manages_the_settings_changes_them()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var settings = await pharmacist.GetAsync(Settings);
        var denied = await pharmacist.PatchAsync(Settings, new { values = new { CollectNationalId = true } }, settings.ETag);
        (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (await pharmacist.GetAsync(Settings)).ETag.Should().Be(settings.ETag);
    }

    [Fact] // US-07-13-AC3, AC4, AC6, TS-07-086, TS-07-087, TS-07-089, NFR-07-007
    public async Task The_national_id_is_encrypted_masked_and_revealed_only_on_request()
    {
        await CollectAsync(true);
        try
        {
            var created = await PatientAsync("٢٩٠٠١٠١١٢٣٤٥٦٧");
            var url = $"{Url}/{created.Id}";
            var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

            created["nationalIdMasked"].GetString().Should().Be(Masked);
            var read = await cashier.GetAsync(url);
            read["nationalIdMasked"].GetString().Should().Be(Masked);
            (created.Text + read.Text + (await cashier.GetAsync($"{Url}?phone=01098765432")).Text).Should().NotContain(Number).And.NotContain("nationalId\":");
            (await RevealsAsync(created.Id)).Should().BeEmpty();
            (await LeftoversAsync(pharmacy, Number)).Should().BeEmpty("a copy of the database shows no national ID");
            (await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE entity_id = @e AND action = 'PATIENTS.PROFILE_CHANGED'", ("e", created.Id))).Should().Contain("nationalId").And.NotContain("4567");

            using (var client = pharmacy.Client())
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cashier.Token);
                using var answer = await client.PostAsync(new Uri($"{url}/national-id/reveal", UriKind.Relative), null);
                answer.Headers.CacheControl!.NoStore.Should().BeTrue();
                (await TestUser.ReadAsync(answer))["nationalId"].GetString().Should().Be(Number);
            }

            (await RevealsAsync(created.Id)).Should().Be($"Reveal NationalId {cashier.Id}");
            (await (await pharmacy.UserAsync(SystemRoles.Inventory)).PostAsync($"{url}/national-id/reveal")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");

            // Without the number in the request it stays; an empty one removes it.
            var unchanged = await pharmacy.Owner.PutAsync(url, Body(null, "Mona Renamed"), read.ETag);
            unchanged["nationalIdMasked"].GetString().Should().Be(Masked);

            await CollectAsync(false);
            var hidden = await pharmacy.Owner.GetAsync(url);
            hidden.Text.Should().NotContain("nationalId").And.NotContain("4567");
            var off = await pharmacy.Owner.PostAsync($"{url}/national-id/reveal");
            (off.Status, off.Code, off.FieldError("nationalId")).Should().Be((400, "COMMON.VALIDATION_FAILED", "PATIENTS.NATIONAL_ID_DISABLED"));
            (await pharmacy.Owner.PutAsync(url, Body("", "Mona Again"), hidden.ETag)).Status.Should().Be(200);
            (await pharmacy.ScalarAsync<bool>("SELECT national_id_encrypted IS NOT NULL FROM patients.patients WHERE id = @p", ("p", created.Id))).Should().BeTrue("switching the setting off deletes nothing");
            (await RevealsAsync(created.Id)).Split('|').Should().HaveCount(1);

            await CollectAsync(true);
            var again = await pharmacy.Owner.GetAsync(url);
            again["nationalIdMasked"].GetString().Should().Be(Masked);
            (await pharmacy.Owner.PutAsync(url, Body(""), again.ETag)).Text.Should().NotContain("nationalId");
            (await pharmacy.Owner.PostAsync($"{url}/national-id/reveal")).Code.Should().Be("PATIENTS.NOT_FOUND", "there is none any more");
            (await pharmacy.Owner.PostAsync($"{Url}/{Guid.NewGuid()}/national-id/reveal")).Code.Should().Be("PATIENTS.NOT_FOUND");
        }
        finally
        {
            await CollectAsync(false);
        }
    }

    [Fact] // US-07-13-AC4 with US-07-05-AC2
    public async Task Without_a_log_entry_nothing_is_revealed()
    {
        await CollectAsync(true);
        var patient = await PatientAsync();
        await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            var refused = await pharmacy.Owner.PostAsync($"{Url}/{patient.Id}/national-id/reveal");
            (refused.Status, refused.Code).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE"));
            refused.Text.Should().NotContain(Number);
        }
        finally
        {
            await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
            await CollectAsync(false);
        }
    }

    [Fact] // US-07-13-AC5
    public async Task An_invalid_national_id_is_refused()
    {
        await CollectAsync(true);
        try
        {
            var refused = await pharmacy.Owner.PostAsync(Url, Body("2900101123"));
            (refused.Status, refused.Code, refused.FieldError("nationalId")).Should().Be((400, "COMMON.VALIDATION_FAILED", "PATIENTS.INVALID_NATIONAL_ID"));
            refused.Text.Should().NotContain("2900101123");
        }
        finally
        {
            await CollectAsync(false);
        }
    }

    [Fact] // US-07-13-AC3, NFR-07-007: the key is what protects the numbers
    public async Task Without_its_key_or_in_another_row_a_number_cannot_be_read()
    {
        await CollectAsync(true);
        try
        {
            var (patient, other) = (await PatientAsync(), await PatientAsync());
            await using (var otherKey = pharmacy.Factory.WithWebHostBuilder(b => b.UseSetting("Encryption:NationalIdKey", Convert.ToBase64String(new byte[32]))))
            await using (var wrongKey = pharmacy.Factory.WithWebHostBuilder(b => b.UseSetting("Encryption:NationalIdKey", "too short")))
            {
                var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u AND revoked_at IS NULL LIMIT 1", ("u", pharmacy.OwnerId));
                foreach (var factory in new[] { otherKey, wrongKey })
                {
                    using var client = factory.CreateClient();
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Services.GetRequiredService<TokenService>().CreateAccessToken(pharmacy.OwnerId, pharmacy.OrganizationId, session));
                    client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
                    using var answer = await client.PostAsync(new Uri($"{Url}/{patient.Id}/national-id/reveal", UriKind.Relative), null);
                    var refused = await TestUser.ReadAsync(answer);
                    (refused.Status, refused.Code).Should().Be((503, "PATIENTS.NATIONAL_ID_UNAVAILABLE"));
                    using var saved = await client.PostAsync(new Uri(Url, UriKind.Relative), System.Net.Http.Json.JsonContent.Create(Body(Number)));
                    ((int)saved.StatusCode).Should().Be(factory == wrongKey ? 503 : 201, "a number is never stored unencrypted");
                }
            }

            await pharmacy.ExecuteAsync("UPDATE patients.patients SET national_id_encrypted = (SELECT national_id_encrypted FROM patients.patients WHERE id = @from) WHERE id = @to", ("from", patient.Id), ("to", other.Id));
            (await pharmacy.Owner.PostAsync($"{Url}/{other.Id}/national-id/reveal")).Code.Should().Be("PATIENTS.NATIONAL_ID_UNAVAILABLE");
            (await RevealsAsync(other.Id)).Should().BeEmpty();
        }
        finally
        {
            await CollectAsync(false);
        }
    }

    /// <summary>
    /// Every table of the database with a row that contains the text in any column, also inside JSON and arrays. Binary columns are
    /// compared as their bytes.
    /// </summary>
    internal static async Task<List<string>> LeftoversAsync(TestPharmacy pharmacy, params string[] texts)
    {
        await using var connection = new NpgsqlConnection(pharmacy.ConnectionString);
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var command = new NpgsqlCommand("SELECT quote_ident(table_schema) || '.' || quote_ident(table_name) FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema') ORDER BY 1", connection))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        }

        tables.Should().HaveCountGreaterThan(50);
        var found = new List<string>();
        foreach (var table in tables)
        {
            foreach (var text in texts)
            {
#pragma warning disable CA2100 // The table names come from the catalog.
                await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table} t WHERE t::text ILIKE '%' || @t || '%' OR t::text ILIKE '%' || encode(convert_to(@t, 'UTF8'), 'hex') || '%'", connection);
#pragma warning restore CA2100
                command.Parameters.AddWithValue("t", text);
                if ((long)(await command.ExecuteScalarAsync())! > 0) found.Add($"{table}: {text}");
            }
        }

        return found;
    }
}
