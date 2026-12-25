using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>T-6.6: submit, verify and cancel (US-08-07, US-08-08, US-08-10). Roles are covered by the authorization matrix.</summary>
public sealed class PrescriptionWorkflowTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8, 9];

    public Task InitializeAsync() => pharmacy.ExecuteAsync("DELETE FROM org.organization_settings");

    public Task DisposeAsync() => Task.CompletedTask;

    private string Url(ApiResponse prescription) => $"{pharmacy.Prescriptions()}/{prescription.Id}";

    private Task<ApiResponse> GetAsync(ApiResponse prescription) => pharmacy.Owner.GetAsync(Url(prescription));

    /// <summary>Calls an action with the current ETag.</summary>
    private async Task<ApiResponse> ActAsync(ApiResponse prescription, string action, object? body = null, TestUser? user = null)
        => await (user ?? pharmacy.Owner).PostAsync($"{Url(prescription)}/{action}", body, (await GetAsync(prescription)).ETag);

    private Task SetAsync(string key, bool value)
        => pharmacy.ExecuteAsync("INSERT INTO org.organization_settings (organization_id, key, value, updated_by) VALUES (@o, @k, @v::jsonb, @u)",
            ("o", pharmacy.OrganizationId), ("k", key), ("v", value ? "true" : "false"), ("u", pharmacy.OwnerId));

    private static async Task ShouldFailAsync(Task<ApiResponse> call, int status, string code)
    {
        var response = await call;
        (response.Status, response.Code).Should().Be((status, code));
    }

    private async Task<ApiResponse> SubmittedAsync(object? overrides = null)
    {
        var submitted = await ActAsync(await pharmacy.PrescriptionAsync(overrides), "submit");
        submitted.Status.Should().Be(200, submitted.Text);
        return submitted;
    }

    /// <summary>A complete confirmation of the prescription as it is now.</summary>
    private async Task<object> ConfirmationAsync(ApiResponse prescription, bool identity = true, bool attachment = true, int version = 1, int skipItems = 0)
        => new
        {
            checklistVersion = version,
            checklist = new { prescriberAndDateLegible = true, patientIdentityMatches = identity, attachmentMatchesItems = attachment },
            itemAcknowledgements = (await GetAsync(prescription))["items"].EnumerateArray().Skip(skipItems).Select(i => new { itemId = i.GetProperty("id").GetGuid(), verified = true }),
        };

    private async Task<ApiResponse> VerifyAsync(ApiResponse prescription, TestUser? user = null) => await ActAsync(prescription, "verify", await ConfirmationAsync(prescription), user);

    [Fact] // US-08-07-AC1, AC5, TS-08-034, TS-08-038
    public async Task Submit_a_draft()
    {
        var medicine = await pharmacy.MedicineIdAsync();
        var prescription = await pharmacy.PrescriptionAsync(new { items = new[] { PrescriptionData.Item(medicine), PrescriptionData.Item(medicine) } });
        (await pharmacy.Owner.PostAsync($"{Url(prescription)}/submit")).Status.Should().Be(428);

        var submitted = await ActAsync(prescription, "submit");

        submitted.Status.Should().Be(200, submitted.Text);
        submitted["status"].GetString().Should().Be("PendingVerification");
        submitted["history"].EnumerateArray().Select(h => h.Text("toStatus")).Should().Equal("Draft", "PendingVerification");
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.SUBMITTED", prescription.Id)).Should().Be(1);
        await ShouldFailAsync(ActAsync(prescription, "submit"), 409, "PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
    }

    [Fact] // US-08-07-AC2 and error scenarios, TS-08-035
    public async Task An_incomplete_draft_is_not_submitted()
    {
        var medicine = await pharmacy.MedicineIdAsync();
        var prescription = await pharmacy.PrescriptionAsync();
        await ShouldFailAsync(ActAsync(prescription, "submit"), 422, "PRESCRIPTIONS.NO_ITEMS");

        var item = await pharmacy.Owner.PostAsync($"{Url(prescription)}/items", PrescriptionData.Item(medicine), prescription.ETag);
        await pharmacy.Owner.DeleteAsync($"{Url(prescription)}/items/{item.Id}", item.ETag);
        await ShouldFailAsync(ActAsync(prescription, "submit"), 422, "PRESCRIPTIONS.NO_ITEMS");
        (await GetAsync(prescription))["status"].GetString().Should().Be("Draft");

        var old = await pharmacy.PrescriptionAsync(new { items = new[] { PrescriptionData.Item(medicine) } });
        await pharmacy.AgeAsync(old.Id, 31);
        await ShouldFailAsync(ActAsync(old, "submit"), 422, "PRESCRIPTIONS.ALREADY_EXPIRED");
    }

    [Theory] // US-08-07-AC3, AC4, TS-08-036, TS-08-037, FR-08-016
    [InlineData("OTC", true, 200)]
    [InlineData("PrescriptionOnly", true, 422)]
    [InlineData("PrescriptionOnly", false, 200)]
    [InlineData("Controlled", true, 422)]
    [InlineData("Controlled", false, 422)]
    public async Task Some_medicines_need_a_patient(string prescriptionClass, bool enforced, int status)
    {
        await SetAsync("EnforcePrescriptionForRxOnly", enforced);
        var items = new[] { PrescriptionData.Item(await pharmacy.MedicineIdAsync(prescriptionClass)) };

        var without = await ActAsync(await pharmacy.PrescriptionAsync(new { items }), "submit");
        without.Status.Should().Be(status, without.Text);
        without.Code.Should().Be(status == 200 ? null : "PRESCRIPTIONS.PATIENT_REQUIRED");
        await SubmittedAsync(new { items, patientId = await pharmacy.PatientAsync() });
    }

    [Fact] // US-08-08-AC1, TS-08-039
    public async Task Verify_with_the_full_checklist()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var medicine = await pharmacy.MedicineIdAsync("PrescriptionOnly");
        var prescription = await SubmittedAsync(new { patientId = await pharmacy.PatientAsync(), items = new[] { PrescriptionData.Item(medicine), PrescriptionData.Item(medicine) } });
        await pharmacy.Owner.UploadAsync($"{Url(prescription)}/attachments", Png);

        var stale = await pharmacist.PostAsync($"{Url(prescription)}/verify", await ConfirmationAsync(prescription), prescription.ETag);
        stale.Status.Should().Be(412, "the attachment was added after the pharmacist loaded the prescription");
        var verified = await VerifyAsync(prescription, pharmacist);

        verified.Status.Should().Be(200, verified.Text);
        (verified["status"].GetString(), verified["verifiedBy"].GetGuid(), verified["checklistVersion"].GetInt32()).Should().Be(("Verified", pharmacist.Id, 1));
        verified["items"].EnumerateArray().Should().OnlyContain(i => i.GetProperty("itemVerifiedBy").GetGuid() == pharmacist.Id && !i.IsNull("itemVerifiedAt"));
        verified["history"].EnumerateArray().Last().Text("fromStatus").Should().Be("PendingVerification");
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.VERIFIED", prescription.Id)).Should().Be(1);
        (await pharmacy.ScalarAsync<string>("SELECT checklist_acknowledgements ->> 'attachmentMatchesItems' FROM prescriptions.prescriptions WHERE id = @id", ("id", prescription.Id))).Should().Be("true");
        await ShouldFailAsync(VerifyAsync(prescription), 409, "PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
    }

    [Fact] // US-08-08-AC2, TS-08-040
    public async Task Every_confirmation_is_needed()
    {
        var medicine = await pharmacy.MedicineIdAsync();
        var prescription = await SubmittedAsync(new { items = new[] { PrescriptionData.Item(medicine), PrescriptionData.Item(medicine) } });
        async Task MissingAsync(object body, params string[] fields)
        {
            var response = await ActAsync(prescription, "verify", body);
            (response.Status, response.Code).Should().Be((422, "PRESCRIPTIONS.CHECKLIST_INCOMPLETE"));
            response["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo(fields);
        }

        var firstItem = prescription["items"][0].GetProperty("id").GetGuid();
        await MissingAsync(await ConfirmationAsync(prescription, identity: false), "checklist.patientIdentityMatches");
        await MissingAsync(await ConfirmationAsync(prescription, skipItems: 1), $"itemAcknowledgements.{firstItem}");
        await MissingAsync(await ConfirmationAsync(prescription, version: 2), "checklistVersion");
        var allMissing = new[] { "checklistVersion", "checklist.prescriberAndDateLegible", "checklist.patientIdentityMatches", $"itemAcknowledgements.{firstItem}", $"itemAcknowledgements.{prescription["items"][1].GetProperty("id").GetGuid()}" };
        await MissingAsync(new { itemAcknowledgements = new object?[] { null } }, allMissing);
        await MissingAsync(new { }, allMissing);

        await pharmacy.Owner.UploadAsync($"{Url(prescription)}/attachments", Png);
        await MissingAsync(await ConfirmationAsync(prescription, attachment: false), "checklist.attachmentMatchesItems");
        (await GetAsync(prescription))["status"].GetString().Should().Be("PendingVerification");
    }

    [Fact] // US-08-08-AC3, AC4, AC5, AC6, TS-08-041…044
    public async Task Resolve_a_free_text_item_to_a_controlled_medicine()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var controlled = await pharmacy.MedicineIdAsync("Controlled", packSize: 14);
        var prescription = await SubmittedAsync(new { items = new[] { new { freeTextMedicineName = "Augmentin 1g", prescribedQuantity = 2, prescribedUnit = "Pack" } } });
        await ShouldFailAsync(VerifyAsync(prescription), 422, "PRESCRIPTIONS.ITEM_UNRESOLVED");

        var action = $"items/{prescription["items"][0].GetProperty("id").GetGuid()}/resolve";
        (await ActAsync(prescription, action, new { })).FieldError("medicineId").Should().Be("COMMON.REQUIRED");
        await ShouldFailAsync(ActAsync(prescription, action, new { medicineId = Guid.NewGuid() }), 422, "PRESCRIPTIONS.MEDICINE_INVALID");
        var resolved = await ActAsync(prescription, action, new { medicineId = controlled }, pharmacist);
        resolved.Status.Should().Be(200, resolved.Text);
        (resolved["medicineId"].GetGuid(), resolved["freeTextMedicineName"].GetString(), resolved["resolvedBy"].GetGuid(), resolved["prescribedQuantityBaseUnits"].GetInt32(), resolved["isResolved"].GetBoolean())
            .Should().Be((controlled, "Augmentin 1g", pharmacist.Id, 28, true));
        resolved.Body.IsNull("resolvedAt").Should().BeFalse();
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE action = 'PRESCRIPTIONS.UPDATED' AND actor_user_id = @u AND entity_id = @e", ("u", pharmacist.Id), ("e", prescription.Id))).Should().Be(1);
        await ShouldFailAsync(ActAsync(prescription, action, new { medicineId = controlled }), 409, "PRESCRIPTIONS.INVALID_STATUS_TRANSITION");

        // An edit of the dose keeps the text the medicine came from.
        var edited = await pharmacy.Owner.PatchAsync($"{Url(prescription)}/items/{resolved.Id}", new { dosage = "1 g" }, resolved.ETag);
        (edited["freeTextMedicineName"].GetString(), edited["resolvedBy"].GetGuid()).Should().Be(("Augmentin 1g", pharmacist.Id));

        // Another medicine corrects a wrong choice; what the doctor wrote stays (FR-08-019).
        var corrected = await pharmacy.Owner.PatchAsync($"{Url(prescription)}/items/{resolved.Id}", new { medicineId = await pharmacy.MedicineIdAsync("Controlled", packSize: 7) }, edited.ETag);
        corrected.Status.Should().Be(200, corrected.Text);
        (corrected["freeTextMedicineName"].GetString(), corrected["prescribedQuantityBaseUnits"].GetInt32()).Should().Be(("Augmentin 1g", 14));

        await ShouldFailAsync(VerifyAsync(prescription), 422, "PRESCRIPTIONS.PATIENT_REQUIRED");
        await pharmacy.Owner.PatchAsync(Url(prescription), new { patientId = await pharmacy.PatientAsync() }, (await GetAsync(prescription)).ETag);
        await ShouldFailAsync(VerifyAsync(prescription), 422, "PRESCRIPTIONS.ATTACHMENT_REQUIRED");
        await pharmacy.Owner.UploadAsync($"{Url(prescription)}/attachments", Png);
        (await VerifyAsync(prescription)).Status.Should().Be(200);
    }

    [Fact] // US-08-08-AC5 (setting) and the edge case of an expired prescription, TS-08-043
    public async Task Verification_checks_the_attachment_setting_and_the_date()
    {
        var prescription = await SubmittedAsync(new { items = new[] { PrescriptionData.Item(await pharmacy.MedicineIdAsync()) } });
        await SetAsync("RequireAttachmentForVerification", true);
        await ShouldFailAsync(VerifyAsync(prescription), 422, "PRESCRIPTIONS.ATTACHMENT_REQUIRED");
        await pharmacy.Owner.UploadAsync($"{Url(prescription)}/attachments", Png);
        await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET scan_status = 'Infected' WHERE prescription_id = @p", ("p", prescription.Id));
        await ShouldFailAsync(VerifyAsync(prescription), 422, "PRESCRIPTIONS.ATTACHMENT_REQUIRED");
        await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET scan_status = 'Clean' WHERE prescription_id = @p", ("p", prescription.Id));

        await pharmacy.AgeAsync(prescription.Id, 31);
        await ShouldFailAsync(VerifyAsync(prescription), 422, "PRESCRIPTIONS.EXPIRED");
        await pharmacy.AgeAsync(prescription.Id, 30);
        (await VerifyAsync(prescription)).Status.Should().Be(200, "the last day is valid");
    }

    [Fact] // US-08-10-AC1, AC3, TS-08-053, TS-08-055 (dispensing records come with T-6.7)
    public async Task Cancel_with_a_reason()
    {
        var prescription = await pharmacy.PrescriptionAsync(new { items = new[] { PrescriptionData.Item(await pharmacy.MedicineIdAsync()) } });
        await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_items SET dispensed_quantity_base_units = 15 WHERE prescription_id = @p", ("p", prescription.Id));
        await pharmacy.SetStatusAsync(prescription.Id, "PartiallyDispensed");
        foreach (var reason in new[] { null, "   x   ", new string('r', 501) })
        {
            (await ActAsync(prescription, "cancel", new { reason })).FieldError("reason").Should().Be("PRESCRIPTIONS.CANCEL_REASON_REQUIRED");
        }

        var cancelled = await ActAsync(prescription, "cancel", new { reason = "Doctor changed therapy" });
        cancelled.Status.Should().Be(200, cancelled.Text);
        (cancelled["status"].GetString(), cancelled["cancelledBy"].GetGuid(), cancelled["cancelReason"].GetString()).Should().Be(("Cancelled", pharmacy.OwnerId, "Doctor changed therapy"));
        cancelled["items"][0].GetProperty("dispensedQuantityBaseUnits").GetInt32().Should().Be(15);
        var last = cancelled["history"].EnumerateArray().Last();
        (last.Text("fromStatus"), last.Text("reason")).Should().Be(("PartiallyDispensed", "Doctor changed therapy"));
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.CANCELLED", prescription.Id)).Should().Be(1);

        await ShouldFailAsync(ActAsync(prescription, "cancel", new { reason = "Once more" }), 409, "PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
        var full = await pharmacy.PrescriptionAsync();
        await pharmacy.SetStatusAsync(full.Id, "FullyDispensed");
        await ShouldFailAsync(ActAsync(full, "cancel", new { reason = "Too late now" }), 409, "PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
    }

    [Fact] // US-08-08-AC7, US-08-10-AC4, TS-08-045, TS-08-056
    public async Task A_cashier_cannot_verify_resolve_or_cancel()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var prescription = await SubmittedAsync(new { items = new[] { new { freeTextMedicineName = "Augmentin 1g", prescribedQuantity = 1, prescribedUnit = "Pack" } } });
        var before = await GetAsync(prescription);
        var resolve = $"items/{prescription["items"][0].GetProperty("id").GetGuid()}/resolve";

        await ShouldFailAsync(VerifyAsync(prescription, cashier), 403, "IDENTITY.PERMISSION_DENIED");
        await ShouldFailAsync(ActAsync(prescription, resolve, new { medicineId = await pharmacy.MedicineIdAsync() }, cashier), 403, "IDENTITY.PERMISSION_DENIED");
        await ShouldFailAsync(ActAsync(prescription, "cancel", new { reason = "Not mine to decide" }, cashier), 403, "IDENTITY.PERMISSION_DENIED");

        (await GetAsync(prescription)).ETag.Should().Be(before.ETag, "nothing changed");
    }
}
