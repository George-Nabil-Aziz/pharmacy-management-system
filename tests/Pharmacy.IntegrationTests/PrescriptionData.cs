using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Application;

namespace Pharmacy.IntegrationTests;

/// <summary>Creates prescriptions through the API as the owner, for the tests of the Prescriptions module.</summary>
internal static class PrescriptionData
{
    /// <summary>The business date of the test branches.</summary>
    public static DateOnly Today => new BusinessCalendar(TimeProvider.System).BusinessDateNow("Africa/Cairo");

    public static string Prescriptions(this TestPharmacy pharmacy, Guid? branchId = null) => $"/api/v1/branches/{branchId ?? pharmacy.BranchId}/prescriptions";

    public static async Task<Guid> PatientAsync(this TestPharmacy pharmacy, string name = "Mona Patient")
        => (await pharmacy.Owner.PostAsync("/api/v1/patients", new { fullName = name, mobilePhone = "01012345678", confirmNotDuplicate = true })).Id;

    /// <summary>Puts a patient in a final status directly; a merged one names another patient who remains.</summary>
    public static async Task<Guid?> SetPatientStatusAsync(this TestPharmacy pharmacy, Guid patient, string status)
    {
        Guid? remains = status == "Merged" ? (await pharmacy.Owner.PostAsync("/api/v1/patients", new { fullName = "Remaining Patient", mobilePhone = $"010{Random.Shared.Next(10_000_000, 99_999_999)}" })).Id : null;
        await pharmacy.ExecuteAsync("""
            UPDATE patients.patients SET status = @s, merged_into_patient_id = @into, merged_at = CASE WHEN @s = 'Merged' THEN now() END, merged_by = CASE WHEN @s = 'Merged' THEN created_by END WHERE id = @p
            """, ("s", status), ("into", (object?)remains ?? DBNull.Value), ("p", patient));
        return remains;
    }

    public static async Task<Guid> MedicineIdAsync(this TestPharmacy pharmacy, string prescriptionClass = "OTC", int packSize = 20)
        => (await pharmacy.MedicineAsync(new { prescriptionClass, packSize })).Id;

    /// <summary>Sends a valid registration; properties of <paramref name="overrides"/> replace the defaults (null removes one).</summary>
    public static Task<ApiResponse> RegisterAsync(this TestUser user, object? overrides = null, Guid? branchId = null, Guid? key = null)
    {
        var request = new JsonObject { ["prescriber"] = new JsonObject { ["fullName"] = "Dr. Ahmed Samir" }, ["prescriptionDate"] = Today.Iso() };
        foreach (var (name, value) in JsonSerializer.SerializeToNode(overrides ?? new { }, JsonSerializerOptions.Web)!.AsObject())
        {
            request[name] = value?.DeepClone();
        }

        return user.PostAsync(user.Pharmacy.Prescriptions(branchId), request, key: (key ?? Guid.NewGuid()).ToString());
    }

    public static async Task<ApiResponse> PrescriptionAsync(this TestPharmacy pharmacy, object? overrides = null)
    {
        var response = await pharmacy.Owner.RegisterAsync(overrides);
        response.Status.Should().Be(201, response.Text);
        return response;
    }

    public static object Item(Guid medicineId, int quantity = 2, string unit = "Pack") => new { medicineId, prescribedQuantity = quantity, prescribedUnit = unit };

    /// <summary>Puts a prescription in a status that needs dispensing or time to reach.</summary>
    public static Task SetStatusAsync(this TestPharmacy pharmacy, Guid prescriptionId, string status)
        => pharmacy.ExecuteAsync("""
            UPDATE prescriptions.prescriptions SET status = @s,
                verified_by = CASE WHEN @s IN ('Verified', 'PartiallyDispensed', 'FullyDispensed') THEN created_by END,
                verified_at = CASE WHEN @s IN ('Verified', 'PartiallyDispensed', 'FullyDispensed') THEN now() END,
                cancelled_by = CASE WHEN @s = 'Cancelled' THEN created_by END, cancelled_at = CASE WHEN @s = 'Cancelled' THEN now() END,
                cancel_reason = CASE WHEN @s = 'Cancelled' THEN 'Test reason' END
            WHERE id = @id
            """, ("id", prescriptionId), ("s", status));

    /// <summary>Moves the prescription date into the past without waiting.</summary>
    public static Task AgeAsync(this TestPharmacy pharmacy, Guid prescriptionId, int days)
        => pharmacy.ExecuteAsync("UPDATE prescriptions.prescriptions SET prescription_date = @d, expires_on = @d + validity_days WHERE id = @id", ("id", prescriptionId), ("d", Today.AddDays(-days)));

    public static async Task<ApiResponse> UploadAsync(this TestUser user, string url, byte[] file, string name = "rx.jpg", string type = "image/jpeg")
    {
        using var client = user.Pharmacy.Client();
        using var part = new ByteArrayContent(file) { Headers = { ContentType = new MediaTypeHeaderValue(type) } };
        using var form = new MultipartFormDataContent { { part, "file", name } };
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        request.Headers.Authorization = new("Bearer", user.Token);
        using var response = await client.SendAsync(request);
        return await TestUser.ReadAsync(response);
    }

    public static Task<long> AccessLogCountAsync(this TestPharmacy pharmacy, Guid patientId)
        => pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.patient_access_logs WHERE patient_id = @p AND 'Prescriptions' = ANY (data_categories)", ("p", patientId));

    public static string Iso(this DateOnly date) => date.ToString("O", CultureInfo.InvariantCulture);

    public static string? Text(this JsonElement element, string property) => element.GetProperty(property).GetString();

    public static bool IsNull(this JsonElement element, string property) => element.GetProperty(property).ValueKind == JsonValueKind.Null;
}
