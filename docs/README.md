# Pharmacy Management System — Documentation

Software design documents of the Pharmacy Management System (ASP.NET Core .NET 10 modular monolith, React and TypeScript, PostgreSQL 17 or later). Nothing in this folder is application code.

**Status (2026-12-28): the code of the first release is complete.** Every acceptance criterion of the first release is named by a test or deferred by a written decision ([roadmap/STORY-COVERAGE.md](roadmap/STORY-COVERAGE.md)). Before the pharmacy can use it, [operations/GO-LIVE-CHECKLIST.md](operations/GO-LIVE-CHECKLIST.md) must be done: the real server, restore of a backup, devices, trial by the pharmacist and legal answers. V1.1 (purchase orders, supplier invoices, returns, payments and accounts) is built too; the rest of V1 is not started. Short overview of what exists and what comes next: [MASTER-SDD.md](MASTER-SDD.md) §0. To continue the work in a new conversation: [CONTINUE-PROMPT.md](CONTINUE-PROMPT.md).

**How to read:** the specifications and stories describe the required behavior, with `(amended 2026-12-24: …)` where a decision changed it. The architecture documents start with an "As built" section; the rest is the target design. Decisions and their reasons are in [ASSUMPTIONS-AND-OPEN-DECISIONS.md](ASSUMPTIONS-AND-OPEN-DECISIONS.md) §2.

**Scope decision 2026-11-11:** the first release serves **one pharmacy** on a server **without Docker**. Everything removed or simplified is recorded, with add-back steps, in [roadmap/DEFERRED-SCOPE.md](roadmap/DEFERRED-SCOPE.md) and [ADR-011](architecture/decisions/ADR-011-SINGLE-PHARMACY-DEPLOYMENT.md). Decided: single branch (D-17); patients and prescriptions from day one (D-18). No scope questions are open.

## Start here

1. [DOCUMENTATION-CONVENTIONS.md](DOCUMENTATION-CONVENTIONS.md): IDs, terminology, roles, permissions, canonical entities, global rules, templates.
2. [PROJECT-VISION.md](PROJECT-VISION.md), then [MASTER-SDD.md](MASTER-SDD.md).
3. [roadmap/RELEASE-PLAN.md](roadmap/RELEASE-PLAN.md) for MVP / V1 / Future, then [roadmap/IMPLEMENTATION-ROADMAP.md](roadmap/IMPLEMENTATION-ROADMAP.md).
4. [superpowers/plans/2026-11-10-implementation-execution-plan.md](superpowers/plans/2026-11-10-implementation-execution-plan.md) for the task breakdown, and [phase-0-foundation](superpowers/plans/2026-11-10-phase-0-foundation.md) for the first tasks step by step.
5. To write code: [IMPLEMENTATION-CONVENTIONS.md](IMPLEMENTATION-CONVENTIONS.md) and [architecture/SYSTEM-ARCHITECTURE.md](architecture/SYSTEM-ARCHITECTURE.md) §0.
6. To see progress: [roadmap/STORY-COVERAGE.md](roadmap/STORY-COVERAGE.md) (criteria named by a test), [roadmap/SDD-GAPS.md](roadmap/SDD-GAPS.md) (what is missing) and [test-plans/MANUAL-CHECKS.md](test-plans/MANUAL-CHECKS.md) (what a person checks before go-live). Results of security and accessibility: [test-plans/SECURITY-AND-ACCESSIBILITY-RESULTS.md](test-plans/SECURITY-AND-ACCESSIBILITY-RESULTS.md).
7. To teach the staff: [user-guide/README.md](user-guide/README.md) (Arabic, one chapter for each role). `PHARMACY_E2E_GUIDE=1 npm run e2e -- guide --project ar` in `web` makes its pictures again.
8. To run the server: [operations/RUNBOOK.md](operations/RUNBOOK.md) (start, stop, update, restore, faults), [operations/GO-LIVE-CHECKLIST.md](operations/GO-LIVE-CHECKLIST.md) and [operations/RESTORE-PROOF.md](operations/RESTORE-PROOF.md) (evidence). Questions for the owner: [roadmap/OWNER-QUESTIONS-OPS.md](roadmap/OWNER-QUESTIONS-OPS.md).
9. Measured speed against the limits: [test-plans/PERFORMANCE-RESULTS.md](test-plans/PERFORMANCE-RESULTS.md). First stock of a pharmacy: [operations/OPENING-BALANCE-IMPORT.md](operations/OPENING-BALANCE-IMPORT.md).

