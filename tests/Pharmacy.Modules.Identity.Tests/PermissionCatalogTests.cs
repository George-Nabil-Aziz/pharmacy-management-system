using System.Text.RegularExpressions;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Tests;

public class PermissionCatalogTests
{
    private static string ConventionsPath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "docs", "DOCUMENTATION-CONVENTIONS.md")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return Path.Combine(dir ?? throw new InvalidOperationException("repository root not found"), "docs", "DOCUMENTATION-CONVENTIONS.md");
    }

    [Fact] // US-01-08-AC1: every permission of DOCUMENTATION-CONVENTIONS §5.2 is in the catalog
    public void Catalog_contains_every_permission_of_the_conventions()
    {
        var text = File.ReadAllText(ConventionsPath());
        var block = text.Split("### 5.2 Permission code format")[1].Split("### 5.3")[0];
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(block, @"(?m)^([a-z]+)\.([a-z-]+)\.([a-z|-]+)"))
        {
            foreach (var action in m.Groups[3].Value.Split('|'))
            {
                codes.Add($"{m.Groups[1].Value}.{m.Groups[2].Value}.{action}");
            }
        }

        foreach (Match m in Regex.Matches(block, @"\| `([a-z]+\.[a-z-]+\.[a-z-]+)` \|"))
        {
            codes.Add(m.Groups[1].Value);
        }

        codes.Should().NotBeEmpty();
        codes.Except(PermissionCatalog.All.Select(p => p.Code)).Should().BeEmpty();
    }

    [Fact]
    public void Every_permission_has_english_and_arabic_names()
        => PermissionCatalog.All.Should().OnlyContain(p => p.NameEn.Length > 0 && p.NameAr.Length > 0 && p.Module.Length > 0);

    [Fact]
    public void Codes_are_unique()
        => PermissionCatalog.All.Select(p => p.Code).Should().OnlyHaveUniqueItems();

    [Fact] // US-01-08-AC2: OWNER holds every organization permission; platform-only permissions belong to platform users only (conventions §5.2.1)
    public void Owner_holds_every_organization_permission()
        => SystemRoles.PermissionsOf("OWNER").Should().BeEquivalentTo(PermissionCatalog.All.Where(p => !p.IsPlatformOnly).Select(p => p.Code));

    [Fact] // DOCUMENTATION-CONVENTIONS §5.2.1, SPEC-01 FR-01-045: org.platform-organizations.* are never granted to an organization role
    public void Platform_permissions_are_marked_and_held_by_no_system_role()
    {
        PermissionCatalog.All.Where(p => p.IsPlatformOnly).Select(p => p.Code).Should().BeEquivalentTo(
        [
            "org.platform-organizations.read", "org.platform-organizations.provision", "org.platform-organizations.suspend",
        ]);

        foreach (var role in SystemRoles.All)
        {
            SystemRoles.PermissionsOf(role.Code).Should().NotContain(c => c.StartsWith("org.platform-organizations.", StringComparison.Ordinal), $"role {role.Code}");
        }
    }

    [Fact] // SPEC-01 §5.3
    public void Cashier_holds_exactly_the_specified_permissions()
        => SystemRoles.PermissionsOf("CASHIER").Should().BeEquivalentTo(
        [
            "catalog.medicines.read", "inventory.stock.read", "sales.pos.sell", "sales.sales.read", "sales.discounts.apply",
            "sales.returns.create", "sales.cash-sessions.open-close", "patients.profiles.read", "prescriptions.prescriptions.read", "prescriptions.prescriptions.create",
            "notifications.read",
        ]);

    [Fact] // SPEC-01 §5.3, SPEC-06 §5, SPEC-07 §5.2 (owner decision of 2026-12-24)
    public void Allergy_alerts_and_returned_items_are_for_the_specified_roles()
    {
        static IEnumerable<string> Holders(string permission)
            => SystemRoles.All.Select(r => r.Code).Where(r => SystemRoles.PermissionsOf(r).Contains(permission));

        Holders("patients.allergy-alerts.acknowledge").Should().BeEquivalentTo(["OWNER", "PHARMACIST"]);
        Holders("sales.returns.inspect").Should().BeEquivalentTo(["OWNER", "MANAGER", "PHARMACIST"]);
    }

    [Fact]
    public void Manager_holds_all_inventory_procurement_and_sales_permissions_but_not_organization_settings()
    {
        var manager = SystemRoles.PermissionsOf("MANAGER");

        manager.Should().Contain(PermissionCatalog.All.Where(p => p.Module is "inventory" or "procurement" or "sales").Select(p => p.Code));
        manager.Should().NotContain("settings.organization.manage");
        manager.Should().Contain("settings.branch.manage");
    }

    [Fact]
    public void Every_role_permission_exists_in_the_catalog()
    {
        var catalog = PermissionCatalog.All.Select(p => p.Code).ToHashSet();

        foreach (var role in SystemRoles.All)
        {
            SystemRoles.PermissionsOf(role.Code).Should().OnlyContain(c => catalog.Contains(c), $"role {role.Code}");
        }
    }

    [Fact]
    public void There_are_six_system_roles_with_arabic_names()
    {
        SystemRoles.All.Select(r => r.Code).Should().BeEquivalentTo(["OWNER", "MANAGER", "PHARMACIST", "CASHIER", "INVENTORY", "ACCOUNTANT"]);
        SystemRoles.All.Should().OnlyContain(r => r.NameAr.Length > 0 && r.NameEn.Length > 0);
    }
}
