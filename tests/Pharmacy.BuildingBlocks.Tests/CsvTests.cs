using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Tests;

public class CsvTests
{
    private static string Read(string text) => string.Join('/', Csv.Parse(text)!.Select(line => string.Join('|', line)));

    [Fact] // US-04-10: files as Excel writes them
    public void Lines_are_split_into_fields()
    {
        Read("a,b\r\n1,\"x, \"\"y\"\"\"\r\n").Should().Be("a|b/1|x, \"y\"");
        Read("a,b\n\n,\n1,").Should().Be("a|b/1|", "empty lines do not count");
        Read("a;b\n1,5;2").Should().Be("a|b/1,5|2", "Excel writes semicolons when the comma is the decimal separator");
        Read("a\n\"two\nlines\"").Should().Be("a/two\nlines");
        Csv.Parse("a\n\"never closed").Should().BeNull();
    }

    [Fact] // US-03-14-AC2: a file with millions of tiny rows does not fill the memory
    public void Reading_stops_one_row_after_the_limit()
    {
        Csv.ParseRows("a\n1\n2\n3\n4\n\"", 2)!.Select(r => r.Fields[0]).Should().Equal("a", "1", "2");
        Csv.ParseRows("a\n1", 2).Should().HaveCount(2);
    }

    [Fact] // SPEC-04 §17, US-04-08 edge case
    public void Fields_are_quoted_when_needed_and_never_run_as_a_formula()
        => Csv.Line("a,b", "say \"x\"", "=1+1", "-3", "@x", -3, 12.5m, null, new DateOnly(2026, 11, 9), "بنادول")
            .Should().Be("\"a,b\",\"say \"\"x\"\"\",'=1+1,'-3,'@x,-3,12.5,,2026-11-09,بنادول\r\n");
}
