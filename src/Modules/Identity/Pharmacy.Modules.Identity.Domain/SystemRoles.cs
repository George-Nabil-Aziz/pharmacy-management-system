using System.Collections.ObjectModel;

namespace Pharmacy.Modules.Identity.Domain;

/// <summary>A seeded, read-only system role (BR-01-012).</summary>
public sealed record SystemRoleDefinition(string Code, string NameEn, string NameAr);

/// <summary>
/// The six system roles seeded for every organization and their default permissions (SPEC-01 §5.3, US-01-08).
/// OWNER holds every organization permission of the catalog, so permissions added later reach it automatically;
/// platform-only permissions (<see cref="PermissionDefinition.IsPlatformOnly"/>) are never granted to any role.
/// </summary>
public static class SystemRoles
{
    public const string Owner = "OWNER";
    public const string Manager = "MANAGER";
    public const string Pharmacist = "PHARMACIST";
    public const string Cashier = "CASHIER";
    public const string Inventory = "INVENTORY";
    public const string Accountant = "ACCOUNTANT";

    public static IReadOnlyList<SystemRoleDefinition> All { get; } =
    [
        new(Owner, "Owner", "المالك"),
        new(Manager, "Manager", "المدير"),
        new(Pharmacist, "Pharmacist", "الصيدلي"),
        new(Cashier, "Cashier", "الكاشير"),
        new(Inventory, "Inventory keeper", "أمين المخزن"),
        new(Accountant, "Accountant", "المحاسب"),
    ];

    private static readonly Dictionary<string, IReadOnlySet<string>> Grants = new(StringComparer.Ordinal)
    {
        [Owner] = Set(PermissionCatalog.OrganizationPermissions.Select(p => p.Code)),

        [Manager] = Set(
        [
            "identity.users.read", "identity.users.create", "identity.users.update", "identity.users.deactivate",
            "identity.users.reset-password", "identity.roles.read", "identity.sessions.read", "identity.sessions.revoke",
            "org.organization.read", "org.branches.read", "org.branch-assignments.manage",
            "catalog.medicines.read", "catalog.medicines.create", "catalog.medicines.update", "catalog.medicines.deactivate",
            "catalog.medicines.export", "catalog.prices.update", "catalog.costs.read", "catalog.reference-data.manage",
            .. AllOfModule("inventory"),
            .. AllOfModule("procurement"),
            .. AllOfModule("sales"),
            "patients.profiles.read", "patients.profiles.manage", "patients.medical.read",
            "prescriptions.prescriptions.read",
            "finance.expenses.manage", "finance.expenses.approve", "finance.cash.manage",
            "reports.sales.read", "reports.inventory.read", "reports.finance.read", "reports.export",
            "notifications.read", "notifications.rules.manage",
            "audit.logs.read",
            "settings.branch.manage",
        ]),

        [Pharmacist] = Set(
        [
            "catalog.medicines.read", "catalog.medicines.create", "catalog.medicines.update", "catalog.medicines.classify",
            "catalog.reference-data.manage",
            "inventory.stock.read", "inventory.batches.read", "inventory.batches.override-fefo", "inventory.batches.quarantine", "inventory.movements.read",
            "sales.pos.sell", "sales.sales.read", "sales.discounts.apply", "sales.returns.create", "sales.returns.inspect",
            "sales.cash-sessions.open-close",
            "patients.profiles.read", "patients.profiles.manage", "patients.medical.read", "patients.medical.manage",
            "patients.allergy-alerts.acknowledge",
            "prescriptions.prescriptions.read", "prescriptions.prescriptions.create", "prescriptions.prescriptions.verify",
            "prescriptions.prescriptions.cancel", "prescriptions.dispense", "prescriptions.controlled.dispense",
            "prescriptions.prescribers.manage", "prescriptions.controlled-register.read",
            "reports.inventory.read", "notifications.read", // also shows what stock cost (owner decision of 2026-12-25)
        ]),

        [Cashier] = Set(
        [
            "catalog.medicines.read", "inventory.stock.read", "sales.pos.sell", "sales.sales.read", "sales.discounts.apply",
            "sales.returns.create", "sales.cash-sessions.open-close", "patients.profiles.read", "patients.profiles.manage",
            "prescriptions.prescriptions.read", "prescriptions.prescriptions.create", // registers; a pharmacist verifies
            "notifications.read",
        ]),

        [Inventory] = Set(
        [
            "catalog.medicines.read", "catalog.medicines.create", "catalog.medicines.update", "catalog.costs.read",
            "inventory.stock.read", "inventory.batches.read", "inventory.batches.update-metadata",
            "inventory.movements.read", "inventory.adjustments.create", "inventory.write-offs.create", "inventory.stocktakes.manage",
            "inventory.reorder-settings.manage",
            "inventory.transfers.create", "inventory.transfers.dispatch", "inventory.transfers.receive",
            "procurement.suppliers.read", "procurement.purchase-orders.read", "procurement.purchase-orders.create",
            "procurement.receipts.read", "procurement.receipts.create", "procurement.receipts.post", "procurement.supplier-returns.read", "procurement.supplier-returns.create",
            "reports.inventory.read", "notifications.read",
        ]),

        [Accountant] = Set(
        [
            "catalog.medicines.read", "catalog.costs.read", "inventory.stock.read", "inventory.batches.read", "inventory.movements.read",
            "procurement.suppliers.read", "procurement.supplier-ledger.read", "procurement.supplier-ledger.manage", "procurement.receipts.read",
            "procurement.purchase-orders.read", "procurement.supplier-returns.read", "procurement.supplier-invoices.read", "procurement.supplier-invoices.manage", "procurement.supplier-payments.create",
            "sales.sales.read", "sales.sales.read-cost", "finance.expenses.manage", "finance.expenses.approve", "finance.cash.manage", "reports.sales.read", "reports.inventory.read",
            "reports.finance.read", "reports.export", "notifications.read", "audit.logs.read",
        ]),
    };

    /// <summary>Default permission codes of a system role.</summary>
    /// <exception cref="ArgumentException">The code is not one of the six system roles.</exception>
    public static IReadOnlySet<string> PermissionsOf(string roleCode)
    {
        ArgumentNullException.ThrowIfNull(roleCode);

        return Grants.TryGetValue(roleCode, out var permissions)
            ? permissions
            : throw new ArgumentException($"'{roleCode}' is not a system role.", nameof(roleCode));
    }

    /// <summary>
    /// Whether someone with these roles and permissions may give the role to a user: only what they hold themselves
    /// (BR-01-009), except that a manager may appoint every role but the owner although a pharmacist and a cashier may do things
    /// with prescriptions that the manager may not (owner decision of 2026-12-24).
    /// </summary>
    public static bool CanGrant(IReadOnlySet<string> actorRoles, IReadOnlySet<string> actorPermissions, string? roleCode, IReadOnlySet<string> rolePermissions)
    {
        ArgumentNullException.ThrowIfNull(actorRoles);
        ArgumentNullException.ThrowIfNull(rolePermissions);
        return roleCode == Owner ? actorRoles.Contains(Owner)
            : rolePermissions.IsSubsetOf(actorPermissions) || (roleCode is Pharmacist or Cashier && actorRoles.Contains(Manager));
    }

    private static IEnumerable<string> AllOfModule(string module)
        => PermissionCatalog.OrganizationPermissions.Where(p => p.Module == module).Select(p => p.Code);

    private static ReadOnlySet<string> Set(IEnumerable<string> codes) => new(new HashSet<string>(codes, StringComparer.Ordinal));
}
