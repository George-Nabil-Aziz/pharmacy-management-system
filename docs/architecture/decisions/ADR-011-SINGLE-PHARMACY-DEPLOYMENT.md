# ADR-011: Single-Pharmacy Deployment Without Containers

| Field | Value |
|---|---|
| Status | Accepted |
| Date | 2026-11-11 |
| Decision owner | Product owner |
| Amends | ADR-002 (multi-tenancy), ADR-006 (file storage), ADR-007 (background jobs), ADR-008 (audit), ADR-005 (key rotation) |
| Related | [DEFERRED-SCOPE.md](../../roadmap/DEFERRED-SCOPE.md) |

## 1. Context

The architecture was designed for one pharmacy, a chain, and a future SaaS model. The product owner decided that the first release serves **one pharmacy** and wants a much smaller build. Docker is not installed on the development machine and is not needed to run one pharmacy. The first release must stay cheap to build, but must not make a later multi-pharmacy or multi-server system expensive.

## 2. Decision Drivers

- Reduce implementation effort and the number of moving parts.
- Keep the later cost of adding multi-pharmacy support low.
- Keep inventory correctness, FEFO, atomic sales, and basic security unchanged.
- Run on a normal Windows or Linux machine with PostgreSQL installed.

## 3. Considered Options

| Option | Pros | Cons |
|---|---|---|
| A. Keep the full design (multi-tenant, RLS, containers) | Ready for SaaS | Largest scope; Docker needed; most of it unused by one pharmacy |
| **B. Single organization with `organization_id` kept, no RLS, no containers (chosen)** | Small; later multi-tenancy is a configuration plus RLS migration, not a rewrite | Isolation tests and RLS must be added before a second business is onboarded |
| C. Remove `organization_id` entirely | Smallest schema | Adding tenancy later means altering every table and every query; expensive |

## 4. Decision

1. The system runs **one organization**. The bootstrap command (US-02-04) creates it. `organization_id uuid NOT NULL` stays on every table that carried it and is filled from the configured organization. The EF Core global query filter on `OrganizationId` stays (it is cheap and keeps the code path ready).
2. **PostgreSQL RLS is deferred** (DEFERRED-SCOPE D-02). This supersedes the 2026-11-10 amendment that enabled RLS from the MVP. RLS and the cross-organization isolation suite (D-03) must be added **before** a second organization is onboarded (D-01).
3. **No Docker.** PostgreSQL 17 is installed directly. Integration tests use a configured connection string and a test database created and dropped by the test fixture. The fixture is the only place that would change to adopt Testcontainers later (D-05).
4. File storage uses a private server folder behind `IFileStorage` (D-06). Jobs run as hosted `BackgroundService` classes (D-15). Events are published in-process through an interface (D-13). One signing key is configured (D-12). The audit log is append-only without the hash chain (D-11).
5. Everything not required by one pharmacy is registered in DEFERRED-SCOPE with its add-back procedure.

## 5. Consequences

**Positive:** a much smaller first release; no container tooling; everything runs on one machine.

**Negative:**
- Tenant isolation rests on the application-level filter alone until D-02/D-03 are done, which is acceptable only while there is a single organization.
- Tests depend on a locally installed PostgreSQL; CI must provide one.
- Several security hardening items are postponed (hash chain, MFA, key rotation, external penetration test). Risk R-26 records the go-live implication.

## 6. Risks and Mitigations

| Risk | Mitigation |
|---|---|
| Someone onboards a second organization without RLS | Release checklist item: second organization requires D-01, D-02, D-03 complete; the bootstrap command refuses to create a second organization until a configuration flag `MultiOrganization.Enabled` is set |
| `organization_id` handling drifts (column filled inconsistently) | Architecture test: every entity that has the column is covered by the global filter |
| Test database setup differs between machines | The fixture reads the connection string from configuration and creates a unique database name per test run |

## 7. Revisit Triggers

A second pharmacy business wants to use the system; the system must run on more than one server; the owner needs tamper evidence or MFA; load grows beyond one server.

## 8. Related Documents

DEFERRED-SCOPE.md; ADR-002; ADR-006; ADR-007; ADR-008; SPEC-02 OD-02-12; DEPLOYMENT-ARCHITECTURE; MASTER-TEST-STRATEGY.
