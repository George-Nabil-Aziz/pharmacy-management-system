# US-05-23: Supplier Performance Metrics









<!-- scope-note:start -->
> **Scope note (single-pharmacy decision, 2026-11-11):** the following deferred items touch this story. The acceptance criteria stay as written and are implemented when the item is added back (see [DEFERRED-SCOPE.md](../../roadmap/DEFERRED-SCOPE.md)).
>
> - **D-02 PostgreSQL row-level security (RLS)** — affects preconditions, rules or notes: RLS is not enabled in the first release; every query filters on `organization_id`, taken from the signed-in user, and the column stays on every table. Added back with D-02 before a second organization is onboarded.
> - **D-03 Cross-organization isolation checks (CS-08, 404)** — affects acceptance criteria AC4; test scenarios TS-05-100: checks that another organization's data returns 404 are deferred, because there is no second organization. The cross-**branch** checks (CS-07, 403) and permission checks stay. Implement these checks together with D-01.
<!-- scope-note:end -->













| Field | Value |
|---|---|
| Story ID | US-05-23 |
| Epic | EPIC-05 |
| Priority | P2 |
| Complexity | M |
| Related Requirements | FR-05-053 |
| Related Business Rules | BR-G-18, BR-G-23 |
| Dependencies | US-05-08, US-05-12, US-05-17 |

## User Story
As an Owner or Manager, I want supplier delivery, fill, price variance, and return metrics for a period so that I can compare supplier performance using posted records.

## Business Value
Supports SPEC-05's Future procure-to-pay scope while preserving branch-level inventory and financial traceability.

## Preconditions
- Source records, settings, permissions, and integration contracts required by FR-05-053 exist.
- PostgreSQL Row-Level Security is enabled from MVP; every request is scoped by organization and, where applicable, branch.

## Acceptance Criteria
### US-05-23-AC1: Successful result
- **Given** Performance metric formulas
- **When** Supplier S1 has two eligible POs: first receipt 2 days late, second on time; ordered 10 packs, received 8 and 10; receipt net values EGP 800.00 and EGP 1,000.00; returns EGP 90.00
- **Then** on-time delivery 50.0%; fill rate 90.0%; return rate 5.0%; price variance uses weighted formula and displays 1 decimal; only POs with expected date and >=1 receipt count for on-time. (amended 2026-12-29: the date of a receipt is the delivery date on it; an order that is not due and has no goods does not count for the fill rate)

### US-05-23-AC2: Validation and negative case
- **Given** no eligible receipts returns null/zero according to report contract and does not divide by zero; reversed receipts excluded
- **When** the system validates the request at the required state transition
- **Then** the specified error is returned and no partial stock, ledger, prescription, or document change remains.

### US-05-23-AC3: Permission denied
- **Given** procurement.purchase-orders.read lacks the required permission or is assigned only to another Branch
- **When** the user calls the branch-scoped endpoint
- **Then** the response is 403 `IDENTITY.PERMISSION_DENIED` or `IDENTITY.BRANCH_ACCESS_DENIED`; no protected data or change is returned. (amended 2026-12-24: common error codes)

### US-05-23-AC4: Organization isolation
- **Given** the requested record belongs to another Organization
- **When** the caller requests the record by id
- **Then** the response is 404 `COMMON.NOT_FOUND` and discloses no record data (CS-08).

## Validation Rules
- Apply SPEC-05 validation rules for FR-05-053; quantities use integer packs or base units as stated per field.

## Authorization Rules
- Require procurement.purchase-orders.read.
- Backend enforces token organization and branch assignment; RLS is not replaced by UI filtering.

## Error Scenarios
| Scenario | Expected result (HTTP status + error code) |
|---|---|
| Invalid input / prohibited state | 400 `COMMON.VALIDATION_FAILED` or the specific validation code listed in FR-05-053 |
| Missing permission or branch assignment | 403 `IDENTITY.PERMISSION_DENIED` or `IDENTITY.BRANCH_ACCESS_DENIED` |
| Record belongs to another Organization | 404 `COMMON.NOT_FOUND` |
| Inventory allocation lock exceeds 3 s | 503 `COMMON.LOCK_TIMEOUT` (where inventory allocation is invoked)

## Edge Cases
- Monetary values use decimal arithmetic and BR-G-18 rounding; base-unit quantities remain integers.
- Duplicate posting requests use the required Idempotency-Key behavior and never duplicate ledger, stock, or sequence effects.

## Testing Notes
| Test ID | Type | Scenario | Covers |
|---|---|---|---|
| TS-05-097 | Integration | Reference behavior and exact values for FR-05-053 | US-05-23-AC1 |
| TS-05-098 | Integration | Negative validation path, no partial effect; COMMON.VALIDATION_FAILED | US-05-23-AC2 |
| TS-05-099 | Security | Missing permission and cross-branch access return 403 (CS-07) | US-05-23-AC3 |
| TS-05-100 | Security | Cross-organization id returns 404 without data (CS-08) | US-05-23-AC4 |

