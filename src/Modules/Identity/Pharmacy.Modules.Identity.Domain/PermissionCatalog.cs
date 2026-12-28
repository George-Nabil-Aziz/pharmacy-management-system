namespace Pharmacy.Modules.Identity.Domain;

/// <summary>One permission of the catalog (US-01-08). <see cref="Module"/> is the first part of the code.</summary>
/// <param name="IsPlatformOnly">
/// True for permissions that belong only to platform users (separate <c>PlatformUser</c> store and <c>platform</c>
/// token audience, SPEC-01 FR-01-045). They are never granted to an organization role, OWNER included
/// (DOCUMENTATION-CONVENTIONS §5.2.1).
/// </param>
public sealed record PermissionDefinition(string Code, string Module, string NameEn, string NameAr, bool IsPlatformOnly = false)
{
    public string DescriptionEn => PermissionDescriptions.All[Code].En;

    public string DescriptionAr => PermissionDescriptions.All[Code].Ar;

    /// <summary>True when a holder can approve the operation of somebody else at the POS with their own credentials (US-01-17, BR-07-011).</summary>
    public bool IsOverrideEligible => Code is "sales.discounts.override" or "sales.sales.void" or "sales.returns.approve" or "patients.allergy-alerts.acknowledge";
}

/// <summary>
/// The permission catalog: every code of DOCUMENTATION-CONVENTIONS §5.2 (canonical list) and §5.2.1 (permissions
/// added by the specifications), in the format <c>&lt;module&gt;.&lt;resource&gt;.&lt;action&gt;</c>, with English and Arabic names; the descriptions are in <see cref="PermissionDescriptions"/>.
/// A new permission is added here, to the descriptions and to the conventions document together.
/// </summary>
public static class PermissionCatalog
{
    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        // identity
        P("identity.users.read", "View users", "عرض المستخدمين"),
        P("identity.users.create", "Invite and create users", "دعوة وإنشاء المستخدمين"),
        P("identity.users.update", "Update users and assign roles", "تعديل المستخدمين وتعيين الأدوار"),
        P("identity.users.deactivate", "Deactivate and reactivate users", "إلغاء تفعيل المستخدمين وإعادة تفعيلهم"),
        P("identity.users.reset-password", "Reset user passwords", "إعادة تعيين كلمات مرور المستخدمين"),
        P("identity.roles.read", "View roles and permissions", "عرض الأدوار والصلاحيات"),
        P("identity.roles.manage", "Manage custom roles", "إدارة الأدوار المخصصة"),
        P("identity.sessions.read", "View user sessions", "عرض جلسات المستخدمين"),
        P("identity.sessions.revoke", "Revoke user sessions", "إنهاء جلسات المستخدمين"),

        // org
        P("org.organization.read", "View organization", "عرض بيانات المنشأة"),
        P("org.organization.update", "Update organization", "تعديل بيانات المنشأة"),
        P("org.branches.read", "View branches", "عرض الفروع"),
        P("org.branches.create", "Create branches", "إنشاء الفروع"),
        P("org.branches.update", "Update branches", "تعديل الفروع"),
        P("org.branches.deactivate", "Deactivate branches", "إلغاء تفعيل الفروع"),
        P("org.branch-assignments.manage", "Manage users' branch assignments", "إدارة تعيين المستخدمين على الفروع"),
        P("org.support-grants.manage", "Manage support access grants", "إدارة تصاريح الدعم الفني المؤقتة"),
        Platform("org.platform-organizations.read", "View organizations (platform)", "عرض المنشآت (المنصة)"),
        Platform("org.platform-organizations.provision", "Provision organizations (platform)", "إنشاء المنشآت (المنصة)"),
        Platform("org.platform-organizations.suspend", "Suspend and reactivate organizations (platform)", "إيقاف المنشآت وإعادة تفعيلها (المنصة)"),

        // catalog
        P("catalog.medicines.read", "View medicines", "عرض الأدوية"),
        P("catalog.medicines.create", "Create medicines", "إضافة الأدوية"),
        P("catalog.medicines.update", "Update medicines", "تعديل الأدوية"),
        P("catalog.medicines.deactivate", "Deactivate medicines", "إلغاء تفعيل الأدوية"),
        P("catalog.medicines.import", "Import medicines", "استيراد الأدوية"),
        P("catalog.medicines.export", "Export medicines", "تصدير الأدوية"),
        P("catalog.medicines.classify", "Classify medicines", "تصنيف الأدوية"),
        P("catalog.prices.update", "Update prices", "تعديل الأسعار"),
        P("catalog.costs.read", "View costs", "عرض التكلفة"),
        P("catalog.reference-data.manage", "Manage reference data", "إدارة البيانات المرجعية"),

