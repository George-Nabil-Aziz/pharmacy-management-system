# US-10-25: Organization Data Export









<!-- scope-note:start -->
> **Scope note (single-pharmacy decision, 2026-11-11):** the following deferred items touch this story. The acceptance criteria stay as written and are implemented when the item is added back (see [DEFERRED-SCOPE.md](../../roadmap/DEFERRED-SCOPE.md)).
>
> - **D-01 Multiple organizations / platform administration** — affects preconditions, rules or notes: only one organization exists in the first release (created by the bootstrap command); platform administration, support grants, self-signup and per-organization export are added back with D-01.
> - **D-02 PostgreSQL row-level security (RLS)** — affects preconditions, rules or notes: RLS is not enabled in the first release; every query filters on `organization_id`, taken from the signed-in user, and the column stays on every table. Added back with D-02 before a second organization is onboarded.
> - **D-03 Cross-organization isolation checks (CS-08, 404)** — affects acceptance criteria AC4; test scenarios TS-10-121: checks that another organization's data returns 404 are deferred, because there is no second organization. The cross-**branch** checks (CS-07, 403) and permission checks stay. Implement these checks together with D-01.
<!-- scope-note:end -->





> **Status: Deferred (single-pharmacy scope, 2026-11-11)** — Per-organization data export is needed only with more than one organization. See [DEFERRED-SCOPE.md](../../roadmap/DEFERRED-SCOPE.md) D-01. The story content below is unchanged and will be implemented when the item is added back.









| Field | Value |
|---|---|
| Story ID | US-10-25 |
| Epic | EPIC-10 |
| Priority | P3 |
| Complexity | L |
| Related Requirements | FR-10-055 |
| Related Business Rules | BR-G-16, BR-G-17 |
| Dependencies | US-10-04, US-10-05 |

## User Story
As an authorized pharmacy staff member, I want organization data export, so that I can use correct, traceable, and access-controlled results.

## Business Value
Delivers the capability defined by FR-10-055 with scoped results and measurable outcomes.

## Preconditions
- Source entities and settings required by FR-10-055 exist.
- PostgreSQL Row-Level Security is enabled from MVP; organization and branch claims are available.

## Acceptance Criteria
### US-10-25-AC1: Required behavior and boundaries
- **Given** Given source events/records matching the required rules in FR-10-055, with one item deliberately outside the effective scope.
- **When** an authorized caller uses the capability for the scope defined by FR-10-055
- **Then** the system applies each requirement in FR-10-055; monetary values, where present, use decimal arithmetic and 2-decimal AwayFromZero rounding. No out-of-scope row contributes to returned totals.

### US-10-25-AC2: Invalid or prohibited input (negative)
- **Given** a caller submits an unsupported value, exceeds a stated limit, or attempts a prohibited transition in FR-10-055
- **When** the request is processed
- **Then** the request is rejected with the spec-defined validation error and no partial business change is committed.

### US-10-25-AC3: Permission denied
- **Given** a caller lacks `settings.data-export.manage` or is assigned to a different branch in the same organization
- **When** they request or change this capability
- **Then** the API returns 403 `IDENTITY.PERMISSION_DENIED` or `IDENTITY.BRANCH_ACCESS_DENIED` and returns no restricted data. (amended 2026-12-24: common error codes)

### US-10-25-AC4: Cross-organization isolation
- **Given** the requested organization-owned resource belongs to another organization
- **When** the caller requests it
- **Then** the API returns 404 `COMMON.NOT_FOUND` with no existence or data disclosure (CS-08).

## Validation Rules
- Enforce supported values, thresholds, date boundaries, and state transitions stated in FR-10-055.
- Validate before persistence; failed validation produces no partial write.

## Authorization Rules
- Require settings.data-export.manage.
- Enforce token organization and branch assignment in backend queries and PostgreSQL Row-Level Security; cross-branch access returns 403 and cross-organization access returns 404.

## Error Scenarios
| Scenario | Expected result (HTTP status + error code) |
|---|---|
| Invalid value / forbidden transition defined by FR-10-055 | 400 `SETTINGS.INVALID_VALUE` for invalid setting values, or the applicable `COMMON.VALIDATION_FAILED` code defined in SPEC-10 |
| Missing permission or branch assignment | 403 `IDENTITY.PERMISSION_DENIED` or `IDENTITY.BRANCH_ACCESS_DENIED` |
| Resource belongs to another organization | 404 `COMMON.NOT_FOUND` |
| Stale `If-Match`, when applicable | 412 `COMMON.CONCURRENCY_CONFLICT` |

## Edge Cases
- Empty result sets return no rows and correctly defined zero totals.
- Concurrent duplicate event delivery is deduplicated when the FR requires idempotency.
- Business-date calculations use the branch time zone; immutable ledgers are corrected by compensating entries.
- No unsupported compliance claim is made; applicable review remains under the cited REG items.

## Testing Notes
| Test ID | Type | Scenario | Covers |
|---|---|---|---|
| TS-10-118 | Integration | Reference values/required behavior and reconciliation (FR-10-055) | US-10-25-AC1 |
| TS-10-119 | API | Negative validation boundary causes no partial effect; spec-defined error (SETTINGS.INVALID_VALUE) | US-10-25-AC2 |
| TS-10-120 | Security | Missing permission and branch mismatch return 403 (CS-07) | US-10-25-AC3 |
| TS-10-121 | Security | Other organization returns 404 and no data (CS-08) | US-10-25-AC4 |

