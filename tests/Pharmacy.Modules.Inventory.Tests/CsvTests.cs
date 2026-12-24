using FluentAssertions;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Tests;

public class CsvTests
{
    [Fact] // SPEC-04 §17, US-04-08 edge case
    public void Fields_are_quoted_when_needed_and_never_run_as_a_formula()
        => Csv.Line("a,b", "say \"x\"", "=1+1", "-3", "@x", -3, 12.5m, null, new DateOnly(2026, 11, 9), "بنادول")
            .Should().Be("\"a,b\",\"say \"\"x\"\"\",'=1+1,'-3,'@x,-3,12.5,,2026-11-09,بنادول\r\n");
}
