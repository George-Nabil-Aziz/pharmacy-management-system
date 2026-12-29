# US-08-19: Prescription Refills









<!-- scope-note:start -->
> **Scope note (single-pharmacy decision, 2026-11-11):** the following deferred items touch this story. The acceptance criteria stay as written and are implemented when the item is added back (see [DEFERRED-SCOPE.md](../../roadmap/DEFERRED-SCOPE.md)).
>
> - **D-02 PostgreSQL row-level security (RLS)** — affects preconditions, rules or notes: RLS is not enabled in the first release; every query filters on `organization_id`, taken from the signed-in user, and the column stays on every table. Added back with D-02 before a second organization is onboarded.
> - **D-03 Cross-organization isolation checks (CS-08, 404)** — affects acceptance criteria AC4; test scenarios TS-08-110: checks that another organization's data returns 404 are deferred, because there is no second organization. The cross-**branch** checks (CS-07, 403) and permission checks stay. Implement these checks together with D-01.
<!-- scope-note:end -->













| Field | Value |
|---|---|
| Story ID | US-08-19 |
| Epic | EPIC-08 |
| Priority | P2 |
| Complexity | M |
| Related Requirements | FR-08-045 |
| Related Business Rules | BR-08-001, BR-G-15, BR-G-16 |
| Dependencies | US-08-12, US-08-01 |

## User Story
As a Pharmacist, I want to start an allowed refill on a fully dispensed prescription so that each fill has separately tracked remaining quantities.

## Business Value
Adds the SPEC-08 post-MVP capability without weakening pharmacist verification or patient-data safeguards.

## Preconditions
- Source records, settings, permissions, and integration contracts required by FR-08-045 exist.
- PostgreSQL Row-Level Security is enabled from MVP; every request is scoped by organization and, where applicable, branch.
- OCR and interaction provider toggles default OFF; external processing requires configured providers and review under REG-04/REG-09/REG-10.

## Acceptance Criteria
### US-08-19-AC1: Successful result
- **Given** Refill limits and fill reset
- **When** AllowPrescriptionRefills=ON, Verified prescription expires 2026-12-09, RefillsAllowed=2, RefillsUsed=0, active item prescribed 30 base units and fully dispensed
- **Then** verifier starts refill: status Verified, RefillsUsed=1, CurrentFillNumber=1, remaining resets to 30; audit and history record action.

### US-08-19-AC2: Validation and negative case
- **Given** OFF, non-FullyDispensed, expired, RefillsUsed=RefillsAllowed (2), or a prescription with a controlled medicine is rejected and quantities unchanged (amended 2026-12-29: controlled medicines, safe choice until REG-01 and REG-02 are answered)
- **When** the system validates the request at the required state transition
- **Then** the specified error is returned and no partial stock, ledger, prescription, or document change remains.

### US-08-19-AC3: Permission denied
- **Given** prescriptions.prescriptions.verify lacks the required permission or is assigned only to another Branch
- **When** the user calls the branch-scoped endpoint
- **Then** the response is 403 `IDENTITY.PERMISSION_DENIED` or `IDENTITY.BRANCH_ACCESS_DENIED`; no protected data or change is returned. (amended 2026-12-24: common error codes)

### US-08-19-AC4: Organization isolation
- **Given** the requested record belongs to another Organization
- **When** the caller requests the record by id
- **Then** the response is 404 `PRESCRIPTIONS.NOT_FOUND` and discloses no record data (CS-08).

## Validation Rules
- Apply SPEC-08 validation rules for FR-08-045; all dispensing quantities are integers in base units.
- OCR output is suggestion-only (BR-G-14); interaction information is decision support only and must come from a configured licensed source (REG-09).

## Authorization Rules
- Require prescriptions.prescriptions.verify.
- Backend enforces token organization and branch assignment; RLS is not replaced by UI filtering.

## Error Scenarios
| Scenario | Expected result (HTTP status + error code) |
|---|---|
| Not fully dispensed | 409 `PRESCRIPTIONS.INVALID_STATUS_TRANSITION` (amended 2026-12-29: 409 as everywhere in the module) |
| Setting OFF / no refill left / past the last valid day / controlled medicine | 422 `PRESCRIPTIONS.REFILLS_DISABLED` / `NO_REFILLS_REMAINING` / `EXPIRED` / `REFILL_CONTROLLED` |
| Missing permission or branch assignment | 403 `IDENTITY.PERMISSION_DENIED` or `IDENTITY.BRANCH_ACCESS_DENIED` |
| Record belongs to another Organization | 404 `PRESCRIPTIONS.NOT_FOUND` |

## Edge Cases
- A void of a sale of an earlier fill changes only the records of that fill (2026-12-29).
- Any failed sale/dispensing validation rolls back the complete sale operation per BR-G-19.
- No patient clinical text is written to logs; provider test adapters use synthetic data only.

## Testing Notes
| Test ID | Type | Scenario | Covers |
|---|---|---|---|
| TS-08-107 | Integration | Reference behavior and exact values for FR-08-045 | US-08-19-AC1 |
| TS-08-108 | Integration | Negative validation path, no partial effect; PRESCRIPTIONS.INVALID_STATUS_TRANSITION | US-08-19-AC2 |
| TS-08-109 | Security | Missing permission and cross-branch access return 403 (CS-07) | US-08-19-AC3 |
| TS-08-110 | Security | Cross-organization id returns 404 without data (CS-08) | US-08-19-AC4 |