Original owner inputs are kept unchanged: `1. Project Vision.md`, `2. Master SDD.md`, `3. Specs & Stories Roadmap.md`, `4. Superpowers Workflow Prompt.md`.

## Tooling

| Command (from repo root) | Purpose |
|---|---|
| `node scripts/docs/docs-check.mjs` | Validates required files, spec headings, FR tables, story template, AC/TS IDs, traceability, CS coverage, table integrity, code fences. Exit 1 on errors |
| `node scripts/docs/docs-check.mjs --write` | Also regenerates [REQUIREMENTS.md](REQUIREMENTS.md) and [SPEC-STORY-TRACEABILITY.md](SPEC-STORY-TRACEABILITY.md) |
| `node scripts/docs/gen-release-plan.mjs` | Regenerates the MVP/V1/Future tables in RELEASE-PLAN from story files and README MVP flags |
| `node scripts/docs/gen-registers.mjs` | Regenerates the module open-decision register in ASSUMPTIONS-AND-OPEN-DECISIONS |
| `node scripts/docs/gen-scope-notes.mjs` | Writes the single-pharmacy *Scope note* into every spec (§4.1) and affected story; idempotent |
| `node scripts/docs/gen-test-cases.mjs` | Regenerates the detailed test-case catalog [test-cases/](test-cases/README.md) (one case per TS scenario) from the stories |
| `node scripts/docs/story-coverage.mjs` | Shows which acceptance criteria are named by a test; `--missing` lists those that are not, `--write` regenerates [STORY-COVERAGE.md](roadmap/STORY-COVERAGE.md) |
| `powershell -ExecutionPolicy Bypass -File scripts/server/tests/run-tests.ps1` | Tests the server scripts in one to two minutes. Needs `dotnet build` and tools/db-local, changes nothing on the computer |

## Key numbers (verified by the validation script)

| Metric | Count |
|---|---|
| Specifications | 10 |
| Epics | 10 |
| User stories | 223 (MVP 132 · V1 49 · Future 42) |
| Functional requirements | 509 |
| Business rules | 35 global + 249 module |
| Non-functional requirements | 10 global + 114 module |
| Acceptance criteria (Given/When/Then) | 1,264 |
| Test scenarios / detailed test cases | 1,237 (all 13 critical scenarios covered) — catalog in [test-cases/](test-cases/README.md) |
| ADRs | 11 (ADR-001, 002 and 005 to 010 amended, last on 2026-12-24) |
| Open decisions | 114 module + 8 global (each with a default) |
| Assumptions / risks | 30 / 25 |

## Execution rules for future work

- Never recreate completed files. Run the validation script before and after changes.
- Specifications are authoritative for module behavior. Architecture documents and ADRs must follow them, and any change is recorded as an amendment.
- Product-owner decision of 2026-11-10: PostgreSQL RLS enabled from the MVP — **superseded 2026-11-11** by the single-pharmacy decision (RLS deferred, `organization_id` kept; ADR-011).
- Several agents may work at the same time, each on its own branch ([CONTINUE-PROMPT.md](CONTINUE-PROMPT.md)).

## Progress checklist

### Foundation
- [x] Repository and Superpowers environment inspected
- [x] Conventions & canonical domain reference (incl. 39 spec-added permissions consolidated, §5.2.1)
- [x] PROJECT-VISION, MASTER-SDD, GLOSSARY, ADVANCED-FEATURES
- [x] REGULATORY-CONSIDERATIONS-EGYPT (REG-01…REG-11, questions pack)

### Specifications & stories
- [x] SPEC-01 … SPEC-10 (20 sections each)
- [x] EPIC-01 Identity: 20 stories
- [x] EPIC-02 Organization & Branches: 16 stories
- [x] EPIC-03 Catalog: 19 stories
- [x] EPIC-04 Inventory: 28 stories
- [x] EPIC-05 Procurement: 24 stories
- [x] EPIC-06 Sales/POS: 30 stories
- [x] EPIC-07 Patients: 17 stories
- [x] EPIC-08 Prescriptions: 22 stories
- [x] EPIC-09 Finance: 22 stories
- [x] EPIC-10 Notifications/Audit/Settings: 25 stories

