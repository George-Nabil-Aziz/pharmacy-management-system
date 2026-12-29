using System.Runtime.CompilerServices;
using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Uploaded files are not in the database, so scripts/server/backup.ps1 has to know every table that names one. These tests fail when
/// a new table is forgotten there: its files would be in no backup, and nobody would notice before a restore.
/// </summary>
public sealed class BackupCoverageTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    /// <summary>Files that are made again on request and live for hours or days.</summary>
    private const string NotInBackup = "platform.file_exports";

    private static string Root => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", ".."));

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static string BackupScript => File.ReadAllText(Path.Combine(Root, "scripts", "server", "backup.ps1"));

    [Fact] // BRQ-14
    public async Task Every_table_that_names_a_stored_file_is_in_the_backup()
    {
        var tables = (await pharmacy.ScalarAsync<string[]>("""
            SELECT array_agg(DISTINCT table_schema || '.' || table_name) FROM information_schema.columns
            WHERE data_type = 'uuid' AND column_name ~ '(file|storage|blob|image|document_object)' AND table_schema NOT IN ('pg_catalog', 'information_schema')
            """)).Except([NotInBackup]).ToList();

        tables.Should().Contain("prescriptions.prescription_attachments").And.Contain("finance.expense_attachments");
        tables.Where(t => !BackupScript.Contains($"FROM {t} ", StringComparison.Ordinal)).Should().BeEmpty("backup.ps1 must copy their files");
    }

    [Fact] // BRQ-14: the same from the other side, for a column with a name that says nothing
    public void Every_module_that_stores_files_is_in_the_backup()
    {
        var modules = Directory.EnumerateFiles(Path.Combine(Root, "src", "Modules"), "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("IFileStorage", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(Path.Combine(Root, "src", "Modules"), f).Split(Path.DirectorySeparatorChar)[0]).Distinct().ToList();

        modules.Should().Contain("Prescriptions").And.Contain("Finance");
        modules.Where(m => !BackupScript.Contains($"FROM {m.ToLowerInvariant()}.", StringComparison.Ordinal)).Should().BeEmpty("backup.ps1 must copy the files of the module");
    }
}
