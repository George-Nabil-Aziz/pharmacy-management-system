using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Tests;

/// <summary>Who may give which role (BR-01-009, BR-01-010 and the owner decisions of 2026-12-24).</summary>
public sealed class RoleGrantTests
{
    private static bool CanGrant(string actor, string role)
        => SystemRoles.CanGrant(new HashSet<string> { actor }, SystemRoles.PermissionsOf(actor), role, SystemRoles.PermissionsOf(role));

    [Fact]
    public void An_owner_gives_every_role_and_a_manager_every_role_except_owner()
    {
        SystemRoles.All.Should().OnlyContain(r => CanGrant(SystemRoles.Owner, r.Code));
        SystemRoles.All.Where(r => CanGrant(SystemRoles.Manager, r.Code)).Select(r => r.Code).Should().BeEquivalentTo(SystemRoles.All.Select(r => r.Code).Except([SystemRoles.Owner]));
    }

    [Theory]
    [InlineData(SystemRoles.Cashier)]
    [InlineData(SystemRoles.Inventory)]
    [InlineData(SystemRoles.Accountant)]
    public void Others_cannot_appoint_a_pharmacist_or_an_owner(string actor)
    {
        CanGrant(actor, SystemRoles.Pharmacist).Should().BeFalse();
        CanGrant(actor, SystemRoles.Owner).Should().BeFalse();
    }

    [Fact]
    public void Appointing_pharmacists_does_not_let_a_manager_dispense()
        => SystemRoles.PermissionsOf(SystemRoles.Manager).Should().NotContain(["prescriptions.dispense", "prescriptions.controlled.dispense"]);

    [Fact]
    public void A_cashier_registers_prescriptions_but_does_not_verify_cancel_or_dispense_them()
        => SystemRoles.PermissionsOf(SystemRoles.Cashier).Where(p => p.StartsWith("prescriptions.", StringComparison.Ordinal))
            .Should().BeEquivalentTo("prescriptions.prescriptions.read", "prescriptions.prescriptions.create");

    [Fact]
    public void Pharmacists_and_inventory_keepers_edit_medicines_and_only_pharmacists_classify_them()
    {
        foreach (var role in new[] { SystemRoles.Pharmacist, SystemRoles.Inventory })
        {
            SystemRoles.PermissionsOf(role).Should().Contain(["catalog.medicines.create", "catalog.medicines.update"]);
        }

        SystemRoles.PermissionsOf(SystemRoles.Pharmacist).Should().Contain("catalog.medicines.classify");
        SystemRoles.PermissionsOf(SystemRoles.Inventory).Should().NotContain("catalog.medicines.classify");
    }
}
