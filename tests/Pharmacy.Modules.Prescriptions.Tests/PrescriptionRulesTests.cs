using FluentAssertions;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Tests;

public class PrescriptionRulesTests
{
    private static readonly DateOnly Today = new(2026, 11, 9);

    [Theory] // US-08-03-AC1, AC3, BR-08-003, TS-08-012
    [InlineData(-4, false)]
    [InlineData(-30, false)] // valid through the last day
    [InlineData(-31, true)]
    public void A_prescription_is_valid_through_its_last_day(int age, bool expired)
        => Validity.IsExpired(Validity.ExpiresOn(Today.AddDays(age), 30), Today).Should().Be(expired);

    [Fact] // US-08-03-AC1
    public void The_last_day_is_the_prescription_date_plus_the_validity()
        => Validity.ExpiresOn(new DateOnly(2026, 11, 5), 30).Should().Be(new DateOnly(2026, 12, 5));

    [Theory] // US-08-04-AC1, TS-08-016
    [InlineData(2, "Pack", 20, 40)]
    [InlineData(15, "BaseUnit", 20, 15)]
    [InlineData(9999, "Pack", 10000, 99_990_000)] // the largest possible values fit
    public void Quantities_are_counted_in_base_units(int quantity, string unit, int packSize, int expected)
        => ItemQuantity.ToBaseUnits(quantity, unit, packSize).Should().Be(expected);

    [Theory] // VR-08-016, TS-08-019
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(9999, true)]
    [InlineData(10000, false)]
    public void Quantity_limits(int? quantity, bool valid) => ItemQuantity.IsValid(quantity).Should().Be(valid);

    [Theory] // FR-08-007, BR-08-011
    [InlineData("Draft", true, false)]
    [InlineData("PendingVerification", true, false)]
    [InlineData("Verified", true, false)]
    [InlineData("PartiallyDispensed", false, true)]
    [InlineData("FullyDispensed", false, true)]
    [InlineData("Cancelled", false, false)]
    [InlineData("Expired", false, false)]
    public void Only_an_open_prescription_without_dispensing_can_be_edited(string status, bool editable, bool dispensed)
    {
        PrescriptionStatus.CanEdit(status).Should().Be(editable);
        PrescriptionStatus.IsDispensed(status).Should().Be(dispensed);
    }
}
