using FluentAssertions;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Makes the database fail in the middle of an operation, with a temporary trigger on one of the tables it writes. The
/// failure is real, wherever the statement is in the code, and the operation itself needs no test hook.
/// </summary>
internal static class Faults
{
    public const string Error = "RAISE EXCEPTION 'injected fault'";

    /// <summary>The connection dies, as when the server or the network goes down.</summary>
    public const string ConnectionLost = "PERFORM pg_terminate_backend(pg_backend_pid()); PERFORM pg_sleep(5)";

    /// <summary>The first <paramref name="times"/> attempts end in a deadlock. A sequence counts them, because a rollback does not undo it.</summary>
    public static string Deadlock(int times) => $"IF nextval('public.test_fault_count') <= {times} THEN RAISE EXCEPTION 'injected deadlock' USING ERRCODE = 'deadlock_detected'; END IF";

    /// <summary>Runs the action while every write to the table fails. <paramref name="atCommit"/>: the failure comes with the commit, after all writes.</summary>
    public static async Task DuringAsync(this TestPharmacy pharmacy, string table, string fault, Func<Task> action, bool atCommit = false)
    {
        await pharmacy.ExecuteAsync($"""
            CREATE SEQUENCE public.test_fault_count;
            CREATE FUNCTION public.test_fault() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN {fault}; RETURN NULL; END; $$;
            CREATE CONSTRAINT TRIGGER test_fault AFTER INSERT OR UPDATE ON {table} DEFERRABLE INITIALLY {(atCommit ? "DEFERRED" : "IMMEDIATE")} FOR EACH ROW EXECUTE FUNCTION public.test_fault();
            """);
        try
        {
            await action();
        }
        finally
        {
            await pharmacy.ExecuteAsync("DROP FUNCTION public.test_fault() CASCADE; DROP SEQUENCE public.test_fault_count");
        }
    }

    /// <summary>
    /// CS-10: makes the operation fail once at every table it writes and once at the commit. Each time it must report the
    /// failure and leave stock, documents, numbers, audit log and idempotency records exactly as they were.
    /// </summary>
    /// <param name="operation">Must throw when it fails.</param>
    public static async Task AssertNoTraceAsync(this TestPharmacy pharmacy, IReadOnlyList<string> tables, Func<Task> operation)
    {
        var before = await SnapshotAsync(pharmacy);
        foreach (var (table, atCommit) in tables.Select(t => (t, false)).Append((tables[^1], true)))
        {
            await pharmacy.DuringAsync(table, Error, () => FluentActions.Awaiting(operation).Should().ThrowAsync<Exception>($"writing {table} failed"), atCommit);
            (await SnapshotAsync(pharmacy)).Should().BeEquivalentTo(before, $"a failure at {table} rolls everything back");
        }
    }

    public static async Task<Dictionary<string, string>> SnapshotAsync(this TestPharmacy pharmacy)
    {
        await using var s = await new Db(pharmacy.ConnectionString).OpenAsync();
        var tables = await s.QueryAsync("""
            SELECT schemaname || '.' || tablename FROM pg_tables
            WHERE schemaname IN ('inventory', 'catalog', 'sales', 'prescriptions', 'procurement') OR (schemaname, tablename) IN (('patients', 'allergy_alert_acknowledgements'), ('identity', 'manager_overrides'), ('org', 'document_sequences'), ('platform', 'audit_logs'), ('platform', 'idempotency_records'))
            """, r => r.GetString(0));
        var content = new Dictionary<string, string>();
        foreach (var table in tables)
        {
            content[table] = (await s.ScalarAsync<string>($"SELECT count(*) || ' ' || COALESCE(md5(string_agg(t::text, '|' ORDER BY t::text)), '') FROM {table} t"))!;
        }

        return content;
    }
}
