# US-05-10: Submit, Approve, and Reject a Purchase Order









<!-- scope-note:start -->
> **Scope note (single-pharmacy decision, 2026-11-11):** the following deferred items touch this story. The acceptance criteria stay as written and are implemented when the item is added back (see [DEFERRED-SCOPE.md](../../roadmap/DEFERRED-SCOPE.md)).
>
> - **D-02 PostgreSQL row-level security (RLS)** — affects preconditions, rules or notes: RLS is not enabled in the first release; every query filters on `organization_id`, taken from the signed-in user, and the column stays on every table. Added back with D-02 before a second organization is onboarded.
> - **D-03 Cross-organization isolation checks (CS-08, 404)** — affects acceptance criteria AC4; test scenarios TS-05-048: checks that another organization's data returns 404 are deferred, because there is no second organization. The cross-**branch** checks (CS-07, 403) and permission checks stay. Implement these checks together with D-01.
<!-- scope-note:end -->













| Field | Value |
|---|---|
| Story ID | US-05-10 |
| Epic | EPIC-05 |
| Priority | P1 |
| Complexity | M |
| Related Requirements | FR-05-027, FR-05-028, FR-05-029, FR-05-030, FR-05-055 |
| Related Business Rules | BR-05-012, BR-G-16, BR-G-28 |
| Dependencies | US-05-09, US-05-01 |

## User Story
As a Branch Manager or Inventory Staff member, I want to submit, approve, and reject a purchase order, so that supplier stock and balances are traceable and accurate.

## Business Value
Supports SPEC-05's V1 procure-to-pay scope while preserving branch-level inventory and financial traceability.

## Preconditions
- Source records, settings, permissions, and integration contracts required by FR-05-027, FR-05-028, FR-05-029, FR-05-030, FR-05-055 exist.
- PostgreSQL Row-Level Security is enabled from MVP; every request is scoped by organization and, where applicable, branch.

## Acceptance Criteria
### US-05-10-AC1: Successful result
- **Given** Threshold, review, credit and audit
- **When** A Draft PO totals EGP 1,200.00; branch PurchaseOrderApprovalThreshold is EGP 1,000.00, supplier outstanding balance EGP 400.00, open approved PO value EGP 500.00, credit limit EGP 2,000.00
- **Then** submit moves it to Submitted, notifies approvers, and a different approver can approve; credit calculation is EGP 2,100.00 and Warn requires acknowledgement; audit records submit and approval.

### US-05-10-AC2: Validation and negative case
- **Given** The PO creator cannot approve it (403 PROCUREMENT.SELF_APPROVAL_NOT_ALLOWED); Block mode above credit limit returns 422 PROCUREMENT.CREDIT_LIMIT_EXCEEDED
- **When** the system validates the request at the required state transition
- **Then** the specified error is returned and no partial stock, ledger, prescription, or document change remains.

### US-05-10-AC3: Permission denied
- **Given** procurement.purchase-orders.read lacks the required permission or is assigned only to another Branch
- **When** the user calls the branch-scoped endpoint
- **Then** the response is 403 `IDENTITY.PERMISSION_DENIED` or `IDENTITY.BRANCH_ACCESS_DENIED`; no protected data or change is returned. (amended 2026-12-24: common error codes)

### US-05-10-AC4: Organization isolation
- **Given** the requested record belongs to another Organization
- **When** the caller requests the record by id
- **Then** the response is 404 `COMMON.NOT_FOUND` and discloses no record data (CS-08).

## Validation Rules
- Apply SPEC-05 validation rules for FR-05-027, FR-05-028, FR-05-029, FR-05-030, FR-05-055; quantities use integer packs or base units as stated per field.

## Authorization Rules
- Require procurement.purchase-orders.read.
- Backend enforces token organization and branch assignment; RLS is not replaced by UI filtering.

## Error Scenarios
| Scenario | Expected result (HTTP status + error code) |
|---|---|
| Invalid input / prohibited state | 400 `COMMON.VALIDATION_FAILED` or the specific validation code listed in FR-05-027, FR-05-028, FR-05-029, FR-05-030, FR-05-055 |
| Missing permission or branch assignment | 403 `IDENTITY.PERMISSION_DENIED` or `IDENTITY.BRANCH_ACCESS_DENIED` |
| Record belongs to another Organization | 404 `COMMON.NOT_FOUND` |
| Inventory allocation lock exceeds 3 s | 503 `COMMON.LOCK_TIMEOUT` (where inventory allocation is invoked)

## Edge Cases
- Monetary values use decimal arithmetic and BR-G-18 rounding; base-unit quantities remain integers.
- Duplicate posting requests use the required Idempotency-Key behavior and never duplicate ledger, stock, or sequence effects.

## Testing Notes
| Test ID | Type | Scenario | Covers |
|---|---|---|---|
| TS-05-045 | Integration | Reference behavior and exact values for FR-05-027, FR-05-028, FR-05-029, FR-05-030, FR-05-055 | US-05-10-AC1 |
| TS-05-046 | Integration | Negative validation path, no partial effect; COMMON.VALIDATION_FAILED | US-05-10-AC2 |
| TS-05-047 | Security | Missing permission and cross-branch access return 403 (CS-07) | US-05-10-AC3 |
| TS-05-048 | Security | Cross-organization id returns 404 without data (CS-08) | US-05-10-AC4 |

