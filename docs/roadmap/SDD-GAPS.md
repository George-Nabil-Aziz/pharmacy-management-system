# SDD Gaps

**Date:** 2026-12-28 · **Scope:** requirements of the first release (MVP), all modules.

What the code still lacks against the documents. The requirement stays as written; nothing here is deferred until the owner says so. What a person must check on the real server is in [MANUAL-CHECKS.md](../test-plans/MANUAL-CHECKS.md).

Not listed: items that are already deferred ([DEFERRED-SCOPE.md](DEFERRED-SCOPE.md), among them every check with a second organization, D-01 and D-03). [STORY-COVERAGE.md](STORY-COVERAGE.md) shows every criterion that no test names.

## 1. Missing or different

| Id | What is missing | Action |
|---|---|---|
| SPEC-10 §8.2 | `CASH_VARIANCE_ABOVE_THRESHOLD` is sent to accountants too, but the role lacks `sales.cash-sessions.manage`, so no accountant receives it | the owner decides about the grant (section 2) |

Two checks are weaker than a reader may expect:

- **US-02-01-AC8** is tested for the schema (every business table has `organization_id`) and per source file (a file with queries on business data must name `organization_id`), not per statement. Queries on users go by their unique id or e-mail.
- **Contrast** (US-10-23, FR-10-051) is calculated from the colours of both themes and the class names, and `axe-core` runs without a real layout. The end-to-end tests repeat both in a browser when they are built (E2E-TEST-PLAN).

## 2. Role grants to decide

The specifications name these grants, but the matrix in the code ([SPEC-01](../specs/SPEC-01-IDENTITY-ACCESS.md) §5.3) does not have them (OD-01-10). `OWNER` has every permission. What the owner decided on 2026-12-24, 2026-12-25 and 2026-12-28 is no longer listed (section 2 of [the decisions](../ASSUMPTIONS-AND-OPEN-DECISIONS.md)). A user can have several roles, so a pharmacist who also receives goods can get the role `INVENTORY` too.

**With an effect in the first release: the owner decides.**

| Q | Role | Permission | What it would allow | Recommendation |
|---|---|---|---|---|
| P-1 | `PHARMACIST` | `catalog.reference-data.manage` | Add and change categories, manufacturers and other lists of the catalog. A pharmacist already creates medicines, but cannot add a missing category | Grant |
| P-2 | `PHARMACIST` | `procurement.suppliers.read`, `procurement.receipts.read`, `procurement.receipts.create`, `procurement.receipts.post`, `inventory.write-offs.create` | Receive goods and write off stock | Do not grant; add the role `INVENTORY` to the person who does this |
| P-3 | `INVENTORY`, `MANAGER` | `catalog.costs.read` | See the last purchase cost on the page of a medicine. Both already see costs in receipts and in the stock value. Grant it to both or to none: a manager can appoint a storekeeper only with permissions that the manager holds too | Grant to both |
| P-4 | `ACCOUNTANT` | `procurement.supplier-ledger.read`, `inventory.batches.read`, `reports.organization.read` | See the credit limit of a supplier, the pages of batches, and purchases of all branches together. Reading only | Grant |
| P-5 | `MANAGER` | `prescriptions.prescriptions.create`, `prescriptions.prescribers.manage`, `prescriptions.controlled-register.read` | Register prescriptions, change prescribers, read the register of controlled medicines | Do not grant; this is the work of the pharmacist |
| P-6 | `MANAGER` | `org.branches.update` | Change the data of the branch, such as name and address | Do not grant; it changes rarely and the owner can do it |
| P-7 | `ACCOUNTANT` | `sales.cash-sessions.manage` | Get the alert about a cash difference (section 1), but also see and close every open drawer | Do not grant; the accountant has the report of cash differences, and the manager gets the alert |

**Without an effect in the first release:** no page or endpoint uses these permissions yet. Decide them when their stories are built.

| Role | Permission |
|---|---|
| `PHARMACIST` | `prescriptions.interactions.override`, `inventory.batches.quarantine`, `inventory.stock.read-other-branches` |
| `INVENTORY` | `procurement.supplier-returns.read`, `inventory.stock.read-other-branches` |
| `ACCOUNTANT` | `procurement.supplier-invoices.read`, `procurement.supplier-returns.read`, `procurement.supplier-ledger.manage`, `catalog.medicines.export`, `finance.expenses.approve` |
| `MANAGER` | `finance.expenses.approve`, `notifications.customer.manage` |

The matrix also gives some roles more than the specifications name: `MANAGER` has every inventory, procurement and sales permission (for example opening balances and supplier payments) and `patients.medical.read`; `OWNER` can verify prescriptions and dispense controlled medicines.

## 3. Decisions between documents

| Subject | State |
|---|---|
| Money in JSON | The API uses exact numbers (API-DESIGN §3). SPEC-09 §8 and §10 ask for strings. Decide before reports are built |
