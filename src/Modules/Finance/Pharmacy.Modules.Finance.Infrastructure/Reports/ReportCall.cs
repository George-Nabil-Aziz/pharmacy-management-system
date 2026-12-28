using System.Globalization;
using Pharmacy.BuildingBlocks.Application;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>What happens with a report.</summary>
public enum ReportMode
{
    /// <summary>Shown or downloaded at once (FR-09-004, FR-09-040).</summary>
    Interactive,

    /// <summary>Only its parameters are checked, before a file of it is queued.</summary>
    Check,

    /// <summary>Written by the job, with the larger limits of VR-09-004 and VR-09-011.</summary>
    Background,
}

/// <summary>
/// Who asks for a report, and with which parameters: those of the address, or those stored with a background file, so that both have
/// the same rows (BR-09-015). A wrong value is collected in <see cref="Errors"/> under the name of its parameter.
/// </summary>
/// <param name="branchId">Null for all branches of the user together.</param>
public sealed class ReportCall(Actor actor, Guid? branchId, IReadOnlyDictionary<string, string> parameters, ReportMode mode)
{
    public Actor Actor { get; } = actor;

    public Guid? BranchId { get; } = branchId;

    public ReportMode Mode { get; } = mode;

    public List<(string Field, string Code)> Errors { get; } = [];

    /// <summary>Null when it is missing or empty.</summary>
    public string? Text(string name) => parameters.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

    public DateOnly? Date(string name)
    {
        if (Text(name) is not { } text)
        {
            return null;
        }

        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        Errors.Add((name, ReportErrors.InvalidDateRange));
        return null;
    }

    /// <param name="code">When it is not a whole number or outside of the limits.</param>
    public int? Number(string name, string code, int min = int.MinValue, int max = int.MaxValue)
    {
        if (Text(name) is not { } text)
        {
            return null;
        }

        if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max)
        {
            return number;
        }

        Errors.Add((name, code));
        return null;
    }

    public Guid? Id(string name)
    {
        if (Text(name) is not { } text)
        {
            return null;
        }

        if (Guid.TryParse(text, out var id))
        {
            return id;
        }

        Errors.Add((name, "COMMON.VALUE_INVALID"));
        return null;
    }

    public bool Flag(string name)
    {
        if (Text(name) is not { } text)
        {
            return false;
        }

        if (bool.TryParse(text, out var flag))
        {
            return flag;
        }

        Errors.Add((name, "COMMON.VALUE_INVALID"));
        return false;
    }

    /// <summary>One of the names; the first when it is missing or wrong.</summary>
    public string Choice(string name, IEnumerable<string> allowed, string code = "COMMON.VALUE_INVALID")
    {
        var first = allowed.First();
        if (Text(name) is not { } text)
        {
            return first;
        }

        if (allowed.Contains(text))
        {
            return text;
        }

        Errors.Add((name, code));
        return first;
    }
}
