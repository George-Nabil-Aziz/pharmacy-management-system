using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-14: corrections of a batch and its own selling price.</summary>
public sealed class InventoryBatchCorrectionTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private const string Reason = "Typo at receiving, pack shows 09/2031";

    private string BatchUrl(Guid batch) => $"{Url}/batches/{batch}";

    private Task<ApiResponse> CorrectAsync(Guid batch, object body, string? etag, TestUser? user = null) => (user ?? Pharmacy.Owner).PatchAsync(BatchUrl(batch) + "/metadata", body, etag);

    private async Task<(Guid Medicine, Guid Batch, string ETag)> BatchAsync(int onHand = 5, string? number = null)
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var batch = await Pharmacy.BatchAsync(medicine, onHand, number: number);
        return (medicine, batch, (await Pharmacy.Owner.GetAsync(BatchUrl(batch))).ETag!);
    }

    [Fact] // US-04-14-AC1, TS-04-096
    public async Task A_new_batch_is_corrected_with_an_audit_entry()
    {
        var (_, batch, etag) = await BatchAsync(number: "WRONG");
        var manager = await Pharmacy.UserAsync("MANAGER");

        var corrected = await CorrectAsync(batch, new { batchNumber = "right-1", expiry = "09/2031", reason = Reason }, etag, manager);

        corrected.Status.Should().Be(200, corrected.Text);
        (corrected["batchNumber"].GetString(), corrected["expiryDate"].GetString()).Should().Be(("RIGHT-1", "2031-09-30"));
        corrected.ETag.Should().NotBe(etag);
        (await Pharmacy.ScalarAsync<string>("SELECT concat(before_json ->> 'batchNumber', ' ', after_json ->> 'batchNumber', ' ', after_json ->> 'expiryDate', ' ', after_json ->> 'reason') FROM platform.audit_logs WHERE entity_id = @b", ("b", batch)))
            .Should().Be($"WRONG RIGHT-1 2031-09-30 {Reason}");
        (await CorrectAsync(batch, new { expiry = "2026-01-31", reason = Reason }, corrected.ETag))["status"].GetString().Should().Be("Expired", "the status follows at once");
    }

    [Fact] // US-04-14-AC2, TS-04-097
    public async Task A_batch_with_history_is_not_corrected()
    {
        var (medicine, batch, _) = await BatchAsync();
        await Pharmacy.SellAsync(await Pharmacy.StockContextAsync(), StockData.Line(medicine, 1));

        var refused = await CorrectAsync(batch, new { expiry = "09/2031", reason = Reason }, (await Pharmacy.Owner.GetAsync(BatchUrl(batch))).ETag);

        (refused.Status, refused.Code).Should().Be((409, "INVENTORY.BATCH_METADATA_LOCKED"));
    }

    [Theory] // US-04-14-AC7, TS-04-196, BR-04-035: a correction here has no approval
    [InlineData(0, 1, "INVENTORY.EXPIRED_BATCH_NEEDS_ADJUSTMENT")]
    [InlineData(-30, 300, "INVENTORY.EXPIRED_BATCH_NEEDS_ADJUSTMENT")]
    [InlineData(-30, 0, null)]
    [InlineData(1, 300, null)]
    [InlineData(0, null, null)]
    public async Task An_expired_batch_is_not_made_sellable_here(int from, int? to, string? code)
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var batch = await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 5, today.AddDays(from));
        var before = await Pharmacy.Owner.GetAsync(BatchUrl(batch));

        var answer = await CorrectAsync(batch, new { batchNumber = "RIGHT", expiry = to is { } days ? $"{today.AddDays(days):yyyy-MM-dd}" : null, reason = Reason }, before.ETag);

        (answer.Status, answer.Code).Should().Be((code is null ? 200 : 409, code), answer.Text);
        (await Pharmacy.AuditCountAsync("INVENTORY.BATCH_METADATA_UPDATED", batch)).Should().Be(code is null ? 1 : 0);
        (await Pharmacy.Owner.GetAsync(BatchUrl(batch))).ETag.Should().Be(code is null ? answer.ETag : before.ETag);
    }

    [Fact] // US-04-14-AC7: a batch in quarantine would be sellable after its release
    public async Task An_expired_batch_in_quarantine_is_not_corrected_to_a_later_date()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var batch = await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 5, today, quarantined: true);

        (await CorrectAsync(batch, new { expiry = "09/2031", reason = Reason }, (await Pharmacy.Owner.GetAsync(BatchUrl(batch))).ETag)).Code.Should().Be("INVENTORY.EXPIRED_BATCH_NEEDS_ADJUSTMENT");
    }

    [Fact] // US-04-14-AC5, AC6, TS-04-100, TS-04-101, VR-04-006
    public async Task Wrong_values_and_stale_etags_are_refused()
    {
        var (medicine, batch, etag) = await BatchAsync(number: "N1");
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        await Pharmacy.BatchAsync(medicine, 1, today.AddDays(100), number: "N2");

        var invalid = await CorrectAsync(batch, new { batchNumber = "a b", expiry = "2026-02-30", reason = "typo" }, etag);
        (invalid.FieldError("batchNumber"), invalid.FieldError("expiryDate"), invalid.FieldError("reason")).Should().Be(("INVENTORY.BATCH_NUMBER_INVALID", "INVENTORY.EXPIRY_DATE_INVALID", "INVENTORY.REASON_REQUIRED"));
        (await CorrectAsync(batch, new { batchNumber = "N3", reason = Reason }, null)).Status.Should().Be(428);
        (await CorrectAsync(batch, new { batchNumber = "N3", reason = Reason }, "\"1\"")).Status.Should().Be(412);
        (await CorrectAsync(batch, new { batchNumber = "N2", reason = Reason }, etag)).Code.Should().Be("INVENTORY.BATCH_EXPIRY_MISMATCH");
        (await CorrectAsync(batch, new { batchNumber = "N2", expiry = $"{today.AddDays(100):yyyy-MM-dd}", reason = Reason }, etag)).Code.Should().Be("INVENTORY.BATCH_EXISTS");
        (await CorrectAsync(await Pharmacy.BatchAsync(medicine, 1, branch: Pharmacy.OtherBranchId), new { batchNumber = "N3", reason = Reason }, etag)).Code.Should().Be("COMMON.NOT_FOUND");
        (await Pharmacy.Owner.PutAsync(BatchUrl(batch) + "/selling-price-override", new { sellingPriceOverride = 0 }, etag)).FieldError("sellingPriceOverride").Should().Be("INVENTORY.SELLING_PRICE_INVALID");
    }

    [Fact] // US-04-14-AC3, AC4, TS-04-098, TS-04-099
    public async Task The_price_of_a_batch_is_used_by_the_next_sale_until_it_is_removed()
    {
        var (medicine, batch, etag) = await BatchAsync();
        var context = await Pharmacy.StockContextAsync();
        var url = BatchUrl(batch) + "/selling-price-override";
        (await (await Pharmacy.UserAsync("INVENTORY")).PutAsync(url, new { sellingPriceOverride = 95 }, etag)).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "it needs catalog.prices.update too");

        var set = await (await Pharmacy.UserAsync("MANAGER")).PutAsync(url, new { sellingPriceOverride = 95.25 }, etag);
        set["sellingPriceOverride"].GetDecimal().Should().Be(95.25m, set.Text);
        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 1))).Lines[0].Batches[0].SellingPriceOverride.Should().Be(95.25m);

        (await Pharmacy.Owner.PutAsync(url, new { sellingPriceOverride = (decimal?)null }, set.ETag)).Status.Should().Be(200);
        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 1))).Lines[0].Batches[0].SellingPriceOverride.Should().BeNull();
        (await Pharmacy.AuditCountAsync("INVENTORY.BATCH_METADATA_UPDATED", batch)).Should().Be(2);
    }
}
