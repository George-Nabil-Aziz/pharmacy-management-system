using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>T-4.1: supplier records, status and contacts.</summary>
public sealed class SuppliersTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = "/api/v1/suppliers";

    private async Task<ApiResponse> CreateAsync(object body)
    {
        var response = await pharmacy.Owner.PostAsync(Url, body);
        response.Status.Should().Be(201, response.Text);
        return response;
    }

    private Task<ApiResponse> NewAsync() => CreateAsync(new { nameEn = $"Supplier {Guid.NewGuid():N}" });

    private async Task<JsonElement> AuditAsync(string action, Guid id, string column)
        => JsonSerializer.Deserialize<JsonElement>(await pharmacy.ScalarAsync<string>(
            $"SELECT {column}::text FROM platform.audit_logs WHERE action = @a AND entity_id = @e", ("a", action), ("e", id)));

    private static string?[] Errors(ApiResponse response, string field)
        => [.. response["errors"].GetProperty(field).EnumerateArray().Select(e => e.GetString())];

    [Fact] // US-05-01-AC1, TS-05-001
    public async Task Create_supplier_with_a_generated_code_and_normalized_numbers()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);

        var created = await manager.PostAsync(Url, new { nameEn = "Ibn Sina Pharma", taxRegistrationNumber = "200-123-456", paymentTermsDays = 30, creditLimit = 250000.00m, phone = "02 2345 6789" });

        created.Status.Should().Be(201, created.Text);
        created.ETag.Should().NotBeNull();
        created["code"].GetString().Should().MatchRegex("^SUP-[0-9]{5}$");
        created["taxRegistrationNumber"].GetString().Should().Be("200123456");
        created["status"].GetString().Should().Be("Active");
        created["creditLimit"].GetDecimal().Should().Be(250000.00m);
        created["phone"].GetString().Should().Be("+20223456789");

        // A user of the other branch sees the same supplier list.
        var other = await pharmacy.UserAsync(SystemRoles.Inventory, branches: pharmacy.OtherBranchId);
        (await other.GetAsync($"{Url}?search=200-123-456"))["totalCount"].GetInt32().Should().Be(1);

        var audit = await AuditAsync("PROCUREMENT.SUPPLIER_CREATED", created.Id, "after_json");
        audit.GetProperty("nameEn").GetString().Should().Be("Ibn Sina Pharma");
        audit.GetProperty("creditLimit").GetDecimal().Should().Be(250000.00m);
    }

    [Fact] // US-05-01 edge case: a hand-typed code is skipped by the generator; codes stay unique under parallel creates
    public async Task Generated_codes_skip_taken_codes_and_are_unique_in_parallel()
    {
        var last = int.Parse((await NewAsync())["code"].GetString()![4..], System.Globalization.CultureInfo.InvariantCulture);
        await CreateAsync(new { nameEn = "Typed", code = $"sup-{last + 1:D5}" });
        (await NewAsync())["code"].GetString().Should().Be($"SUP-{last + 2:D5}");

        var codes = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ => (await NewAsync())["code"].GetString()));
        codes.Should().OnlyHaveUniqueItems();
    }

    [Fact] // US-05-01-AC2, TS-05-002
    public async Task Duplicate_code_or_tax_number_is_rejected_also_against_an_inactive_supplier()
    {
        var first = await CreateAsync(new { nameEn = "First", code = "IBNSINA", taxRegistrationNumber = "300123456" });
        await pharmacy.Owner.PostAsync($"{Url}/{first.Id}/deactivate", new { reason = "Licence suspended" });

        var code = await pharmacy.Owner.PostAsync(Url, new { nameEn = "Second", code = "ibnsina" });
        var tax = await pharmacy.Owner.PostAsync(Url, new { nameEn = "Second", taxRegistrationNumber = "300 123 456" });

        (code.Status, code.Code).Should().Be((409, "PROCUREMENT.SUPPLIER_CODE_DUPLICATE"));
        (tax.Status, tax.Code).Should().Be((409, "PROCUREMENT.SUPPLIER_TAX_NUMBER_DUPLICATE"));
        (await pharmacy.Owner.GetAsync($"{Url}?search=Second"))["totalCount"].GetInt32().Should().Be(0);

        var other = await NewAsync();
        var update = await pharmacy.Owner.PutAsync($"{Url}/{other.Id}", new { nameEn = "Other", taxRegistrationNumber = "300123456" }, other.ETag);
        update.Code.Should().Be("PROCUREMENT.SUPPLIER_TAX_NUMBER_DUPLICATE");

        var parallel = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => pharmacy.Owner.PostAsync(Url, new { nameEn = "Parallel", code = "SAME" })));
        parallel.Count(r => r.Status == 201).Should().Be(1);
        parallel.Where(r => r.Status != 201).Should().OnlyContain(r => r.Code == "PROCUREMENT.SUPPLIER_CODE_DUPLICATE");
    }

    [Fact] // US-05-01-AC3, TS-05-003
    public async Task The_second_update_with_the_same_etag_fails_and_the_audit_has_before_and_after()
    {
        var supplier = await CreateAsync(new { nameEn = "Terms", paymentTermsDays = 30 });
        var url = $"{Url}/{supplier.Id}";

        (await pharmacy.Owner.PutAsync(url, new { nameEn = "Terms", paymentTermsDays = 45 })).Code.Should().Be("COMMON.PRECONDITION_REQUIRED");
        var responses = await Task.WhenAll(
            pharmacy.Owner.PutAsync(url, new { nameEn = "Terms", paymentTermsDays = 45 }, supplier.ETag),
            pharmacy.Owner.PutAsync(url, new { nameEn = "Terms", paymentTermsDays = 45 }, supplier.ETag));

        responses.Select(r => r.Status).Should().BeEquivalentTo([200, 412]);
        responses.Single(r => r.Status == 412).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        responses.Single(r => r.Status == 200).ETag.Should().NotBe(supplier.ETag);
        var saved = await pharmacy.Owner.GetAsync(url);
        saved["paymentTermsDays"].GetInt32().Should().Be(45);
        saved["code"].GetString().Should().Be(supplier["code"].GetString(), "an omitted code keeps the current one");
        (await AuditAsync("PROCUREMENT.SUPPLIER_UPDATED", supplier.Id, "before_json")).ToString().Should().Be("""{"paymentTermsDays": 30}""");
        (await AuditAsync("PROCUREMENT.SUPPLIER_UPDATED", supplier.Id, "after_json")).ToString().Should().Be("""{"paymentTermsDays": 45}""");
    }

    [Fact] // US-05-01-AC4, TS-05-004 (3,000 suppliers)
    public async Task Search_and_filter()
    {
        await pharmacy.ExecuteAsync("""
            INSERT INTO procurement.suppliers (id, organization_id, code, name_en, search_text, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), @o, 'BULK-' || n, 'Bulk ' || n, 'bulk ' || n, now(), @u, now(), @u FROM generate_series(1, 3000) n
            """, ("o", pharmacy.OrganizationId), ("u", pharmacy.OwnerId));
        var active = await CreateAsync(new { nameAr = "الشركة المُتّحدة للأدوية", nameEn = "United Drugs", code = "UNITED-1", taxRegistrationNumber = "400123456", phone = "01112345678" });
        var inactive = await CreateAsync(new { nameAr = "المتحدة للتوزيع" });
        await pharmacy.Owner.PostAsync($"{Url}/{inactive.Id}/deactivate", new { reason = "No longer used" });

        var accountant = await pharmacy.UserAsync(SystemRoles.Accountant);
        var found = await accountant.GetAsync($"{Url}?search=المتحدة&status=Active&page=1&pageSize=25");
        found["totalCount"].GetInt32().Should().Be(1);
        found["items"][0].GetProperty("id").GetGuid().Should().Be(active.Id);

        foreach (var term in new[] { "united-1", "UNITED dr", "شركه المتحده", "400-123-456", "0111234", "%2B201112345678" })
        {
            var result = await accountant.GetAsync($"{Url}?search={term}");
            result["items"].EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal([active.Id], term);
        }

        var page = await accountant.GetAsync($"{Url}?search=bulk&sort=-code&pageSize=2");
        page["totalCount"].GetInt32().Should().Be(3000);
        page["items"].EnumerateArray().Select(i => i.GetProperty("code").GetString()).Should().Equal("BULK-999", "BULK-998");
        (await accountant.GetAsync($"{Url}?sort=phone&status=Old")).Code.Should().Be("COMMON.VALIDATION_FAILED");
        (await accountant.GetAsync($"{Url}?pageSize=101")).Status.Should().Be(400);
    }

    [Fact] // US-05-01-AC5 (roles), TS-05-005; the credit limit is only for users with procurement.supplier-ledger.read
    public async Task Permissions_and_credit_limit_visibility()
    {
        var supplier = await CreateAsync(new { nameEn = "Secret limit", creditLimit = 1000 });

        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await cashier.PostAsync(Url, new { nameEn = "X" })).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        var inventory = await pharmacy.UserAsync(SystemRoles.Inventory);
        (await inventory.GetAsync($"{Url}/{supplier.Id}")).Text.Should().NotContain("creditLimit");
        (await inventory.GetAsync($"{Url}?search=secret")).Text.Should().NotContain("creditLimit");
        var accountant = await pharmacy.UserAsync(SystemRoles.Accountant);
        (await accountant.GetAsync($"{Url}/{supplier.Id}"))["creditLimit"].GetDecimal().Should().Be(1000m);
        (await accountant.PostAsync(Url, new { nameEn = "X" })).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "an accountant only reads suppliers");
        (await pharmacy.Owner.GetAsync($"{Url}/{Guid.NewGuid()}")).Code.Should().Be("COMMON.NOT_FOUND");
    }

    [Fact] // US-05-01-AC6, TS-05-005
    public async Task Every_invalid_field_is_reported()
    {
        var response = await pharmacy.Owner.PostAsync(Url, new { nameEn = " ", code = "a b", paymentTermsDays = 400, creditLimit = 1.234m, phone = "12345", email = "x@", taxRegistrationNumber = "12345678" });

        (response.Status, response.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
        Errors(response, "nameAr").Should().Equal("PROCUREMENT.SUPPLIER_NAME_REQUIRED");
        Errors(response, "nameEn").Should().Equal("PROCUREMENT.SUPPLIER_NAME_REQUIRED");
        Errors(response, "code").Should().Equal("PROCUREMENT.SUPPLIER_CODE_INVALID");
        Errors(response, "paymentTermsDays").Should().Equal("PROCUREMENT.SUPPLIER_TERMS_INVALID");
        Errors(response, "creditLimit").Should().Equal("PROCUREMENT.SUPPLIER_TERMS_INVALID");
        Errors(response, "phone").Should().Equal("PROCUREMENT.PHONE_INVALID");
        Errors(response, "email").Should().Equal("PROCUREMENT.EMAIL_INVALID");
        Errors(response, "taxRegistrationNumber").Should().Equal("PROCUREMENT.SUPPLIER_TAX_NUMBER_INVALID");
    }

    [Fact] // US-05-02-AC1, AC4, TS-05-006, TS-05-009 (status part)
    public async Task Deactivate_and_reactivate()
    {
        var supplier = await NewAsync();

        var off = await pharmacy.Owner.PostAsync($"{Url}/{supplier.Id}/deactivate", new { reason = "Distributor licence suspended in Giza" });
        off.Status.Should().Be(200);
        off["status"].GetString().Should().Be("Inactive");
        off["deactivatedAt"].GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        off["deactivationReason"].GetString().Should().Be("Distributor licence suspended in Giza");
        (await pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_DEACTIVATED", supplier.Id)).Should().Be(1);

        var on = await pharmacy.Owner.PostAsync($"{Url}/{supplier.Id}/reactivate", new { reason = "Licence reinstated" });
        on["status"].GetString().Should().Be("Active");
        on["deactivatedAt"].ValueKind.Should().Be(JsonValueKind.Null);
        (await pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_REACTIVATED", supplier.Id)).Should().Be(1);

        (await pharmacy.Owner.DeleteAsync($"{Url}/{supplier.Id}")).Status.Should().Be(405);
    }

    [Fact] // US-05-02-AC5, TS-05-010
    public async Task Invalid_status_changes_are_refused()
    {
        var supplier = await NewAsync();
        var inventory = await pharmacy.UserAsync(SystemRoles.Inventory);

        var unchanged = await pharmacy.Owner.PostAsync($"{Url}/{supplier.Id}/reactivate", new { reason = "Licence reinstated" });
        var reason = await pharmacy.Owner.PostAsync($"{Url}/{supplier.Id}/deactivate", new { reason = "old" });
        var denied = await inventory.PostAsync($"{Url}/{supplier.Id}/deactivate", new { reason = "Licence suspended" });

        (unchanged.Status, unchanged.Code).Should().Be((409, "PROCUREMENT.SUPPLIER_STATUS_UNCHANGED"));
        reason.Status.Should().Be(400);
        Errors(reason, "reason").Should().Equal("PROCUREMENT.REASON_REQUIRED");
        denied.Status.Should().Be(403);
        (await pharmacy.Owner.GetAsync($"{Url}/{supplier.Id}"))["status"].GetString().Should().Be("Active");
    }

    [Fact] // US-05-03-AC1, AC2, TS-05-011, TS-05-012
    public async Task Contacts_have_at_most_one_primary_also_under_concurrency()
    {
        var url = $"{Url}/{(await NewAsync()).Id}";
        var adel = await pharmacy.Owner.PostAsync($"{url}/contacts", new { name = "Mahmoud Adel", jobTitle = "Sales representative – Nasr City", phone = "01012345678", isPrimary = true });
        adel.Status.Should().Be(201, adel.Text);
        adel["phone"].GetString().Should().Be("+201012345678");
        (await pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_CONTACT_ADDED", adel.Id)).Should().Be(1);
        (await PrimariesAsync()).Should().Equal("Mahmoud Adel");

        var sara = await pharmacy.Owner.PostAsync($"{url}/contacts", new { name = "Sara Hassan", isPrimary = true });
        sara.Status.Should().Be(201);
        (await PrimariesAsync()).Should().Equal("Sara Hassan");

        var others = new List<ApiResponse>();
        for (var i = 0; i < 6; i++) others.Add(await pharmacy.Owner.PostAsync($"{url}/contacts", new { name = $"Contact {i}" }));
        var switches = await Task.WhenAll(others.Select(c => pharmacy.Owner.PutAsync($"{url}/contacts/{c.Id}", new { name = c["name"].GetString(), isPrimary = true }, c.ETag)));
        switches.Should().OnlyContain(r => r.Status == 200);
        (await PrimariesAsync()).Should().ContainSingle();

        async Task<string?[]> PrimariesAsync() => [.. (await pharmacy.Owner.GetAsync(url))["contacts"].EnumerateArray()
            .Where(c => c.GetProperty("isPrimary").GetBoolean()).Select(c => c.GetProperty("name").GetString())];
    }

    [Fact] // US-05-03-AC3, TS-05-013
    public async Task Contact_limit_and_validation()
    {
        var url = $"{Url}/{(await NewAsync()).Id}/contacts";
        var invalid = await pharmacy.Owner.PostAsync(url, new { name = "A", phone = "0101234", email = "sara@" });
        Errors(invalid, "name").Should().Equal("PROCUREMENT.CONTACT_NAME_INVALID");
        Errors(invalid, "phone").Should().Equal("PROCUREMENT.PHONE_INVALID");
        Errors(invalid, "email").Should().Equal("PROCUREMENT.EMAIL_INVALID");

        for (var i = 0; i < 18; i++) await pharmacy.Owner.PostAsync(url, new { name = $"Contact {i}" });
        var last = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => pharmacy.Owner.PostAsync(url, new { name = $"Late {i}" })));
        last.Select(r => r.Status).Should().BeEquivalentTo([201, 201, 422, 422]);
        last.Where(r => r.Status == 422).Should().OnlyContain(r => r.Code == "PROCUREMENT.CONTACT_LIMIT_EXCEEDED");
    }

    [Fact] // US-05-03-AC4, AC5 (roles and other supplier), TS-05-014, TS-05-015
    public async Task Edit_and_remove_a_contact()
    {
        var url = $"{Url}/{(await NewAsync()).Id}/contacts";
        var contact = await pharmacy.Owner.PostAsync(url, new { name = "Mahmoud Adel", phone = "01012345678" });
        var one = $"{url}/{contact.Id}";
        var body = new { name = "Mahmoud Adel", phone = "01112345678" };

        (await (await pharmacy.UserAsync(SystemRoles.Inventory)).PostAsync(url, body)).Status.Should().Be(403);
        (await pharmacy.Owner.PutAsync($"{Url}/{(await NewAsync()).Id}/contacts/{contact.Id}", body, contact.ETag)).Code.Should().Be("COMMON.NOT_FOUND");
        (await pharmacy.Owner.PutAsync(one, body)).Status.Should().Be(428);
        var edited = await pharmacy.Owner.PutAsync(one, body, contact.ETag);
        edited.Status.Should().Be(200);
        edited["phone"].GetString().Should().Be("+201112345678");
        (await pharmacy.Owner.PutAsync(one, body, contact.ETag)).Status.Should().Be(412);
        (await AuditAsync("PROCUREMENT.SUPPLIER_CONTACT_UPDATED", contact.Id, "before_json")).GetProperty("phone").GetString().Should().Be("+201012345678");

        (await pharmacy.Owner.DeleteAsync(one)).Status.Should().Be(204);
        (await pharmacy.Owner.DeleteAsync(one)).Status.Should().Be(404);
        (await AuditAsync("PROCUREMENT.SUPPLIER_CONTACT_REMOVED", contact.Id, "before_json")).GetProperty("contact").GetProperty("name").GetString().Should().Be("Mahmoud Adel");
    }
}
