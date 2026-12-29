import { describe, expect, it } from 'vitest';
import i18n from './i18n';
import { GOVERNORATES } from './pages/organization/profile';
import { METHODS as EXPENSE_METHODS, SOURCES as EXPENSE_SOURCES, STATUSES as EXPENSE_STATUSES } from './pages/expenses/expenses';
import { EXPORT_KINDS, EXPORT_STATUSES } from './pages/exports/exports';
import { SUSPICIOUS_RULES } from './pages/audit/audit';
import { NOTIFICATION_TYPES } from './pages/notifications/notifications';
import { DENOMINATIONS, REASON_CATEGORIES } from './pages/cash/cash';
import { CLASSES, STORAGE, STRENGTH_UNITS } from './pages/catalog/catalog';
import { FILE_REASONS, MEDICINE_COLUMNS, OUTCOMES } from './pages/catalog/medicineImport';
import { SEVERITIES, SOURCES } from './pages/patients/allergy';
import { CONDITION_STATUSES } from './pages/patients/condition';
import { ROUTES, SCAN_STATUSES, STATUSES, UNITS } from './pages/prescriptions/prescriptions';
import { ANALYSIS_GROUPS, DISPOSITIONS, GRANULARITIES, LOSS_TYPES, PRESETS, REBUILD_STATUSES, STOCK_CLASSES } from './pages/reports/reports';
import { STATUSES as ORDER_STATUSES } from './pages/purchase-orders/orders';
import { REASONS as RETURN_REASONS, STATUSES as RETURN_STATUSES } from './pages/supplier-returns/supplierReturns';
import { INVOICING_STATUSES, STATUSES as RECEIPT_STATUSES } from './pages/receipts/receipts';
import { DIFFERENCES, STATUSES as INVOICE_STATUSES } from './pages/supplier-invoices/invoices';
import { FORMATS, METHODS, STATUSES as SALE_STATUSES } from './pages/sales/sales';
import { AREAS } from './pages/settings/settings';
import { REASONS, RECLASSIFICATION, STATUSES as DOCUMENT_STATUSES, WRITE_OFF_TYPES } from './pages/stock-documents/documents';
import { COLUMNS as IMPORT_COLUMNS } from './pages/stock-documents/importColumns';
import { EXCLUSIONS, LINE_STATES, STATUSES as STOCKTAKE_STATUSES, TYPES as STOCKTAKE_TYPES } from './pages/stocktakes/stocktakes';
import { BATCH_STATUSES, CHECKS, DOCUMENT_TYPES, MOVEMENT_TYPES } from './pages/stock/stock';

// Lists the server owns and this application translates, read from its source so that neither side can forget the other.
const files = import.meta.glob<string>(['../../src/Modules/{Identity,Organization,Platform,Catalog,Procurement,Patients,Sales,Prescriptions,Inventory,Finance}/**/*.cs', '../../src/BuildingBlocks/**/*.cs', '!**/obj/**'], { eager: true, query: '?raw', import: 'default' });
const source = (name: string) => files[Object.keys(files).find((path) => path.endsWith(`/${name}`))!];
const all = (text: string, pattern: RegExp) => [...new Set([...text.matchAll(pattern)].map((m) => m[1]))];
const untranslated = (ns: string, keys: string[]) => keys.filter((key) => !i18n.exists(key, { ns, lng: 'ar', fallbackLng: [], keySeparator: false }));

const auditEvents = all(source('AuditEvents.cs'), /"([A-Z]+\.[A-Z_]+)"/g);

