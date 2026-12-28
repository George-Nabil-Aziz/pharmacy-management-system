using System.Text;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Infrastructure.Exports;

/// <summary>
/// Writes a CSV file line by line, with a byte order mark so that Excel reads Arabic. Texts that a spreadsheet would run are made
/// harmless (<see cref="Csv.Line"/>). Dispose it before the export ends; the stream below stays open.
/// </summary>
public sealed class CsvLines(Stream output) : IAsyncDisposable
{
    private readonly StreamWriter _writer = new(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 64 * 1024, leaveOpen: true);

    public Task WriteAsync(params IReadOnlyList<object?> fields) => _writer.WriteAsync(Csv.Line(fields));

    public ValueTask DisposeAsync() => _writer.DisposeAsync();
}
