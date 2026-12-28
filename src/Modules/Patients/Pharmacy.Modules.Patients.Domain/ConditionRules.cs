namespace Pharmacy.Modules.Patients.Domain;

/// <summary>What can be written about a chronic condition (VR-07-019). Name and code are free text: no list of diseases is checked.</summary>
public static class ConditionRules
{
    private const int OldestAge = 130;

    /// <summary>A code system says what a code means, so it needs one.</summary>
    public static bool IsCode(string? code, string? codeSystem) => code is null ? codeSystem is null : code.Length <= 20 && codeSystem is not { Length: > 30 };

    /// <summary>Not in the future, and not before the birth of the patient when that is known.</summary>
    public static bool IsOnsetYear(int? year, int? birthYear, int currentYear) => year is null || (year <= currentYear && year >= (birthYear ?? currentYear - OldestAge));
}
