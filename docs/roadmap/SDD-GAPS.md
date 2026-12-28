# SDD Gaps

**Date:** 2026-12-28 · **Scope:** requirements of the first release (MVP), all modules.

What the code still lacks against the documents. The requirement stays as written; nothing here is deferred until the owner says so. What a person must check on the real server is in [MANUAL-CHECKS.md](../test-plans/MANUAL-CHECKS.md).

Not listed: items that are already deferred ([DEFERRED-SCOPE.md](DEFERRED-SCOPE.md), among them every check with a second organization, D-01 and D-03). [STORY-COVERAGE.md](STORY-COVERAGE.md) shows every criterion that no test names.

## 1. Missing or different

Nothing is missing. The last row, the alert about a cash difference for accountants, was decided on 2026-12-28: it goes to managers and the owner only (SPEC-10 §8.2).

Two checks are weaker than a reader may expect:

- **US-02-01-AC8** is tested for the schema (every business table has `organization_id`) and per source file (a file with queries on business data must name `organization_id`), not per statement. Queries on users go by their unique id or e-mail.
- **Contrast** (US-10-23, FR-10-051) is calculated from the colours of both themes and the class names, and `axe-core` runs without a real layout. The end-to-end tests repeat both in a browser when they are built (E2E-TEST-PLAN).

## 2. Role grants

All grants with an effect in the first release are decided (section 2 of [the decisions](../ASSUMPTIONS-AND-OPEN-DECISIONS.md), last on 2026-12-28); the matrix is [SPEC-01](../specs/SPEC-01-IDENTITY-ACCESS.md) §5.3. A user can have several roles, so a pharmacist who also receives goods gets the role `INVENTORY` too.

**Without an effect in the first release:** no page or endpoint uses these permissions yet. Decide them when their stories are built.

| Role | Permission |
|---|---|
| `PHARMACIST` | `prescriptions.interactions.override`, `inventory.batches.quarantine`, `inventory.stock.read-other-branches` |
| `INVENTORY` | `procurement.supplier-returns.read`, `inventory.stock.read-other-branches` |
| `ACCOUNTANT` | `procurement.supplier-invoices.read`, `procurement.supplier-returns.read`, `procurement.supplier-ledger.manage`, `catalog.medicines.export`, `finance.expenses.approve`; `reports.organization.read` waits for a second branch |
| `MANAGER` | `finance.expenses.approve`, `notifications.customer.manage` |

The matrix also gives some roles more than the specifications name: `MANAGER` has every inventory, procurement and sales permission (for example opening balances and supplier payments) and `patients.medical.read`; `OWNER` can verify prescriptions and dispense controlled medicines.

## 3. Decisions between documents

None is open. Money in JSON is an exact number everywhere, also in reports (API-DESIGN §3, SPEC-09 §10).
