using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>The warning about a patient who is registered already, and the list of likely duplicates (US-07-14).</summary>
public sealed class PatientDuplicateTests(TwoPharmacies pharmacies) : IClassFixture<TwoPharmacies>
{
    private const string Url = "/api/v1/patients", Candidates = $"{Url}/duplicate-candidates";
    private readonly TestPharmacy pharmacy = pharmacies.Pharmacy;

    private static string NewPhone() => $"010{Random.Shared.Next(10_000_000, 99_999_999)}";

    private async Task<ApiResponse> CreateAsync(string name, string phone, int? birthYear = null, string? dateOfBirth = null)
    {
        var created = await pharmacy.Owner.PostAsync(Url, new { fullName = name, mobilePhone = phone, birthYear, dateOfBirth, confirmNotDuplicate = true });
        created.Status.Should().Be(201, created.Text);
        return created;
    }

    private static List<JsonElement> Found(ApiResponse refused)
    {
        (refused.Status, refused.Code).Should().Be((409, "PATIENTS.POSSIBLE_DUPLICATE"), refused.Text);
        return [.. refused["candidates"].EnumerateArray()];
    }

    private Task<long> CountAsync() => pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.patients");

    [Fact] // US-07-14-AC1, TS-07-091
    public async Task The_same_phone_is_a_warning_with_masked_fields_and_creates_nobody()
    {
        var phone = NewPhone();
        var known = await CreateAsync("Samia Fouad", phone, birthYear: 1980);
        var (cashier, before) = (await pharmacy.UserAsync(SystemRoles.Cashier), await CountAsync());

        var refused = await cashier.PostAsync(Url, new { fullName = "Karim Fouad", mobilePhone = $"+20{phone[1..]}" });

        var candidate = Found(refused).Should().ContainSingle().Subject;
        candidate.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "patientCode", "fullName", "maskedPhone", "ageYears", "status");
        (candidate.GetProperty("id").GetGuid(), candidate.Text("patientCode"), candidate.Text("fullName"), candidate.Text("maskedPhone"))
            .Should().Be((known.Id, known["patientCode"].GetString(), "Samia Fouad", "•••••••" + phone[^4..]));
        candidate.GetProperty("ageYears").GetInt32().Should().Be(known["ageYears"].GetInt32());
        refused.Text.Should().NotContain(phone[1..]);
        (await CountAsync()).Should().Be(before);
        var next = await CreateAsync("Somebody Else", NewPhone());
        string.CompareOrdinal(next["patientCode"].GetString(), known["patientCode"].GetString()).Should().Be(1, "the refused request must not use a code");
    }

    [Fact] // US-07-14-AC2, TS-07-092
    public async Task Somebody_else_with_the_same_phone_can_be_confirmed()
    {
        var phone = NewPhone();
        await CreateAsync("Father Nabil", phone);

        var son = await pharmacy.Owner.PostAsync(Url, new { fullName = "Son Nabil", mobilePhone = phone, confirmNotDuplicate = true });
        var nobodyLikeThis = await pharmacy.Owner.PostAsync(Url, new { fullName = "Unique Person", mobilePhone = NewPhone(), confirmNotDuplicate = true });

        son.Status.Should().Be(201, son.Text);
        Task<bool> Overridden(Guid id) => pharmacy.ScalarAsync<bool>("SELECT COALESCE((after_json ->> 'duplicateWarningOverridden')::boolean, false) FROM platform.audit_logs WHERE entity_id = @p AND action = 'PATIENTS.PROFILE_CHANGED'", ("p", id));
        (await Overridden(son.Id), await Overridden(nobodyLikeThis.Id)).Should().Be((true, false));
    }

    [Fact] // US-07-14-AC3 and edge cases, TS-07-093
    public async Task The_same_name_and_year_of_birth_is_a_warning()
    {
        var known = await CreateAsync("فاطمة السيد", NewPhone(), birthYear: 1975);

        Task<ApiResponse> TryAsync(int? birthYear = null, string? dateOfBirth = null) => pharmacy.Owner.PostAsync(Url, new { fullName = "فاطمه  السيد", mobilePhone = NewPhone(), birthYear, dateOfBirth });

        Found(await TryAsync(1975)).Select(c => c.GetProperty("id").GetGuid()).Should().Equal(known.Id);
        Found(await TryAsync(dateOfBirth: "1975-08-03")).Should().ContainSingle("an exact date is compared by its year");
        (await TryAsync(1976)).Status.Should().Be(201);
        (await TryAsync()).Status.Should().Be(201, "without a year only the phone counts");
    }

    [Fact] // US-07-14-AC1 at the same moment
    public async Task Two_people_who_register_the_same_patient_at_once_are_warned()
    {
        var phone = NewPhone();

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => pharmacy.Owner.PostAsync(Url, new { fullName = "Racing Patient", mobilePhone = phone })));

        answers.Count(a => a.Status == 201).Should().Be(1);
        answers.Where(a => a.Status != 201).Should().OnlyContain(a => a.Code == "PATIENTS.POSSIBLE_DUPLICATE");
    }

    [Fact] // US-07-14-AC4 and edge case (P, Q) once, TS-07-094
    public async Task The_list_has_every_pair_once_with_its_reasons()
    {
        var (shared, other) = (NewPhone(), NewPhone());
        var a = await CreateAsync("Pair Person", shared, birthYear: 1961);
        var b = await CreateAsync("Pair Pèrson", shared, dateOfBirth: "1961-02-03");
        var c = await CreateAsync("Pair Person", other, birthYear: 1961);
        var d = await CreateAsync("Different Name", shared);
        foreach (var status in new[] { "Inactive", "Anonymized" })
        {
            var gone = await CreateAsync("Pair Person", shared, birthYear: 1961);
            await pharmacy.ExecuteAsync("UPDATE patients.patients SET status = @s, anonymized_at = CASE WHEN @s = 'Anonymized' THEN now() END WHERE id = @p", ("s", status), ("p", gone.Id));
            if (status == "Inactive") await pharmacy.ExecuteAsync("UPDATE patients.patients SET mobile_phone_e164 = '+201000000001', birth_year = 1900 WHERE id = @p", ("p", gone.Id));
        }

        var page = await pharmacy.Owner.GetAsync($"{Candidates}?page=1&pageSize=100");

        page.Status.Should().Be(200, page.Text);
        Guid[] mine = [a.Id, b.Id, c.Id, d.Id];
        var pairs = page["items"].EnumerateArray().Where(p => mine.Contains(p.GetProperty("first").GetProperty("id").GetGuid()))
            .Select(p => (Pair: new[] { p.GetProperty("first").GetProperty("id").GetGuid(), p.GetProperty("second").GetProperty("id").GetGuid() }.Order().ToArray(), Reasons: string.Join(",", p.GetProperty("matchReasons").EnumerateArray().Select(r => r.GetString()))))
            .ToDictionary(p => (p.Pair[0], p.Pair[1]), p => p.Reasons);
        pairs.Should().BeEquivalentTo(new Dictionary<(Guid, Guid), string>
        {
            [(a.Id, b.Id)] = "SamePhone,SameNameAndBirthYear",
            [(a.Id, c.Id)] = "SameNameAndBirthYear", [(b.Id, c.Id)] = "SameNameAndBirthYear", [(a.Id, d.Id)] = "SamePhone", [(b.Id, d.Id)] = "SamePhone",
        });
        page["items"][0].GetProperty("first").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "patientCode", "fullName", "maskedPhone", "ageYears", "status");
        page.Text.Should().NotContain(shared[1..]).And.NotContain(other[1..]);

        var firstPage = await pharmacy.Owner.GetAsync($"{Candidates}?pageSize=1");
        (firstPage["items"].GetArrayLength(), firstPage["totalCount"].GetInt64()).Should().Be((1, page["totalCount"].GetInt64()));
        (await pharmacy.Owner.GetAsync($"{Candidates}?pageSize=101")).Code.Should().Be("COMMON.VALIDATION_FAILED");
    }

    [Fact] // US-07-14-AC1 (amended 2026-12-29), SPEC-07 §17: phone numbers cannot be tried one after the other
    public async Task Warnings_count_as_searches_and_a_new_patient_is_never_refused_by_the_limit()
    {
        var (phone, cashier) = (NewPhone(), await pharmacy.UserAsync(SystemRoles.Cashier));
        var known = await CreateAsync("Limited Person", phone);
        await pharmacy.ExecuteAsync("UPDATE patients.patients SET status = 'Inactive' WHERE id = @p", ("p", known.Id));
        object Body(bool confirm) => new { fullName = "Curious Person", mobilePhone = phone, confirmNotDuplicate = confirm };
        Found(await cashier.PostAsync(Url, Body(false)))[0].Text("status").Should().Be("Inactive");

        var answers = await Task.WhenAll(Enumerable.Range(0, 130).Select(_ => cashier.PostAsync(Url, Body(false))));

        answers.Should().OnlyContain(a => a.Status == 409);
        var hidden = answers.Where(a => a["candidates"].GetArrayLength() == 0).ToList();
        hidden.Should().HaveCountGreaterThanOrEqualTo(10).And.OnlyContain(a => a["candidatesHidden"].GetBoolean() && !a.Text.Contains("Limited Person", StringComparison.Ordinal));
        (await cashier.PostAsync(Url, new { fullName = "New Person", mobilePhone = NewPhone() })).Status.Should().Be(201, "nobody is like this one");
        (await cashier.PostAsync(Url, Body(true))).Status.Should().Be(201, "somebody at the counter is waiting");
    }

    [Fact] // US-07-14-AC5, TS-07-095
    public async Task Only_who_merges_sees_the_list()
    {
        foreach (var role in new[] { SystemRoles.Pharmacist, SystemRoles.Manager, SystemRoles.Cashier })
        {
            var denied = await (await pharmacy.UserAsync(role)).GetAsync(Candidates);
            (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"), role);
        }
    }

    [Fact] // US-07-15-AC7, TS-07-102 (CS-08)
    public async Task Patients_of_two_pharmacies_are_never_merged()
    {
        var (mine, theirs) = (await CreateAsync("Mine Alone", NewPhone()), await pharmacies.Outsider.PostAsync(Url, new { fullName = "Theirs Alone", mobilePhone = NewPhone() }));
        foreach (var (target, source) in new[] { (mine.Id, theirs.Id), (theirs.Id, mine.Id) })
        {
            var refused = await pharmacy.Owner.PostAsync($"{Url}/{target}/merge", new { sourcePatientId = source, reason = "Registered twice" }, key: CashDrawer.NewKey());
            (refused.Status, refused.Code).Should().Be((404, "PATIENTS.NOT_FOUND"));
        }

        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.patients WHERE id IN (@a, @b) AND status = 'Active'", ("a", mine.Id), ("b", theirs.Id))).Should().Be(2);
    }

    [Fact] // US-07-14-AC6, TS-07-095 (CS-08)
    public async Task A_patient_of_another_pharmacy_is_never_named()
    {
        var phone = NewPhone();
        var body = new { fullName = "Shared Person", mobilePhone = phone, birthYear = 1970 };
        (await pharmacies.Outsider.PostAsync(Url, body)).Status.Should().Be(201);

        (await pharmacy.Owner.PostAsync(Url, body)).Status.Should().Be(201);

        (await pharmacies.Outsider.GetAsync(Candidates))["totalCount"].GetInt64().Should().Be(0);
        (await pharmacy.Owner.GetAsync($"{Candidates}?pageSize=100")).Text.Should().NotContain("Shared Person");
    }
}