### Architecture
- [x] SYSTEM, DATABASE, API, SECURITY, INVENTORY, DEPLOYMENT architecture
- [x] ADR-001 … ADR-011 (as-built amendments 2026-12-24)
- [x] Consistency review across specs, architecture and ADRs. Resolved 2026-11-10:
  - lock timeout;
  - audit sealing;
  - token claims;
  - rate limits;
  - error prefixes;
  - `ManagerOverride` naming;
  - restock rule;
  - partition key;
  - settings storage and key names;
  - `PricesIncludeTax` scope;
  - discount limits.

### Testing, roadmap, governance
- [x] Test plans: MASTER-TEST-STRATEGY, TEST-DATA, SECURITY, PERFORMANCE, INTEGRATION, E2E
- [x] Test-case catalog: 1,237 detailed cases in `test-cases/` (generated; T0 172 · T1 629 · T2 298 · T3 138)
- [x] IMPLEMENTATION-ROADMAP (Phases 0–9 + V1 increments), RELEASE-PLAN (MVP/V1/Future), DEFINITION-OF-DONE
- [x] ASSUMPTIONS-AND-OPEN-DECISIONS, RISKS-AND-MITIGATIONS
- [x] REQUIREMENTS + SPEC-STORY-TRACEABILITY (generated)
- [x] Final validation: 0 errors, 0 warnings, 0 broken links
- [x] Implementation execution plan (Superpowers `writing-plans`): task index for all phases + step-level Phase 0 plan

### Implementation progress (Phase 0 — see [execution plan](superpowers/plans/2026-11-10-implementation-execution-plan.md))
- [x] T-0.1 solution skeleton, health endpoint, AT-01 architecture test
- [x] T-0.2 Money value object (BR-G-18)
- [x] T-0.3 Result/Error + RFC 9457 Problem Details
- [x] T-0.4 single-organization context + per-instance EF filter on OrganizationId (RLS deferred, ADR-011)
- [x] T-0.5 gapless document numbering — verified on real PostgreSQL (200 parallel postings, 10% rollbacks, no gaps)
- [x] T-0.7 append-only audit writer (same transaction) + in-process domain events (outbox/hash chain deferred)
- [x] T-0.8 frontend shell (i18next ar/en, RTL/LTR, themes, Tailwind)
- [x] T-0.10 business calendar (Cairo business date, expiry, do-not-sell window)
- [x] Local PostgreSQL without Docker: `tools/db-local` (embedded-postgres, port 5434; `npm run start` there)
- [x] T-0.6 idempotency — built with the cash sessions: the record is written in the transaction of the operation
- [x] T-0.9 run/test scripts (`scripts/dev/run.ps1`, `scripts/dev/test-all.ps1`, verified locally) + CI workflow
- [x] T-0.11 logging + redaction + correlation id · T-0.12 background jobs · T-0.13 file storage · T-0.14 settings registry
- [x] T-0.15 frontend API client (typed fetch, problem details → ApiError/field errors, TanStack Query defaults); no OpenAPI document yet

### Implementation progress (modules)
- [x] Identity: sign-in, sessions, passwords, invitations, users, roles, manager override
- [x] Organization, branches, settings, document numbers
- [x] Platform: audit search, notifications, preferences, e-mail queue, jobs
- [x] Catalog with import; suppliers; patients; prescriptions, dispensing and controlled-medicine register
- [x] Stock ledger, batches, FEFO, stock documents and jobs; goods receipts
- [x] POS, cash sessions, receipts, history, voids and returns; reports
- [x] V1.1: purchase orders, supplier invoices, supplier returns, payments, accounts and aging
- [x] V1.2 stocktakes, quarantine and recall
- [x] V1.3 custom roles, two-step sign-in, stronger audit
- [x] V1.4 expenses, more reports, patient history and privacy tools
- [x] V1.4 notification rules, real-time notifications, server health
- [ ] Go-live: [operations/GO-LIVE-CHECKLIST.md](operations/GO-LIVE-CHECKLIST.md)

### Open items
- [x] PostgreSQL for development and tests: bundled (tools/db-local); no install and no Docker needed
- [x] D-17 answered: single branch
- [x] D-18 answered: patients and prescriptions are in the first release
- [ ] Regulatory questions pack (REGULATORY-CONSIDERATIONS-EGYPT §4): owner decided not to send for now
