using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.Import;

/// <summary>What the user chose for an import (SPEC-03 §10).</summary>
internal sealed record ImportOptions(bool DryRun, string MatchBy, string Mode, bool CreateMissingReferenceData, bool ConfirmLargePriceChanges, bool ConfirmDuplicates)
{
    public const string Barcode = "Barcode";
    public const string AllOrNothing = "AllOrNothing";

    private static readonly string[] Keys = [Barcode, "Code"];
    private static readonly string[] Modes = [AllOrNothing, "SkipInvalid"];

    /// <summary>The fields of the form beside the file. Without <c>dryRun</c> nothing is changed.</summary>
    public static Result<ImportOptions> From(IFormCollection form)
    {
        var errors = new FieldErrors();
        bool Yes(string name, bool standard)
        {
            var text = form[name].ToString();
            var value = text.Length == 0 ? standard : ImportCell.YesNo(text);
            errors.AddIf(value is null, name, "COMMON.INVALID_ENUM");
            return value ?? standard;
        }

        string OneOf(string name, string[] values)
        {
            var text = form[name].ToString();
            var value = text.Length == 0 ? values[0] : ImportCell.OneOf(text, values);
            errors.AddIf(value is null, name, "COMMON.INVALID_ENUM");
            return value ?? values[0];
        }

        var options = new ImportOptions(Yes("dryRun", true), OneOf("matchBy", Keys), OneOf("mode", Modes), Yes("createMissingReferenceData", false), Yes("confirmLargePriceChanges", false), Yes("confirmDuplicates", false));
        return errors.ToError() is { } invalid ? Result<ImportOptions>.Failure(invalid) : Result<ImportOptions>.Success(options);
    }
}