        // inventory
        P("inventory.stock.read", "View stock", "عرض المخزون"),
        P("inventory.stock.read-other-branches", "View stock of other branches", "عرض مخزون الفروع الأخرى"),
        P("inventory.batches.read", "View batches", "عرض التشغيلات"),
        P("inventory.batches.update-metadata", "Update batch details", "تعديل بيانات التشغيلات"),
        P("inventory.batches.override-fefo", "Override FEFO order", "تجاوز ترتيب الأقرب انتهاءً"),
        P("inventory.batches.quarantine", "Quarantine batches", "حجر التشغيلات"),
        P("inventory.movements.read", "View stock movements", "عرض حركات المخزون"),
        P("inventory.adjustments.create", "Create stock adjustments", "إنشاء التسويات المخزنية"),
        P("inventory.adjustments.approve", "Approve stock adjustments", "اعتماد التسويات المخزنية"),
        P("inventory.write-offs.create", "Create write-offs", "إنشاء إعدام المخزون"),
        P("inventory.write-offs.approve", "Approve write-offs", "اعتماد إعدام المخزون"),
        P("inventory.stocktakes.manage", "Manage stocktakes", "إدارة الجرد"),
        P("inventory.stocktakes.approve", "Approve stocktakes", "اعتماد الجرد"),
        P("inventory.transfers.create", "Create transfers", "إنشاء التحويلات المخزنية"),
        P("inventory.transfers.approve", "Approve transfers", "اعتماد التحويلات المخزنية"),
        P("inventory.transfers.dispatch", "Dispatch transfers", "إرسال التحويلات المخزنية"),
        P("inventory.transfers.receive", "Receive transfers", "استلام التحويلات المخزنية"),
        P("inventory.opening-balances.manage", "Manage opening balances", "إدارة الأرصدة الافتتاحية"),
        P("inventory.reconciliation.read", "View stock reconciliation", "عرض المطابقة المخزنية"),
        P("inventory.reorder-settings.manage", "Manage reorder settings", "إدارة حدود إعادة الطلب"),

        // procurement
        P("procurement.suppliers.read", "View suppliers", "عرض الموردين"),
        P("procurement.suppliers.manage", "Manage suppliers", "إدارة الموردين"),
        P("procurement.purchase-orders.read", "View purchase orders", "عرض أوامر الشراء"),
        P("procurement.purchase-orders.create", "Create purchase orders", "إنشاء أوامر الشراء"),
        P("procurement.purchase-orders.approve", "Approve purchase orders", "اعتماد أوامر الشراء"),
        P("procurement.purchase-orders.cancel", "Cancel purchase orders", "إلغاء أوامر الشراء"),
        P("procurement.receipts.read", "View goods receipts", "عرض أذون الاستلام"),
        P("procurement.receipts.create", "Create goods receipts", "إنشاء أذون الاستلام"),
        P("procurement.receipts.post", "Post goods receipts", "ترحيل أذون الاستلام"),
        P("procurement.receipts.reverse", "Reverse goods receipts", "عكس أذون الاستلام"),
        P("procurement.receipts.override-shelf-life", "Override minimum shelf life", "تجاوز الحد الأدنى للصلاحية"),
        P("procurement.supplier-invoices.read", "View supplier invoices", "عرض فواتير الموردين"),
        P("procurement.supplier-invoices.manage", "Manage supplier invoices", "إدارة فواتير الموردين"),
        P("procurement.supplier-invoices.approve-variance", "Approve invoice variances", "اعتماد فروق الفواتير"),
        P("procurement.supplier-returns.read", "View supplier returns", "عرض مرتجعات المشتريات"),
        P("procurement.supplier-returns.create", "Create supplier returns", "إنشاء مرتجعات المشتريات"),
        P("procurement.supplier-returns.post", "Post supplier returns", "ترحيل مرتجعات المشتريات"),
        P("procurement.supplier-payments.create", "Record supplier payments", "تسجيل مدفوعات الموردين"),
        P("procurement.supplier-payments.reverse", "Reverse supplier payments", "عكس مدفوعات الموردين"),
        P("procurement.supplier-ledger.read", "View supplier ledger", "عرض كشف حساب الموردين"),
        P("procurement.supplier-ledger.manage", "Manage supplier ledger", "إدارة كشف حساب الموردين"),

        // sales
        P("sales.pos.sell", "Sell at the POS", "البيع من نقطة البيع"),
        P("sales.sales.read", "View sales", "عرض المبيعات"),
        P("sales.sales.read-cost", "View sale cost and margin", "عرض تكلفة وربحية المبيعات"),
        P("sales.sales.void", "Void sales", "إلغاء عمليات البيع"),
        P("sales.discounts.apply", "Apply discounts", "تطبيق الخصومات"),
        P("sales.discounts.override", "Override discount limits", "تجاوز حدود الخصم"),
        P("sales.returns.create", "Create customer returns", "إنشاء مرتجعات المبيعات"),
        P("sales.returns.approve", "Approve customer returns", "اعتماد مرتجعات المبيعات"),
        P("sales.returns.inspect", "Inspect returned items", "فحص الأصناف المرتجعة"),
        P("sales.cash-sessions.open-close", "Open and close own cash session", "فتح وإغلاق جلسة الخزينة"),
        P("sales.cash-sessions.manage", "Manage all cash sessions", "إدارة كل جلسات الخزينة"),
        P("sales.loyalty.manage", "Manage loyalty program", "إدارة برنامج الولاء"),

