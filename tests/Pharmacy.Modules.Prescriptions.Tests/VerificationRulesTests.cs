using FluentAssertions;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Tests;

public class VerificationRulesTests
{
    [Theory] // US-08-08-AC2, TS-08-040
    [InlineData(true, true, true, true, "")]
    [InlineData(false, true, true, true, "prescriberAndDateLegible")]
    [InlineData(true, false, true, true, "patientIdentityMatches")]
    [InlineData(true, true, false, true, "attachmentMatchesItems")]
    [InlineData(true, true, false, false, "")] // nothing to compare without an attachment
    [InlineData(false, false, false, true, "prescriberAndDateLegible,patientIdentityMatches,attachmentMatchesItems")]
    public void The_checklist_names_what_is_missing(bool legible, bool identity, bool attachment, bool hasAttachment, string missing)
        => string.Join(',', new VerificationChecklist(legible, identity, attachment).Missing(hasAttachment)).Should().Be(missing);

    [Theory] // FR-08-016, FR-08-020, BR-08-002
    [InlineData("OTC", true, false, false)]
    [InlineData("PrescriptionOnly", true, true, false)]
    [InlineData("PrescriptionOnly", false, false, false)]
    [InlineData("Controlled", false, true, true)]
    public void The_class_of_a_medicine_decides_what_the_prescription_needs(string prescriptionClass, bool enforced, bool patient, bool attachment)
    {
        ItemRequirements.NeedsPatient(["OTC", prescriptionClass], enforced).Should().Be(patient);
        ItemRequirements.NeedsAttachment(["OTC", prescriptionClass], requiredForAll: false).Should().Be(attachment);
        ItemRequirements.NeedsAttachment([prescriptionClass], requiredForAll: true).Should().BeTrue();
    }

    [Theory] // US-08-10-AC3, US-08-11-AC1, BR-08-022, TS-08-055
    [InlineData("Draft", true)]
    [InlineData("PendingVerification", true)]
    [InlineData("Verified", true)]
    [InlineData("PartiallyDispensed", true)]
    [InlineData("FullyDispensed", false)]
    [InlineData("Cancelled", false)]
    [InlineData("Expired", false)]
    public void Only_an_open_prescription_is_cancelled_or_expires(string status, bool open) => PrescriptionStatus.IsOpen(status).Should().Be(open);
}