describe('server lists have names here', () => {
  it('audit events', () => {
    expect(auditEvents.length).toBeGreaterThan(50);
    expect(untranslated('auditEvents', auditEvents)).toEqual([]);
  });

  it('error codes', () => {
    const codes = all(Object.values(files).join('\n'), /"((?:COMMON|IDENTITY|ORG|SETTINGS|AUDIT|NOTIFICATIONS|CATALOG|PROCUREMENT|PATIENTS|SALES|PRESCRIPTIONS|INVENTORY|REPORTS|FINANCE|EXPORTS)\.[A-Z_]+)"/g)
      .concat(all(source('PrescriptionErrors.cs'), /Unprocessable\("([A-Z_]+)"/g).map((name) => `PRESCRIPTIONS.${name}`))
      .filter((code) => !auditEvents.includes(code));
    expect(codes.length).toBeGreaterThan(50);
    expect(untranslated('errors', codes)).toEqual([]);
  });

  it('settings and their choices', () => {
    const registry = source('SettingsRegistry.cs');
    const names = [...all(registry, /new SettingDefinition\("(\w+)"/g), ...all(registry, /const string \w+ = "(\w+)"/g)];
    expect(names.length).toBeGreaterThan(30);
    expect(names.filter((n) => !i18n.exists(`settings:names.${n}`))).toEqual([]);
    expect(names.filter((n) => !Object.values(AREAS).flat().includes(n))).toEqual([]);
    for (const [, name, values] of registry.matchAll(/new SettingDefinition\("(\w+)".*Values: \[(.*)\]/g)) {
      for (const value of all(values, /"([^"]+)"/g)) expect(i18n.exists(`settings:options.${name}.${value}`), `${name} ${value}`).toBe(true);
    }
  });

  it('notification types and their parameters', () => {
    const routes = [...source('NotificationRoutes.cs').matchAll(/new\("([A-Z_]+)", "(\w+)", .*\[(.*?)\]\)/g)];
    expect(Object.fromEntries(routes.map(([, type, name]) => [type, name]))).toEqual(NOTIFICATION_TYPES);
    for (const [, , name, parameters] of routes) {
      const used = all(i18n.t(`notifications:${name}.body`, { skipInterpolation: true }), /\{\{(\w+)\}\}/g);
      expect(all(parameters, /"(\w+)"/g), name).toEqual(expect.arrayContaining(used));
    }
  });

  it('rules of suspicious activity', () => {
    expect(all(source('SuspiciousActivity.cs').split('class SuspiciousRule')[1].split('}')[0], /"(\w+)"/g)).toEqual([...SUSPICIOUS_RULES]);
    expect(SUSPICIOUS_RULES.filter((r) => !i18n.exists(`audit:suspicious.rules.${r}`))).toEqual([]);
  });

  it('documents that wait for approval', () => {
    const kinds = [...all(source('DocumentViews.cs').split('class DocumentStatus')[0], /const string \w+ = "(\w+)"/g).filter((k) => k !== 'OpeningBalance'), ...all(source('StocktakeService.cs'), /DocumentType = "(\w+)"/g)];
    expect(kinds).toHaveLength(3);
    expect(kinds.filter((k) => !i18n.exists(`notifications:documentKinds.${k}`))).toEqual([]);
  });

  it('jobs, dependencies and states of the server', () => {
    const jobs = all(Object.entries(files).filter(([, text]) => /: IBackgroundJob\b/.test(text)).map(([, text]) => text).join('\n'), /string Name => "([a-z-]+\.[a-z-]+)"/g);
    expect(jobs.length).toBeGreaterThan(15);
    const health = source('PlatformHealth.cs');
    const keys = [...jobs.map((j) => `names.${j}`), ...all(health, /CheckAsync\("(\w+)"/g).map((d) => `health.names.${d}`), ...all(health, /const string \w+ = "(\w+)"/g).map((s) => `health.statuses.${s}`)];
    expect(keys.filter((key) => !i18n.exists(`operations:${key}`))).toEqual([]);
  });

  it('states of a new calculation of the daily figures', () => {
    expect(all(files[Object.keys(files).find((path) => path.endsWith('/DailySummaries.cs'))!], /status = '(\w+)'/g).concat('Queued').sort()).toEqual([...REBUILD_STATUSES].sort());
    expect(REBUILD_STATUSES.filter((s) => !i18n.exists(`reports:figures.statuses.${s}`))).toEqual([]);
  });

  it('payment and states of an expense', () => {
    const input = source('ExpenseInput.cs');
    expect(all(input.split('Methods = [')[1].split(']')[0], /"(\w+)"/g)).toEqual([...EXPENSE_METHODS]);
    expect([input.match(/Drawer = "(\w+)"/)![1], ...all(input.split('Sources = [')[1].split(']')[0], /"(\w+)"/g)]).toEqual([...EXPENSE_SOURCES]);
    expect(all(source('ExpenseView.cs'), /const string (?:Pending|Approved|Rejected|Reversed) = "(\w+)"/g)).toEqual([...EXPENSE_STATUSES]);
    const keys = [...EXPENSE_METHODS.map((m) => `methods.${m}`), ...EXPENSE_SOURCES.map((s) => `sources.${s}`), ...EXPENSE_STATUSES.map((s) => `statuses.${s}`)];
    expect(keys.filter((key) => !i18n.exists(`expenses:${key}`))).toEqual([]);
  });

  it('kinds and states of background files', () => {
    const kinds = all(Object.entries(files).filter(([, text]) => /IFileExportKind\b/.test(text)).map(([, text]) => text).join('\n'), /string Kind => "(\w+)"/g);
    expect(kinds.filter((k) => !(EXPORT_KINDS as readonly string[]).includes(k))).toEqual([]);
    expect(all(source('IFileExportKind.cs').split('class ExportStatus')[1].split('}')[0], /"(\w+)"/g)).toEqual([...EXPORT_STATUSES]);
    expect([...EXPORT_KINDS.map((k) => `kinds.${k}`), ...EXPORT_STATUSES.map((s) => `statuses.${s}`)].filter((key) => !i18n.exists(`exports:${key}`))).toEqual([]);
  });

  it('choices of a medicine', () => {
    const values = source('MedicineValues.cs').split('class StorageCondition');
    expect(all(values[0], /const string \w+ = "(\w+)"/g)).toEqual([...CLASSES]);
    expect(all(values[1], /const string \w+ = "(\w+)"/g)).toEqual([...STORAGE]);
    expect(all(source('Composition.cs').split('StrengthUnits')[1].split('];')[0], /"([^"]+)"/g)).toEqual([...STRENGTH_UNITS]);
    expect([...CLASSES.map((c) => `classes.${c}`), ...STORAGE.map((s) => `storages.${s}`)].filter((key) => !i18n.exists(`catalog:${key}`))).toEqual([]);
  });

  it('columns, reasons and results of a medicine import', () => {
    const columns = [...source('ImportFile.cs').matchAll(/\("(\w+)", (true|false), /g)].map(([, name, required]) => [name, required === 'true']);
    expect(columns).toEqual(Object.entries(MEDICINE_COLUMNS));
    // A file that is too large or too long has an error code of its own.
    const reasons = source('CsvUpload.cs').split('enum CsvProblem')[1].split('}')[0].match(/\w+(?=,)/g)!.map((r) => r[0].toLowerCase() + r.slice(1));
    expect(reasons.filter((r) => !r.startsWith('too'))).toEqual([...FILE_REASONS]);
    expect(all(source('ImportReports.cs').split('Outcomes = [')[1].split(']')[0], /"(\w+)"/g)).toEqual([...OUTCOMES]);
    const keys = [...columns.map(([name]) => `columns.meanings.${name}`), ...FILE_REASONS.map((r) => `reasons.${r}`), ...OUTCOMES.flatMap((o) => [`counts.${o}`, `saved.${o}`, `rows.${o}`, `outcomes.planned.${o}`]), ...all(source('ImportReferences.cs'), /(?:Categories|"catalog\.\w+"|_) => "(\w+)"/g).map((k) => `newNames.${k}`)];
    expect(keys.length).toBeGreaterThan(50);
    expect(keys.filter((key) => !i18n.exists(`medicineImport:${key}`))).toEqual([]);
  });

  it('choices of an allergy and the kinds of medical data', () => {
    const choices = (field: string) => all(source('AllergyInput.cs').match(new RegExp(`${field} is not \\((.*?)\\)`))![1], /"(\w+)"/g);
    expect(choices('Severity')).toEqual([...SEVERITIES]);
    expect(choices('Source')).toEqual([...SOURCES]);
    expect(all(source('ConditionService.cs').match(/Status is not \((.*?)\)/)![1], /"(\w+)"/g)).toEqual([...CONDITION_STATUSES]);
    const logged = source('MedicalAccessLog.cs');
    const categories = [...all(logged, /const string \w+ = "(\w+)"/g), ...all(logged.split('Categories =')[1].split('];')[0], /"(\w+)"/g)];
    const keys = [...SEVERITIES.map((s) => `allergies.severities.${s}`), ...SOURCES.map((s) => `allergies.sources.${s}`), ...CONDITION_STATUSES.map((s) => `conditions.statuses.${s}`), ...categories.map((c) => `accessLog.categories.${c}`)];
    expect(keys.filter((key) => !i18n.exists(`patients:${key}`))).toEqual([]);
  });

  it('notes, coins and reasons of cash movements', () => {
    const denominations = source('CashRules.cs').split('Denominations = [')[1].split(']')[0].split(',');
    expect(denominations.map((d) => Math.round(parseFloat(d) * 100))).toEqual(DENOMINATIONS);
    expect(all(source('CashInOut.cs').match(/ReasonCategory is not \((.*?)\)/)![1], /"(\w+)"/g)).toEqual([...REASON_CATEGORIES]);
    expect(REASON_CATEGORIES.filter((c) => !i18n.exists(`cash:reasonCategories.${c}`))).toEqual([]);
  });

  it('statuses, routes and units of a prescription', () => {
    expect(all(source('PrescriptionStatus.cs'), /const string \w+ = "(\w+)"/g)).toEqual([...STATUSES]);
    expect(all(source('ItemInput.cs').split('Routes = [')[1].split(']')[0], /"(\w+)"/g)).toEqual([...ROUTES]);
    expect(all(source('ItemQuantity.cs'), /const string \w+ = "(\w+)"/g)).toEqual([...UNITS]);
    expect(all(source('ScanStatus.cs'), /const string \w+ = "(\w+)"/g).sort()).toEqual([...SCAN_STATUSES].sort());
    const keys = [...STATUSES.map((s) => `statuses.${s}`), ...ROUTES.map((r) => `routes.${r}`), ...UNITS.map((u) => `units.${u}`), ...SCAN_STATUSES.map((s) => `attachments.scanStatuses.${s}`)];
    expect(keys.filter((key) => !i18n.exists(`prescriptions:${key}`))).toEqual([]);
  });

  it('statuses of a goods receipt', () => {
    expect(all(source('ReceiptQueries.cs').match(/Status is not \(null or (.*?)\)/)![1], /"(\w+)"/g)).toEqual([...RECEIPT_STATUSES]);
    expect(RECEIPT_STATUSES.filter((s) => !i18n.exists(`receipts:statuses.${s}`))).toEqual([]);
  });

  it('statuses of a purchase order', () => {
    expect(all(source('PurchaseOrderQueries.cs').match(/Status is null or (.*?);/)![1], /"(\w+)"/g)).toEqual([...ORDER_STATUSES]);
    expect(ORDER_STATUSES.filter((s) => !i18n.exists(`purchaseOrders:statuses.${s}`))).toEqual([]);
  });

  it('statuses of supplier invoices and of what is invoiced', () => {
    expect(all(source('InvoiceQueries.cs').match(/Status is not \(null or (.*?)\)/)![1], /"(\w+)"/g)).toEqual([...INVOICE_STATUSES]);
    expect(all(source('InvoicingStatus.cs'), /const string \w+ = "(\w+)"/g)).toEqual([...INVOICING_STATUSES]);
    expect(all(source('InvoiceMatching.cs'), /=> "(\w+)"/g).sort()).toEqual([...DIFFERENCES].sort());
    expect([...DIFFERENCES.map((d) => `variance.${d}`), ...INVOICE_STATUSES.map((s) => `statuses.${s}`), ...INVOICING_STATUSES.map((s) => `invoicingStatuses.${s}`)].filter((key) => !i18n.exists(`supplierInvoices:${key}`))).toEqual([]);
  });

  it('types, statuses, line states and reasons of a stocktake', () => {
    const [types, statuses, exclusions] = source('Stocktake.cs').split('public static class').slice(1);
    expect(all(types, /const string \w+ = "(\w+)"/g)).toEqual([...STOCKTAKE_TYPES]);
    expect(all(statuses, /const string \w+ = "(\w+)"/g)).toEqual([...STOCKTAKE_STATUSES]);
    expect([...all(exclusions.split('=> ')[0].split('All { get; }')[1], /"(\w+)"/g), 'Other']).toEqual([...EXCLUSIONS]);
    expect([...all(source('StocktakeQueries.cs').split('LineStates { get; } =')[1].split('];')[0], /"(\w+)"/g), 'Different']).toEqual([...LINE_STATES]);
    const keys = [...STOCKTAKE_TYPES.map((x) => `types.${x}`), ...STOCKTAKE_STATUSES.map((s) => `statuses.${s}`), ...LINE_STATES.map((s) => `lineStates.${s}`), ...EXCLUSIONS.map((r) => `exclusions.${r}`)];
    expect(keys.filter((key) => !i18n.exists(`stocktakes:${key}`))).toEqual([]);
  });

  it('statuses, reasons and import columns of the stock documents', () => {
    expect(all(source('DocumentViews.cs').split('class DocumentStatus')[1].split('}')[0], /const string \w+ = "(\w+)"/g)).toEqual([...DOCUMENT_STATUSES]);
    const reasons = source('Approval.cs').split('All { get; } =')[1].split('];')[0];
    expect([...all(reasons, /"(\w+)"/g), 'Other']).toEqual([...REASONS]);
    expect(source('Approval.cs')).toContain(`Reclassification = "${RECLASSIFICATION}"`);
    expect(all(source('CorrectionDrafts.cs').match(/input\.Type is not \((.*?)\)/)![1], /"(\w+)"/g)).toEqual([...WRITE_OFF_TYPES]);
    const columns = source('OpeningBalanceImport.cs').split('private const string Medicine')[1].split('public async')[0];
    expect(all(columns, /"(\w+)"/g)).toEqual([...IMPORT_COLUMNS]);
    const keys = [...DOCUMENT_STATUSES.map((s) => `statuses.${s}`), ...[...REASONS, RECLASSIFICATION].map((r) => `reasons.${r}`), ...WRITE_OFF_TYPES.map((x) => `types.${x}`), ...IMPORT_COLUMNS.map((c) => `import.meanings.${c}`)];
    expect(keys.filter((key) => !i18n.exists(`stockDocuments:${key}`))).toEqual([]);
  });

  it('statuses and reasons of returns to suppliers', () => {
    expect(all(source('SupplierReturnQueries.cs').match(/Status is not \(null or (.*?)\)/)![1], /"(\w+)"/g)).toEqual([...RETURN_STATUSES]);
    expect(all(source('SupplierReturnInput.cs').split('All { get; }')[1].split(';')[0], /"(\w+)"/g)).toEqual([...RETURN_REASONS]);
    const keys = [...RETURN_STATUSES.map((s) => `statuses.${s}`), ...RETURN_REASONS.map((r) => `reasons.${r}`)];
    expect(keys.filter((key) => !i18n.exists(`supplierReturns:${key}`))).toEqual([]);
  });

  it('statuses, payment methods and paper of a sale', () => {
    expect(all(source('SaleQueries.cs').match(/Status is not \(null or (.*?)\)/)![1], /"(\w+)"/g)).toEqual([...SALE_STATUSES]);
    expect(all(source('PaymentRules.cs'), /const string \w+ = "(\w+)"/g)).toEqual([...METHODS]);
    expect(all(source('ReceiptPrinting.cs').match(/format is not \((.*?)\)/)![1], /"(\w+)"/g)).toEqual([...FORMATS]);
    const keys = [...SALE_STATUSES.map((s) => `sales:statuses.${s}`), ...METHODS.flatMap((m) => [`sales:methods.${m}`, `invoice:methods.${m}`]), ...FORMATS.map((f) => `sales:papers.${f}`)];
    expect(keys.filter((key) => !i18n.exists(key))).toEqual([]);
  });

  it('periods and stock classes of the reports', () => {
    expect(all(source('ReportPeriod.cs'), /"(\w+)" => new/g)).toEqual([...PRESETS]);
    expect(all(source('ValuationReport.cs').split('Names = [')[1].split(']')[0], /nameof\((\w+)\)/g)).toEqual([...STOCK_CLASSES]);
    expect([...PRESETS.map((p) => `presets.${p}`), ...STOCK_CLASSES.map((c) => `classes.${c}`)].filter((key) => !i18n.exists(`reports:${key}`))).toEqual([]);
  });

  it('groups, kinds of losses and lines of the reports', () => {
    const analysis = source('SalesAnalysisReport.cs');
    const names = Object.fromEntries([...analysis.matchAll(/const string (\w+) = "(\w+)"/g)].map(([, name, value]) => [name, value]));
    expect(['medicine', 'category', names.Cashier, names.Hour, names.PaymentMethod]).toEqual([...ANALYSIS_GROUPS]);
    expect(all(source('SalesTrendReport.cs').split('Granularities = [')[1].split(']')[0], /"(\w+)"/g)).toEqual([...GRANULARITIES]);
    expect(GRANULARITIES.filter((g) => !i18n.exists(`reports:trend.granularities.${g}`))).toEqual([]);
    expect(all(source('ReturnsReport.cs').split('Dispositions = [')[1].split(']')[0], /"(\w+)"/g)).toEqual([...DISPOSITIONS]);
    expect(all(source('DailyFiguresReader.cs'), /const string \w+ = "(\w+)"/g).sort()).toEqual([...LOSS_TYPES].sort());
    const lines = all(source('OperatingSummaryReport.cs').split('Lines =')[1].split('];')[0], /\("(\w+)", "/g);
    expect(lines).toHaveLength(11);
    const keys = [...ANALYSIS_GROUPS.map((g) => `reports:groups.${g}`), ...DISPOSITIONS.map((d) => `returns:dispositions.${d}`), ...LOSS_TYPES.map((l) => `reports:losses.types.${l}`), ...lines.map((l) => `reports:operating.lines.${l}`)];
    expect(keys.filter((key) => !i18n.exists(key))).toEqual([]);
  });

  it('movements, documents, statuses and checks of the stock', () => {
    const movements = [...source('MovementType.cs').matchAll(/MovementType \w+ = new\("(\w+)", -?1, "(\w+)"\)/g)];
    expect([...new Set(movements.map((m) => m[1]))]).toEqual([...MOVEMENT_TYPES]);
    expect([...new Set(movements.map((m) => m[2]))].sort()).toEqual([...DOCUMENT_TYPES].sort());
    const batch = source('BatchStock.cs');
    expect(all(batch, /const string \w+ = "(\w+)"/g).sort()).toEqual([...BATCH_STATUSES].sort());
    expect(all(source('Reconciliation.cs'), /id, '([A-Z_]+)'/g)).toEqual([...CHECKS]);
    const states = [...BATCH_STATUSES, ...all(batch.split('string? IneligibleReason')[1].split(';')[0], /\? "(\w+)"/g)];
    const keys = [...MOVEMENT_TYPES.map((m) => `types.${m}`), ...DOCUMENT_TYPES.map((d) => `documents.${d}`), ...states.map((s) => `states.${s}`), ...CHECKS.map((c) => `checks.${c}`)];
    expect(keys.filter((key) => !i18n.exists(`stock:${key}`))).toEqual([]);
  });

  it('governorates and permission areas', () => {
    const governorates = source('ProfileRules.cs').split('Governorates')[1].split('};')[0];
    expect(all(governorates, /"([^"]+)"/g).sort()).toEqual([...GOVERNORATES].sort());
    expect(GOVERNORATES.filter((g) => !i18n.exists(`organization:governorates.${g}`))).toEqual([]);
    expect(all(source('PermissionCatalog.cs'), /P\("(\w+)\./g).filter((m) => !i18n.exists(`users:modules.${m}`))).toEqual([]);
  });
});
