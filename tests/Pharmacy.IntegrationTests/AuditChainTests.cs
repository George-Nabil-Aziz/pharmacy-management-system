using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>The hash chain of the audit log and its verification (US-10-03). Every test has an organization of its own, except those over the API.</summary>
public sealed class AuditChainTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Verifications = "/api/v1/audit/chain/verifications";

    private IBackgroundJob Job(string name) => pharmacy.Factory.Services.GetServices<IBackgroundJob>().Single(j => j.Name == name);

    private Task SealAsync() => Job("platform.audit-sealing").RunAsync(default);

    private Task VerifyAsync() => Job("platform.audit-verification").RunAsync(default);

    /// <summary>Committed entries of an organization, one second apart, the last one now.</summary>
    private Task WriteAsync(Guid organization, int count, TimeSpan? age = null)
        => pharmacy.ExecuteAsync("""
            INSERT INTO platform.audit_logs (id, organization_id, actor_user_id, action, entity_type, entity_id, before_json, after_json, correlation_id, occurred_at, ip_address, user_agent)
            SELECT gen_random_uuid(), @o, gen_random_uuid(), 'CATALOG.PRICE_CHANGED', 'Medicine', gen_random_uuid(), '{"packPrice": 10.50}', jsonb_build_object('packPrice', 12.00 + n, 'b', 'نص "مقتبس"'), 'c' || n,
                   now() - @age - (@n - n) * interval '1 second', '10.0.0.1', 'Browser'
            FROM generate_series(1, @n) n
            """, ("o", organization), ("n", count), ("age", age ?? TimeSpan.Zero));

    /// <summary>What somebody with full rights on the database can do: the protection is switched off for the statement.</summary>
    private Task TamperAsync(string sql, Guid organization)
        => pharmacy.ExecuteAsync($"ALTER TABLE platform.audit_logs DISABLE TRIGGER USER; ALTER TABLE platform.audit_chain_heads DISABLE TRIGGER USER; {sql}; ALTER TABLE platform.audit_logs ENABLE TRIGGER USER; ALTER TABLE platform.audit_chain_heads ENABLE TRIGGER USER", ("o", organization));

    private async Task<Guid> ChainAsync(int entries)
    {
        var organization = Guid.CreateVersion7();
        await WriteAsync(organization, entries);
        await SealAsync();
        return organization;
    }

    /// <summary>Result, reason, first failing entry and number of checked entries of the newest check.</summary>
    private Task<string> LastAsync(Guid organization) => pharmacy.ScalarAsync<string>("""
        SELECT concat_ws(' ', result, failure_reason, first_failing_sequence, entries_checked) FROM platform.audit_chain_verifications WHERE organization_id = @o ORDER BY started_at DESC, id DESC LIMIT 1
        """, ("o", organization));

    /// <summary>A full check of one organization by the job.</summary>
    private async Task<string> CheckAsync(Guid organization, bool full = true)
    {
        await pharmacy.ExecuteAsync("INSERT INTO platform.audit_chain_verifications (id, organization_id, trigger, is_full, requested_by, started_at) VALUES (gen_random_uuid(), @o, 'OnDemand', @full, gen_random_uuid(), clock_timestamp())",
            ("o", organization), ("full", full));
        await VerifyAsync();
        return await pharmacy.ScalarAsync<string>("""
            SELECT concat_ws(' ', result, failure_reason, first_failing_sequence, entries_checked) FROM platform.audit_chain_verifications WHERE organization_id = @o AND trigger = 'OnDemand' ORDER BY started_at DESC LIMIT 1
            """, ("o", organization));
    }

    [Fact] // US-10-03-AC1, TS-10-014. The hash is calculated here a second time from the description in SPEC-10 §8.5, not with the code of the application.
    public async Task Entries_are_sealed_into_a_chain_without_gaps()
    {
        var organization = await ChainAsync(3);

        await using var connection = new NpgsqlConnection(pharmacy.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT chain_sequence, previous_hash, hash, id::text, actor_user_id::text, entity_id::text, after_json->>'packPrice', correlation_id,
                   to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') FROM platform.audit_logs WHERE organization_id = @o ORDER BY chain_sequence
            """, connection);
        command.Parameters.AddWithValue("o", organization);
        await using var r = await command.ExecuteReaderAsync();
        var (previous, sequence) = (new string('0', 64), 0L);
        while (await r.ReadAsync())
        {
            sequence++;
            var canonical = $$"""
                {"actorType":"User","actorUserId":"{{r.GetString(4)}}","after":{"b":"نص \"مقتبس\"","packPrice":{{r.GetString(6)}}},"before":{"packPrice":10.50},"branchId":null,"chainKey":"{{organization}}","chainSequence":{{sequence}},"correlationId":"{{r.GetString(7)}}","entityId":"{{r.GetString(5)}}","entityType":"Medicine","eventCode":"CATALOG.PRICE_CHANGED","id":"{{r.GetString(3)}}","ipAddress":"10.0.0.1/32","occurredAt":"{{r.GetString(8)}}","organizationId":"{{organization}}","userAgent":"Browser"}
                """;
            r.GetInt64(0).Should().Be(sequence);
            r.GetString(1).Should().Be(previous);
            r.GetString(2).Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical + previous))), canonical);
            previous = r.GetString(2);
        }

        sequence.Should().Be(3);
        (await pharmacy.ScalarAsync<string>("SELECT last_sequence || ' ' || last_hash FROM platform.audit_chain_heads WHERE organization_id = @o", ("o", organization))).Should().Be($"3 {previous}");
    }

    [Fact] // Edge case of US-10-03, BR-10-004: the order of the chain is the order of sealing
    public async Task An_entry_that_is_committed_late_gets_the_next_number()
    {
        var organization = await ChainAsync(2);
        await WriteAsync(organization, 1, TimeSpan.FromMinutes(5)); // older than those that are sealed

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SealAsync())); // also when two sealers meet
        await SealAsync();

        (await pharmacy.ScalarAsync<string>("SELECT string_agg(correlation_id, ',' ORDER BY chain_sequence) FROM platform.audit_logs WHERE organization_id = @o", ("o", organization))).Should().Be("c1,c2,c1");
        (await CheckAsync(organization)).Should().Be("Passed 3");
    }

    [Fact] // US-10-03-AC2, TS-10-015. The scheduler comes every 30 seconds, so of the 60 seconds as many are left for the work itself.
    public async Task Ten_minutes_of_a_busy_day_are_sealed_and_checked_in_seconds()
    {
        var organizations = Enumerable.Range(0, 10).Select(_ => Guid.CreateVersion7()).ToList();
        foreach (var organization in organizations)
        {
            await WriteAsync(organization, 3000); // together 50 a second for ten minutes
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await SealAsync();

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE sealed_at IS NULL AND organization_id = ANY (@o)", ("o", organizations.ToArray()))).Should().Be(0);
        watch.Restart();
        await VerifyAsync();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "NFR-10-006: 200,000 entries a minute");
        foreach (var organization in organizations)
        {
            (await LastAsync(organization)).Should().Be("Passed 3000");
        }
    }

    [Theory] // US-10-03-AC3, TS-10-016, and US-10-01-AC6: what the database refuses to its own application
    [InlineData("UPDATE platform.audit_logs SET hash = repeat('f', 64) WHERE organization_id = @o")]
    [InlineData("UPDATE platform.audit_logs SET sealed_at = now() WHERE organization_id = @o")]
    [InlineData("UPDATE platform.audit_logs SET chain_sequence = NULL, previous_hash = NULL, hash = NULL, sealed_at = NULL WHERE organization_id = @o")]
    [InlineData("UPDATE platform.audit_logs SET after_json = '{}' WHERE organization_id = @o")]
    [InlineData("UPDATE platform.audit_logs SET correlation_id = 'x' WHERE organization_id = @o AND sealed_at IS NULL")]
    [InlineData("UPDATE platform.audit_logs SET correlation_id = 'x', chain_sequence = 9, previous_hash = repeat('0', 64), hash = repeat('0', 64), sealed_at = now() WHERE organization_id = @o AND sealed_at IS NULL")]
    [InlineData("INSERT INTO platform.audit_logs (id, organization_id, actor_user_id, action, entity_type, entity_id, correlation_id, chain_sequence, previous_hash, hash, sealed_at) VALUES (gen_random_uuid(), @o, @o, 'A.B', 'X', @o, 'x', 7, repeat('0', 64), repeat('0', 64), now())")]
    [InlineData("DELETE FROM platform.audit_logs WHERE organization_id = @o")]
    [InlineData("UPDATE platform.audit_chain_heads SET last_sequence = last_sequence - 1 WHERE organization_id = @o")]
    [InlineData("UPDATE platform.audit_chain_heads SET last_hash = repeat('f', 64) WHERE organization_id = @o")]
    [InlineData("DELETE FROM platform.audit_chain_heads WHERE organization_id = @o")]
    [InlineData("TRUNCATE platform.audit_chain_heads")]
    public async Task A_sealed_entry_and_the_content_of_any_entry_cannot_be_changed(string sql)
    {
        var organization = await ChainAsync(2);
        await WriteAsync(organization, 1);
        const string Content = "SELECT md5(string_agg(a::text, '|' ORDER BY id)) || (SELECT h::text FROM platform.audit_chain_heads h WHERE organization_id = @o) FROM platform.audit_logs a WHERE organization_id = @o";
        var before = await pharmacy.ScalarAsync<string>(Content, ("o", organization));

        (await FluentActions.Awaiting(() => pharmacy.ExecuteAsync(sql, ("o", organization))).Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().BeOneOf(PostgresErrorCodes.RestrictViolation, PostgresErrorCodes.CheckViolation);

        (await pharmacy.ScalarAsync<string>(Content, ("o", organization))).Should().Be(before);
    }

    [Fact] // US-10-03-AC4, TS-10-017; the weekly full check: validation rule VR-10-007
    public async Task The_chain_is_checked_every_night_and_completely_on_Sundays()
    {
        var organization = Guid.CreateVersion7();
        Task<string> RunsAsync() => pharmacy.ScalarAsync<string>("SELECT string_agg(concat_ws(' ', result, is_full, from_sequence, to_sequence, entries_checked), ', ' ORDER BY started_at, id) FROM platform.audit_chain_verifications WHERE organization_id = @o", ("o", organization));
        async Task AtAsync(string utc)
        {
            pharmacy.Factory.Clock.Now = DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture);
            await SealAsync();
            await VerifyAsync();
        }

        try
        {
            // Cairo is two hours ahead in winter. 5 January 2028 is a Wednesday.
            await WriteAsync(organization, 3);
            await AtAsync("2028-01-05T10:00:00Z"); // the first check ever is a full one
            await WriteAsync(organization, 2);
            await AtAsync("2028-01-06T00:29:00Z"); // 02:29
            (await RunsAsync()).Should().Be("Passed t 1 3 3");
            await AtAsync("2028-01-06T00:31:00Z"); // 02:31
            await AtAsync("2028-01-06T20:00:00Z"); // not twice in one day
            (await RunsAsync()).Should().Be("Passed t 1 3 3, Passed f 4 6 3", "two new entries and the one about the first check");
            await AtAsync("2028-01-09T00:31:00Z"); // Sunday, 02:31
            await AtAsync("2028-01-09T01:31:00Z"); // Sunday, 03:31
            (await RunsAsync()).Should().Be("Passed t 1 3 3, Passed f 4 6 3, Passed f 7 7 1, Passed t 1 8 8");
        }
        finally
        {
            pharmacy.Factory.Clock.Now = null;
        }

        (await pharmacy.ScalarAsync<string>("SELECT DISTINCT actor_type FROM platform.audit_logs WHERE organization_id = @o AND action = 'AUDIT.CHAIN_VERIFIED'", ("o", organization))).Should().Be("System");
    }

    [Theory] // US-10-03-AC5, TS-10-018, and the edge cases of the story
    [InlineData("UPDATE platform.audit_logs SET after_json = '{\"packPrice\": 1}' WHERE organization_id = @o AND chain_sequence = 4", "Failed HashMismatch 4 3")]
    [InlineData("UPDATE platform.audit_logs SET occurred_at = occurred_at + interval '1 microsecond' WHERE organization_id = @o AND chain_sequence = 4", "Failed HashMismatch 4 3")]
    [InlineData("UPDATE platform.audit_logs SET actor_user_id = gen_random_uuid() WHERE organization_id = @o AND chain_sequence = 1", "Failed HashMismatch 1 0")]
    [InlineData("DELETE FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence = 4", "Failed SequenceGap 4 3")]
    [InlineData("DELETE FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence >= 5", "Failed SequenceGap 5 4")]
    [InlineData("DELETE FROM platform.audit_logs WHERE organization_id = @o", "Failed SequenceGap 1 0")]
    [InlineData("INSERT INTO platform.audit_logs (id, organization_id, actor_user_id, action, entity_type, entity_id, correlation_id, chain_sequence, previous_hash, hash, sealed_at) SELECT gen_random_uuid(), @o, @o, 'A.B', 'X', @o, 'x', 7, hash, repeat('a', 64), now() FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence = 6", "Failed HashMismatch 7 6")]
    [InlineData("UPDATE platform.audit_logs SET hash = repeat('a', 64) WHERE organization_id = @o AND chain_sequence = 6", "Failed HashMismatch 6 5")]
    [InlineData("UPDATE platform.audit_chain_heads SET last_hash = repeat('a', 64) WHERE organization_id = @o", "Failed HeadMismatch 7 6")]
    [InlineData("DELETE FROM platform.audit_chain_heads WHERE organization_id = @o", "Failed HeadMismatch 1 6")]
    public async Task A_change_outside_the_application_is_found_with_its_first_entry(string change, string expected)
    {
        var organization = await ChainAsync(6);
        await TamperAsync(change, organization);

        (await CheckAsync(organization)).Should().Be(expected);
    }

    [Fact] // The same for somebody who calculates the hash of the changed entry again
    public async Task A_corrected_hash_breaks_the_link_to_the_next_entry()
    {
        var organization = await ChainAsync(6);
        var row = await pharmacy.ScalarAsync<string>("SELECT previous_hash FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence = 4", ("o", organization));
        await TamperAsync("UPDATE platform.audit_logs SET correlation_id = 'changed' WHERE organization_id = @o AND chain_sequence = 4", organization);
        await using (var connection = new NpgsqlConnection(pharmacy.ConnectionString))
        {
            await connection.OpenAsync();
            await using var read = new NpgsqlCommand("SELECT id, actor_user_id, entity_id, before_json::text, after_json::text, occurred_at FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence = 4", connection);
            read.Parameters.AddWithValue("o", organization);
            await using var r = await read.ExecuteReaderAsync();
            await r.ReadAsync();
            var hash = AuditChain.Hash(new SealedContent(r.GetGuid(0), organization, null, "CATALOG.PRICE_CHANGED", "User", r.GetGuid(1), "Medicine", r.GetGuid(2), r.GetString(3), r.GetString(4), "10.0.0.1/32", "Browser", "changed", r.GetDateTime(5)), 4, row);
            await TamperAsync($"UPDATE platform.audit_logs SET hash = '{hash}' WHERE organization_id = @o AND chain_sequence = 4", organization);
        }

        (await CheckAsync(organization)).Should().Be("Failed BrokenLink 5 4");
    }

    [Fact] // A quick check starts at the last good one; the full one still finds what was changed before it
    public async Task A_change_before_the_last_good_check_is_found_by_the_full_check()
    {
        var organization = await ChainAsync(6);
        (await CheckAsync(organization)).Should().Be("Passed 6");
        await SealAsync();
        (await CheckAsync(organization, full: false)).Should().StartWith("Passed");
        await TamperAsync("UPDATE platform.audit_logs SET correlation_id = 'changed' WHERE organization_id = @o AND chain_sequence = 2", organization);

        await SealAsync();
        (await CheckAsync(organization, full: false)).Should().StartWith("Passed");
        (await CheckAsync(organization)).Should().Be("Failed HashMismatch 2 1");
        await TamperAsync("UPDATE platform.audit_logs SET hash = repeat('b', 64) WHERE organization_id = @o AND chain_sequence = (SELECT max(to_sequence) FROM platform.audit_chain_verifications WHERE organization_id = @o AND result = 'Passed')", organization);
        (await CheckAsync(organization, full: false)).Should().StartWith("Failed BrokenLink");
    }

    [Fact] // Somebody with full rights deletes the newest entries and the end of the chain, or writes the whole chain again
    public async Task What_the_last_good_check_saw_must_still_be_there()
    {
        var organization = await ChainAsync(6);
        (await CheckAsync(organization)).Should().Be("Passed 6");
        await TamperAsync("DELETE FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence > 3; DELETE FROM platform.audit_logs WHERE organization_id = @o AND sealed_at IS NULL; DELETE FROM platform.audit_chain_heads WHERE organization_id = @o; INSERT INTO platform.audit_chain_heads SELECT organization_id, chain_sequence, hash, now() FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence = 3", organization);
        (await CheckAsync(organization)).Should().Be("Failed SequenceGap 4 3");

        await TamperAsync("UPDATE platform.audit_logs SET correlation_id = 'changed', chain_sequence = NULL, previous_hash = NULL, hash = NULL, sealed_at = NULL WHERE organization_id = @o; DELETE FROM platform.audit_chain_heads WHERE organization_id = @o", organization);
        await WriteAsync(organization, 5);
        await SealAsync();
        (await CheckAsync(organization)).Should().StartWith("Failed BrokenLink 6");
    }

    [Fact] // US-10-03-AC5: who is told
    public async Task Every_active_owner_is_told_about_a_failed_check()
    {
        var second = await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);
        var gone = await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", gone.Id));
        await SealAsync();
        await TamperAsync("INSERT INTO platform.audit_logs (id, organization_id, actor_user_id, action, entity_type, entity_id, correlation_id, chain_sequence, previous_hash, hash, sealed_at) SELECT gen_random_uuid(), @o, @o, 'A.B', 'X', @o, 'forged', last_sequence + 1, last_hash, repeat('a', 64), now() FROM platform.audit_chain_heads WHERE organization_id = @o", pharmacy.OrganizationId);
        try
        {
            var asked = await pharmacy.Owner.PostAsync(Verifications, new { full = true });
            await VerifyAsync();

            var failed = await pharmacy.Owner.GetAsync($"{Verifications}/{asked.Id}");
            (failed["result"].GetString(), failed["failureReason"].GetString()).Should().Be(("Failed", "HashMismatch"));
            (await pharmacy.AuditCountAsync("AUDIT.CHAIN_VERIFICATION_FAILED", asked.Id)).Should().Be(1);
            (await pharmacy.ScalarAsync<Guid[]>("""
                SELECT array_agg(r.user_id) FROM platform.notifications n JOIN platform.notification_recipients r ON r.notification_id = n.id WHERE n.type = 'AUDIT_CHAIN_INTEGRITY_FAILURE' AND n.entity_id = @v
                """, ("v", asked.Id))).Should().BeEquivalentTo([pharmacy.OwnerId, second.Id]);
            (await second.GetAsync("/api/v1/notifications"))["items"][0].GetProperty("severity").GetString().Should().Be("Critical");
        }
        finally
        {
            await TamperAsync("DELETE FROM platform.audit_logs WHERE organization_id = @o AND correlation_id = 'forged'", pharmacy.OrganizationId);
        }
    }

    [Fact] // US-10-03-AC6, TS-10-019: the sealing job does not run here
    public async Task Entries_that_wait_too_long_for_their_seal_are_a_failure()
    {
        var organization = await ChainAsync(2);
        await WriteAsync(organization, 1, TimeSpan.FromMinutes(14));
        (await CheckAsync(organization)).Should().Be("Passed 2");
        await WriteAsync(organization, 1, TimeSpan.FromMinutes(16));

        (await CheckAsync(organization)).Should().Be("Failed UnsealedBacklog 2");
        await SealAsync();
        (await CheckAsync(organization)).Should().StartWith("Passed");
    }

    [Fact] // US-10-03-AC7, AC8, TS-10-020
    public async Task An_owner_asks_for_a_check_and_only_one_runs_at_a_time()
    {
        await SealAsync();
        await VerifyAsync();
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => pharmacy.Owner.PostAsync(Verifications)));

        var asked = answers.Should().ContainSingle(a => a.Status == 202).Subject;
        answers.Where(a => a.Status != 202).Should().OnlyContain(a => a.Status == 409 && a.Code == "AUDIT.VERIFICATION_ALREADY_RUNNING");
        asked["result"].GetString().Should().Be("Running");
        await VerifyAsync();

        var done = await pharmacy.Owner.GetAsync($"{Verifications}/{asked.Id}");
        (done["result"].GetString(), done["trigger"].GetString(), done["requestedBy"].GetGuid()).Should().Be(("Passed", "OnDemand", pharmacy.OwnerId));
        (await pharmacy.ScalarAsync<Guid>("SELECT actor_user_id FROM platform.audit_logs WHERE action = 'AUDIT.CHAIN_VERIFIED' AND entity_id = @v", ("v", asked.Id))).Should().Be(pharmacy.OwnerId);
        (await pharmacy.Owner.GetAsync(Verifications))["items"][0].GetProperty("id").GetGuid().Should().Be(asked.Id);
        (await pharmacy.Owner.GetAsync("/api/v1/audit/chain"))["lastHash"].GetString().Should().HaveLength(64);

        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        (await manager.PostAsync(Verifications)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await manager.GetAsync($"{Verifications}/{asked.Id}")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        var foreign = await ChainAsync(1);
        await VerifyAsync();
        var theirs = await pharmacy.ScalarAsync<Guid>("SELECT id FROM platform.audit_chain_verifications WHERE organization_id = @o", ("o", foreign));
        (await pharmacy.Owner.GetAsync($"{Verifications}/{theirs}")).Code.Should().Be("COMMON.NOT_FOUND");
    }

    [Fact] // FR-10-012: the seal of one entry
    public async Task An_entry_shows_how_far_its_protection_is()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.Owner.PostAsync($"/api/v1/users/{user.Id}/deactivate", new { reason = "Left the pharmacy" });
        var url = $"/api/v1/audit/logs/{await pharmacy.ScalarAsync<Guid>("SELECT id FROM platform.audit_logs WHERE action = 'IDENTITY.USER_DEACTIVATED' AND entity_id = @u", ("u", user.Id))}";
        async Task<string?> StatusAsync() => (await pharmacy.Owner.GetAsync(url))["sealStatus"].GetString();

        (await StatusAsync()).Should().Be("Unsealed");
        await SealAsync();
        (await StatusAsync()).Should().Be("Sealed");
        await pharmacy.Owner.PostAsync(Verifications, new { full = true });
        await VerifyAsync();
        (await StatusAsync()).Should().Be("Verified");
    }

    [Fact] // SPEC-10 §8.5: the same content always gives the same hash, however PostgreSQL or .NET order and write it
    public void The_canonical_form_does_not_depend_on_the_order_of_the_fields()
    {
        SealedContent Entry(string after) => new(Guid.Empty, Guid.Empty, null, "A.B", "System", null, "X", Guid.Empty, null, after, null, null, "c", new DateTime(2026, 12, 28, 1, 2, 3, DateTimeKind.Utc).AddTicks(1_234_560));

        AuditChain.Canonical(Entry("""{ "b": [1.50, true, null], "a": { "y": "\u0633\n", "x": "<&'>" } }"""), 7).Should().Be(
            """{"actorType":"System","actorUserId":null,"after":{"a":{"x":"<&'>","y":"س\u000a"},"b":[1.50,true,null]},"before":null,"branchId":null,"chainKey":"00000000-0000-0000-0000-000000000000","chainSequence":7,"correlationId":"c","entityId":"00000000-0000-0000-0000-000000000000","entityType":"X","eventCode":"A.B","id":"00000000-0000-0000-0000-000000000000","ipAddress":null,"occurredAt":"2026-12-28T01:02:03.123456Z","organizationId":"00000000-0000-0000-0000-000000000000","userAgent":null}""");
        AuditChain.Hash(Entry("""{"b":1,"a":2}"""), 1, AuditChain.Genesis).Should().Be(AuditChain.Hash(Entry("""{"a":2, "b":1}"""), 1, AuditChain.Genesis));
    }
}
