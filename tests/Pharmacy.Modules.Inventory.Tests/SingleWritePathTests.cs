using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace Pharmacy.Modules.Inventory.Tests;

public partial class SingleWritePathTests
{
    [GeneratedRegex(@"(INSERT\s+INTO|UPDATE|DELETE\s+FROM)\s+inventory\.(batch_balances|stock_movements)", RegexOptions.IgnoreCase)]
    private static partial Regex Write();

    [Fact] // ADR-003, AT-12
    public void Only_the_ledger_writes_balances_and_movements()
    {
        var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src"));
        var writers = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".sql", StringComparison.Ordinal))
            .Where(f => Write().IsMatch(File.ReadAllText(f))).Select(Path.GetFileName);

        writers.Should().Equal("StockLedger.cs");
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
