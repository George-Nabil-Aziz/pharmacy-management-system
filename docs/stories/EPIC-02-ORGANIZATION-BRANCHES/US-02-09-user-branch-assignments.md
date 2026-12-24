# US-02-09: Manage User Branch Scope and Assignments









<!-- scope-note:start -->
> **Scope note (single-pharmacy decision, 2026-11-11):** the following deferred items touch this story. The acceptance criteria stay as written and are implemented when the item is added back (see [DEFERRED-SCOPE.md](../../roadmap/DEFERRED-SCOPE.md)).
>
> - **D-03 Cross-organization isolation checks (CS-08, 404)** — affects acceptance criteria AC7; test scenarios TS-02-052: checks that another organization's data returns 404 are deferred, because there is no second organization. The cross-**branch** checks (CS-07, 403) and permission checks stay. Implement these checks together with D-01.
> - **D-17 Single branch (decided 2026-11-11)** — the pharmacy has ONE branch: stock transfers between branches, multi-branch stock visibility and rebalancing, branch deactivation, transfer policy and organization-level (cross-branch) reporting are deferred. `branch_id` stays on every branch-scoped table and branch authorization stays in the code (one branch), so several branches can be added back later.
<!-- scope-note:end -->













| Field | Value |
|---|---|
| Story ID | US-02-09 |
| Epic | EPIC-02 |
| Priority | P0 |
| Complexity | M |
| Related Requirements | FR-02-016, FR-02-026, FR-02-027, FR-02-028 |
| Related Business Rules | BR-G-17, BR-02-008, BR-02-009, BR-02-010 |
| Dependencies | US-02-06, EPIC-01 user management stories |

## User Story
As an Owner or Branch Manager, I want to assign employees to the branches where they work and set their default branch so that each employee acts only in their branches.

## Business Value
Branch scope is the second dimension of every authorization decision (§5.3 of the conventions).

## Preconditions
- Target user exists in the caller's organization (SPEC-01).

## Acceptance Criteria

### US-02-09-AC1: Owner assigns branches and default
- **Given** an Owner and a Pharmacist user with no assignments
- **When** the Owner calls `PUT /api/v1/users/{userId}/branches` with `{ "branches": [{ "branchId": CAI01, "isDefault": true }, { "branchId": ALX02, "isDefault": false }] }` and `If-Match`
- **Then** the response is 200, both assignments exist with `IsDefault` true only for CAI01, and audit entry `ORG.BRANCH_ASSIGNMENT_CHANGED` contains the access before and after. (amended 2026-12-24: SPEC-01 endpoints and codes)

### US-02-09-AC2: Effective within 5 seconds without re-login
- **Given** the Pharmacist is logged in with a token issued before AC1
- **When** they call `GET /api/v1/branches/{ALX02}/...` 5 seconds after the change commits
- **Then** the call is authorized (no 403 for scope); after removal of ALX02 the same call returns 403 within 5 seconds.

### US-02-09-AC3: My branches
- **Given** the Pharmacist from AC1
- **When** they call `GET /api/v1/auth/me` (amended 2026-12-24: there is no separate `/me/branches`)
- **Then** they receive CAI01 (`isDefault: true`) and ALX02, each with code, name, and time zone; `Inactive` branches are excluded.

### US-02-09-AC4: Manager limited to own scope
- **Given** a Manager assigned only to CAI01 holding `org.branch-assignments.manage`
- **When** they assign a user to ALX02, or set `allBranches = true` (`PUT /users/{userId}/scope`), or change an Owner's assignments
- **Then** they return 403 `IDENTITY.USER_OUTSIDE_SCOPE`, 403 `IDENTITY.PRIVILEGE_ESCALATION` and 403 `IDENTITY.USER_OUTSIDE_SCOPE`, and nothing changes. (amended 2026-12-24)

### US-02-09-AC5: Invalid assignment sets rejected
- **Given** an Owner
- **When** they submit an `Inactive` branch, an empty list with `AssignedBranches`, or a default not in the list
- **Then** the response is 400 `COMMON.VALIDATION_FAILED` with `IDENTITY.BRANCH_INVALID`, `IDENTITY.BRANCH_ASSIGNMENT_REQUIRED` or `IDENTITY.DEFAULT_BRANCH_INVALID`. (amended 2026-12-24: common error codes)

### US-02-09-AC6: Owner scope fixed
- **Given** a user holding the `OWNER` role
- **When** another Owner submits `allBranches = false` for them
- **Then** the response is 422 `ORG.OWNER_SCOPE_FIXED`. (amended 2026-12-24: common error codes)

### US-02-09-AC7: Permission denied and cross-organization user
- **Given** a Cashier, and separately an Org A Owner targeting an Org B user id
- **When** each calls `PUT /api/v1/users/{userId}/branches`
- **Then** the Cashier receives 403 `IDENTITY.PERMISSION_DENIED` and the Org A Owner receives 404 `IDENTITY.USER_NOT_FOUND`. (amended 2026-12-24: common error codes)

## Validation Rules
- VR-02-017, VR-02-018, VR-02-019; `If-Match` required.

## Authorization Rules
- View: `identity.users.read`. Change: `org.branch-assignments.manage`, constrained by BR-02-009.

## Error Scenarios
| Scenario | Expected result (HTTP status + error code) |
|---|---|
| Manager exceeds own scope | 403 `IDENTITY.USER_OUTSIDE_SCOPE` / `IDENTITY.PRIVILEGE_ESCALATION` |
| Unknown or foreign branch in set | 404 `ORG.BRANCH_NOT_FOUND` |
| Inactive or repeated branch in set | 400 `COMMON.VALIDATION_FAILED` with `IDENTITY.BRANCH_INVALID` |
| Empty set / bad default | 400 `COMMON.VALIDATION_FAILED` with `IDENTITY.BRANCH_ASSIGNMENT_REQUIRED` / `IDENTITY.DEFAULT_BRANCH_INVALID` |
| Owner scope change | 422 `ORG.OWNER_SCOPE_FIXED` |
| No permission | 403 `IDENTITY.PERMISSION_DENIED` |
| User of another organization | 404 `IDENTITY.USER_NOT_FOUND` |
| Stale ETag | 412 `COMMON.CONCURRENCY_CONFLICT` |

## Edge Cases
- Setting organization-wide scope keeps the assignment rows: they matter for the default branch and apply again when the scope is taken away. New branches are automatically in scope.
- A Manager may change assignments only when all of the user's branches are in the Manager's scope (BR-01-013, amended 2026-12-24).
- A user whose only branch becomes `Inactive` gets an empty branch list in `/auth/me` (BR-02-010).

## Testing Notes
| Test ID | Type | Scenario | Covers |
|---|---|---|---|
| TS-02-047 | Integration | Assign two branches with default, audit before/after | US-02-09-AC1 |
| TS-02-048 | Integration | Scope change effective ≤ 5 s on existing token (grant and revoke) | US-02-09-AC2 |
| TS-02-049 | API | `/me/branches` content and exclusion of inactive | US-02-09-AC3 |
| TS-02-050 | API | Manager scope limits → 403 `ORG.ASSIGNMENT_OUT_OF_SCOPE` | US-02-09-AC4 |
| TS-02-051 | API | Invalid sets and Owner scope fixed → 422 | US-02-09-AC5, US-02-09-AC6 |
| TS-02-052 | API (CS-08) | Cashier 403; Org B user id → 404 | US-02-09-AC7 |
