# US-08-01: Prescription Settings






| Field | Value |
|---|---|
| Story ID | US-08-01 |
| Epic | EPIC-08 |
| Priority | P1 |
| Complexity | S |
| Related Requirements | FR-08-001, FR-08-002, FR-08-003 |
| Related Business Rules | BR-08-003, BR-08-021, BR-G-16 |
| Dependencies | SPEC-10 settings framework, SPEC-02 `OrganizationSettings` |

## User Story
As an Owner, I want to configure prescription validity, attachment limits, and prescription feature toggles so that the prescription workflow matches my organization's policy pending regulatory confirmation.

## Business Value
Validity, attachment rules, and optional features (substitution, refills, OCR, interactions) depend on regulatory outcomes (REG-01, REG-08, REG-09, REG-10). Settings with conservative defaults let the organization adapt without code changes.

## Preconditions
- Organization exists with `OrganizationSettings`.
- Caller is authenticated.

## Acceptance Criteria
### US-08-01-AC1: Defaults are applied
- **Given** a newly created organization
- **When** a signed-in user calls `GET /api/v1/settings/organization` (amended 2026-12-24: one settings API, SPEC-10)
- **Then** the response is 200 with `PrescriptionValidityDays = 30`, `PrescriptionAttachmentMaxSizeMb = 10`, `PrescriptionAttachmentMaxCount = 10`, `RequireAttachmentForVerification = false`, `EnforcePrescriptionForRxOnly = true`, and an `ETag` header. The keys of substitution, refills, OCR and interaction checks are added with their feature.

### US-08-01-AC2: Owner updates settings and change is audited
- **Given** an Owner holding `settings.organization.manage` and the current `ETag`
- **When** the Owner sets `PrescriptionValidityDays = 14` via `PATCH /api/v1/settings/organization` with `If-Match`
- **Then** the response is 200, new prescriptions get `ValidityDays = 14`, prescriptions created earlier keep their snapshotted value, and an `AuditLog` entry records old value 30 and new value 14.

### US-08-01-AC3: Out-of-range values rejected
- **Given** an Owner
- **When** the Owner submits `PrescriptionValidityDays = 0` or `PrescriptionAttachmentMaxSizeMb = 25`
- **Then** the response is 400 `COMMON.VALIDATION_FAILED` with `SETTINGS.INVALID_VALUE` for the offending key in `errors`, and no setting changes. (amended 2026-12-24: SPEC-10 codes)

### US-08-01-AC4: Provider-dependent toggles blocked without provider
- **Given** the deployment has no OCR provider and no drug interaction source configured
- **When** the Owner sets `OcrEnabled = true` or `DrugInteractionChecksEnabled = true`
- **Then** the change is refused and the feature stays off: in the first release the key is unknown (400 `COMMON.VALIDATION_FAILED` with `SETTINGS.UNKNOWN_KEY`); once the feature exists, 422 `PRESCRIPTIONS.PROVIDER_NOT_CONFIGURED`. (amended 2026-12-24)

### US-08-01-AC5: Permission denied
- **Given** a Pharmacist without `settings.organization.manage`
- **When** the Pharmacist calls `PATCH /api/v1/settings/organization`
- **Then** the response is 403 `IDENTITY.PERMISSION_DENIED` and no audit entry for a change is written. (amended 2026-12-24: common error codes)

## Validation Rules
- VR-08-001, VR-08-002, VR-08-003, VR-08-004, VR-08-012 (`If-Match`).

## Authorization Rules
- Read: any signed-in user; update: `settings.organization.manage`. Organization taken from the token.

## Error Scenarios
| Scenario | Expected result (HTTP status + error code) |
|---|---|
| Value out of range | 400 `COMMON.VALIDATION_FAILED` / `SETTINGS.INVALID_VALUE` |
| Enable OCR/interactions in the first release | 400 `COMMON.VALIDATION_FAILED` / `SETTINGS.UNKNOWN_KEY` |
| Stale `If-Match` | 412 `COMMON.CONCURRENCY_CONFLICT` |
| Missing permission | 403 `IDENTITY.PERMISSION_DENIED` |

## Edge Cases
- Reducing `PrescriptionAttachmentMaxCount` below the count on an existing prescription does not remove attachments; it blocks further uploads to that prescription.
- Disabling `AllowPrescriptionRefills` blocks new refill starts; refills already started remain dispensable.

## Testing Notes
| Test ID | Type | Scenario | Covers |
|---|---|---|---|
| TS-08-001 | Integration | Fresh organization returns all default values and ETag | US-08-01-AC1 |
| TS-08-002 | Integration | Update validity to 14; new prescription snapshots 14, old keeps 30; audit old/new values | US-08-01-AC2 |
| TS-08-003 | Unit | Boundary values 0/1/365/366, size 0/1/20/21, threshold 0.49/0.50/0.99/1.00 | US-08-01-AC3 |
| TS-08-004 | Integration | Enable OCR/interactions without provider → 422; Pharmacist PUT → 403 | US-08-01-AC4, US-08-01-AC5 |