        // patients
        P("patients.profiles.read", "View patient profiles", "عرض ملفات المرضى"),
        P("patients.profiles.manage", "Manage patient profiles", "إدارة ملفات المرضى"),
        P("patients.profiles.merge", "Merge patient profiles", "دمج ملفات المرضى"),
        P("patients.medical.read", "View medical information", "عرض البيانات الطبية"),
        P("patients.medical.manage", "Manage medical information", "إدارة البيانات الطبية"),
        P("patients.data.export", "Export patient data", "تصدير بيانات المرضى"),
        P("patients.data.anonymize", "Anonymize patient data", "إخفاء هوية بيانات المرضى"),
        P("patients.access-logs.read", "View patient access logs", "عرض سجل الاطلاع على ملفات المرضى"),
        P("patients.allergy-alerts.acknowledge", "Acknowledge allergy alerts", "تأكيد الاطلاع على تنبيهات الحساسية"),

        // prescriptions
        P("prescriptions.prescriptions.read", "View prescriptions", "عرض الروشتات"),
        P("prescriptions.prescriptions.create", "Create prescriptions", "إنشاء الروشتات"),
        P("prescriptions.prescriptions.verify", "Verify prescriptions", "التحقق من الروشتات"),
        P("prescriptions.prescriptions.cancel", "Cancel prescriptions", "إلغاء الروشتات"),
        P("prescriptions.dispense", "Dispense prescriptions", "صرف الروشتات"),
        P("prescriptions.controlled.dispense", "Dispense controlled medicines", "صرف الأدوية الخاضعة للرقابة"),
        P("prescriptions.controlled-register.read", "View controlled medicines register", "عرض سجل الأدوية الخاضعة للرقابة"),
        P("prescriptions.interactions.override", "Override interaction warnings", "تجاوز تحذيرات التداخلات الدوائية"),
        P("prescriptions.prescribers.manage", "Manage prescribers", "إدارة الأطباء الواصفين"),

        // finance
        P("finance.expenses.manage", "Manage expenses", "إدارة المصروفات"),
        P("finance.expenses.approve", "Approve expenses", "اعتماد المصروفات"),
        P("finance.cash.manage", "Manage cash", "إدارة النقدية"),

        // reports
        P("reports.sales.read", "View sales reports", "عرض تقارير المبيعات"),
        P("reports.inventory.read", "View inventory reports", "عرض تقارير المخزون"),
        P("reports.finance.read", "View financial reports", "عرض التقارير المالية"),
        P("reports.organization.read", "View organization-wide reports", "عرض تقارير المنشأة كاملة"),
        P("reports.export", "Export reports", "تصدير التقارير"),
        P("reports.projections.manage", "Manage report projections", "إدارة تجميعات التقارير"),

        // notifications
        P("notifications.read", "View notifications", "عرض الإشعارات"),
        P("notifications.rules.manage", "Manage notification rules", "إدارة قواعد الإشعارات"),
        P("notifications.customer.manage", "Manage customer notifications", "إدارة إشعارات العملاء"),
        P("notifications.system.manage", "Manage system notifications", "إدارة إشعارات النظام"),

        // audit
        P("audit.logs.read", "View audit log", "عرض سجل التدقيق"),
        P("audit.logs.export", "Export audit log", "تصدير سجل التدقيق"),
        P("audit.chain.verify", "Verify audit chain", "التحقق من سلسلة سجل التدقيق"),
        P("audit.reports.read", "View audit reports", "عرض تقارير التدقيق"),

        // settings
        P("settings.organization.manage", "Manage organization settings", "إدارة إعدادات المنشأة"),
        P("settings.branch.manage", "Manage branch settings", "إدارة إعدادات الفرع"),
        P("settings.data-export.manage", "Manage data export", "إدارة تصدير البيانات"),
        P("settings.operations.read", "View operations settings", "عرض إعدادات التشغيل"),
        P("settings.operations.manage", "Manage operations settings", "إدارة إعدادات التشغيل"),
    ];

    /// <summary>Permissions an organization role can hold: the catalog without the platform-only permissions.</summary>
    public static IReadOnlyList<PermissionDefinition> OrganizationPermissions { get; } = [.. All.Where(p => !p.IsPlatformOnly)];

    private static readonly HashSet<string> OrganizationCodes = new(OrganizationPermissions.Select(p => p.Code), StringComparer.Ordinal);

    /// <summary>True for a code that a role of a pharmacy can have.</summary>
    public static bool IsForOrganizations(string? code) => code is not null && OrganizationCodes.Contains(code);

    private static PermissionDefinition P(string code, string nameEn, string nameAr)
        => new(code, code.Split('.')[0], nameEn, nameAr);

    private static PermissionDefinition Platform(string code, string nameEn, string nameAr)
        => new(code, code.Split('.')[0], nameEn, nameAr, IsPlatformOnly: true);
}
