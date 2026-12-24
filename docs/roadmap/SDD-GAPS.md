# SDD Gaps

**Date:** 2026-12-24 · **Scope:** MVP requirements of the modules that are built: Identity, Organization, Platform, Catalog, suppliers, Patients, Prescriptions without dispensing, cash sessions, quote and POS search.

What the code still lacks against the documents. The requirement stays as written; nothing here is deferred until the owner says so. What a person must check on the real server is in [MANUAL-CHECKS.md](../test-plans/MANUAL-CHECKS.md).

Not listed: items that are already deferred ([DEFERRED-SCOPE.md](DEFERRED-SCOPE.md), among them every check with a second organization, D-01 and D-03), and stories of modules that are still being built (stock documents, returns, dispensing, reports, screens of receipts and POS). [STORY-COVERAGE.md](STORY-COVERAGE.md) shows every criterion that no test names.

## 1. Missing or different

| Id | What is missing | Action |
|---|---|---|
| US-08-05-AC2, AC3, FR-08-012 | No malware scanner; uploaded files are `NotScanned` and can be opened, also in production (OD-G-01) | the owner decides: scanner, or deferral |
| US-02-01-AC5 | No `COMMON.TENANT_MISMATCH` security event. Composite foreign keys refuse a row that points to another organization, but nothing checks the row itself | the owner decides: build, or defer with D-02 |
| SPEC-10 §8.2 | `CASH_VARIANCE_ABOVE_THRESHOLD` is sent to accountants too, but the role lacks `sales.cash-sessions.manage`, so no accountant receives it | the owner decides about the grant (section 2) |

Two checks are weaker than a reader may expect:

- **US-02-01-AC8** is tested for the schema (every business table has `organization_id`) and per source file (a file with queries on business data must name `organization_id`), not per statement. Queries on users go by their unique id or e-mail.
- **Contrast** (US-10-23, FR-10-051) is calculated from the colours of both themes and the class names, and `axe-core` runs without a real layout. The end-to-end tests repeat both in a browser when they are built (E2E-TEST-PLAN).

## 2. Role grants to decide

The specifications name these grants, but the matrix in the code ([SPEC-01](../specs/SPEC-01-IDENTITY-ACCESS.md) §5.3) does not have them (OD-01-10). Grant, or remove from the specification. `OWNER` has every permission. Granted by the owner on 2026-12-24 and therefore no longer listed: `patients.allergy-alerts.acknowledge` and `sales.returns.inspect` for `PHARMACIST`.

| Role | Named by a specification, not granted |
|---|---|
| `PHARMACIST` | `catalog.reference-data.manage`, `prescriptions.prescribers.manage`, `prescriptions.controlled-register.read`, `prescriptions.interactions.override`, `inventory.batches.override-fefo`, `inventory.batches.quarantine`, `inventory.write-offs.create`, `inventory.stock.read-other-branches`, `procurement.suppliers.read`, `procurement.receipts.read`, `procurement.receipts.create`, `procurement.receipts.post`, `reports.inventory.read` |
| `CASHIER` | `patients.profiles.manage` |
| `INVENTORY` | `procurement.supplier-returns.read`, `inventory.reorder-settings.manage`, `inventory.stock.read-other-branches`, `catalog.costs.read` |
| `ACCOUNTANT` | `procurement.receipts.read`, `procurement.supplier-invoices.read`, `procurement.supplier-returns.read`, `procurement.supplier-ledger.read`, `procurement.supplier-ledger.manage`, `sales.sales.read-cost`, `catalog.costs.read`, `catalog.medicines.export`, `reports.organization.read`, `finance.expenses.approve`, `inventory.batches.read` |
| `MANAGER` | `catalog.medicines.import`, `catalog.costs.read`, `prescriptions.prescriptions.create`, `prescriptions.prescriptions.cancel`, `prescriptions.prescribers.manage`, `prescriptions.controlled-register.read`, `finance.expenses.approve`, `org.branches.update`, `notifications.customer.manage` |

The matrix also gives some roles more than the specifications name: `MANAGER` has every inventory, procurement and sales permission (for example opening balances and supplier payments) and `patients.medical.read`; `OWNER` can verify prescriptions and dispense controlled medicines.

## 3. Decisions between documents

| Subject | State |
|---|---|
| Money in JSON | The API uses exact numbers (API-DESIGN §3). SPEC-09 §8 and §10 ask for strings. Decide before reports are built |
