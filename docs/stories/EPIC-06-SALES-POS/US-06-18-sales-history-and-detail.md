# US-06-18: Sales History Search and Sale Detail









<!-- scope-note:start -->
> **Scope note (single-pharmacy decision, 2026-11-11):** the following deferred items touch this story. The acceptance criteria stay as written and are implemented when the item is added back (see [DEFERRED-SCOPE.md](../../roadmap/DEFERRED-SCOPE.md)).
>
> - **D-03 Cross-organization isolation checks (CS-08, 404)** — affects acceptance criteria AC5; test scenarios TS-06-108: checks that another organization's data returns 404 are deferred, because there is no second organization. The cross-**branch** checks (CS-07, 403) and permission checks stay. Implement these checks together with D-01.
<!-- scope-note:end -->













| Field | Value |
|---|---|
| Story ID | US-06-18 |
| Epic | EPIC-06 |
| Priority | P1 |
| Complexity | M |
| Related Requirements | FR-06-041, FR-06-042 |
| Related Business Rules | BR-06-016, BR-06-029 |
| Dependencies | US-06-12 |

## User Story
As a branch manager, I want to search past sales and open a sale's full detail so that I can answer customer questions, process returns, and investigate discrepancies.

## Business Value
Sales lookup is required for returns, reprints, audits, and recall tracing (which customer received which batch).

## Preconditions
- Completed sales exist; user holds `sales.sales.read`.

## Acceptance Criteria
### US-06-18-AC1: Search with filters
- **Given** 1,000 sales in branch A over 3 months
- **When** the user calls `GET /branches/{A}/sales?from=2026-10-01&to=2026-10-31&paymentMethod=Card&status=Completed&page=1&pageSize=25`
- **Then** the response is 200 with `{ items, page, pageSize, totalCount }` containing only October card-paid completed sales sorted by completion time descending

### US-06-18-AC2: Search by invoice number, medicine, patient, cashier
- **Given** sale `CAI01-INV-2026-000123` contains Medicine A, patient P, cashier C
- **When** the user filters by `invoiceNumber`, `medicineId`, `patientId`, or `cashierUserId`
- **Then** each result set includes the sale

### US-06-18-AC3: Detail with allocations; costs hidden without permission
- **Given** the §7.2 sale
- **When** a cashier (no `sales.sales.read-cost`) and an accountant (with it) open the detail
- **Then** both see lines, allocations (batch number, expiry, quantity), payments, change, returns, voids, prints; only the accountant's response contains `unitCost`, `cogs`, and `grossProfit` fields (omitted, not null, for the cashier)

### US-06-18-AC4: Invalid range
- **Given** a search
- **When** the date range exceeds 366 days or `pageSize` is 101
- **Then** the response is 400 `COMMON.VALIDATION_FAILED`

### US-06-18-AC5: Permission and isolation
- **Given** a user without `sales.sales.read`, a user unassigned to branch A, and a sale id belonging to another organization
- **When** they search or open detail
- **Then** 403 `IDENTITY.PERMISSION_DENIED`, 403 `IDENTITY.BRANCH_ACCESS_DENIED` (CS-07), and 404 `COMMON.NOT_FOUND` (CS-08) respectively (amended 2026-12-24: common error codes)

## Validation Rules
- VR-06-043; `sort` ∈ {completedAt, totalAmount, invoiceNumber} with optional `-`.

## Authorization Rules
- `sales.sales.read` + branch; cost fields require `sales.sales.read-cost`.

## Error Scenarios
| Scenario | Expected result (HTTP status + error code) |
|---|---|
| Range > 366 days | 400 `COMMON.VALIDATION_FAILED` |
| No permission / other branch | 403 `IDENTITY.PERMISSION_DENIED` or `IDENTITY.BRANCH_ACCESS_DENIED` |
| Other organization's sale | 404 `COMMON.NOT_FOUND` |

## Edge Cases
- Sale id valid but in another branch of the same organization in the route → 404.
- Search by partial invoice number suffix (`000123`) supported.
- Patient filter does not expose patient medical data.

## Testing Notes
| Test ID | Type | Scenario | Covers |
|---|---|---|---|
| TS-06-104 | Integration | Date/method/status filters, pagination, default sort | US-06-18-AC1 |
| TS-06-105 | Integration | Invoice number, medicine, patient, cashier filters | US-06-18-AC2 |
| TS-06-106 | Security | Cost fields omitted without `sales.sales.read-cost` | US-06-18-AC3 |
| TS-06-107 | Unit | Range and page size validation | US-06-18-AC4 |
| TS-06-108 | Security | 403 permission, CS-07 cross-branch 403, CS-08 cross-org 404 | US-06-18-AC5 |
| TS-06-109 | Performance | Search p95 ≤ 500 ms over 500,000 sales / 1 year | US-06-18-AC1 |

**Screen as built (2026-12-24).** Filters: invoice number or its end, dates, cashier (for users who may see users), medicine, payment method, status, and four orders. The filter by patient comes with T-6.3. The API filters by amount are not on the screen.
