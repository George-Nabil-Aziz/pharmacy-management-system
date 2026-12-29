# Deferred Scope — what is removed from the first release and how to add it back

**Version:** 1.0 (2026-11-11) · **Decision owner:** product owner · **Related:** [ADR-011](../architecture/decisions/ADR-011-SINGLE-PHARMACY-DEPLOYMENT.md) · [RELEASE-PLAN.md](RELEASE-PLAN.md) · [IMPLEMENTATION-ROADMAP.md](IMPLEMENTATION-ROADMAP.md) · [ASSUMPTIONS-AND-OPEN-DECISIONS.md](../ASSUMPTIONS-AND-OPEN-DECISIONS.md)

## 1. Purpose and principle

On 2026-11-11 the product owner reduced the first release to **one pharmacy running on its own server without containers**. Nothing below was deleted from the specifications or stories. Each item is **kept in its spec/story, marked Deferred, and listed here with the exact steps to add it back later**. The first release is built so that every deferred item can be added without rewriting existing code.

**Design rules that keep the door open (apply from the first line of code):**

1. Every table that belonged to a pharmacy keeps `organization_id uuid NOT NULL`, filled with the single configured organization. Do not remove the column and do not hard-code the value in business logic.
2. Stock, sales, and other branch-scoped data keep `branch_id`. Branch authorization remains in the code.
3. File access goes through the `IFileStorage` abstraction; background work goes through small job classes; events go through an in-process publisher interface. Replacing the implementation later must not change callers.
4. No code may depend on Docker. Anything that needs a database uses a configured PostgreSQL connection string.

## 2. Register

Status values: **Added** (built, with the date) · **Deferred** (will be added when the trigger happens) · **Simplified** (a lighter version ships now; the full version is added later).

### A. Multi-pharmacy (SaaS) support

| ID | Item | Status | Ships now instead | Affected stories / docs | Add it back when | How to add it back |
|---|---|---|---|---|---|---|
| D-01 | Multiple organizations (several pharmacy businesses in one system) | Deferred | One organization row created by the bootstrap command (US-02-04); `organization_id` stays on every table | US-02-02, US-02-14, US-02-15, US-02-16, US-01-01 (self-signup), US-01-20 (platform administrator authentication), US-10-25 (organization data export); SPEC-02 OD-02-12; ADR-002 | A second pharmacy business wants to use the system | 1. Resolve `OrganizationId` from the token instead of configuration. 2. Add platform administrator login and organization provisioning screens (US-01-20, US-02-14). 3. Add support access grants (US-02-15, US-02-16). 4. Add D-02 (RLS) and D-03 (isolation tests) **before** onboarding the second business. |
| D-02 | PostgreSQL row-level security (RLS) | Deferred | EF Core global query filter on `OrganizationId` only | US-02-03; ADR-002 (amended 2026-11-11, supersedes the 2026-11-10 RLS-from-MVP amendment); DATABASE-DESIGN §12 | Together with D-01, never later than the second organization | Follow DATABASE-DESIGN §12: add one migration that enables and forces RLS with a policy per table, create the non-owner application role, add the connection interceptor that sets `app.organization_id`, then run the full test suite with RLS on. |
| D-03 | Cross-organization isolation test suite (CS-08, SEC-T-01…08) | Deferred | Not applicable with one organization; CS-07 (cross-branch access) stays. Since 2026-12-25 `OtherOrganizationTests` calls every route with the ids of a second organization; the generated suite with every role, bodies and files is still to be built | US-02-02; SECURITY-TEST-PLAN §4; INTEGRATION-TEST-PLAN §4 | With D-01 | Implement US-02-02 and the SEC-T tests; generate them from the endpoint table as described in SECURITY-TEST-PLAN §4. |
| D-04 | Subscriptions, plans, billing | Deferred (was P3) | Nothing | SPEC-02 (`Subscription` entity), OD-G-08 | A commercial SaaS offer exists | Define pricing, add the `Subscription` entity and platform screens. |

### B. Infrastructure without Docker

| ID | Item | Status | Ships now instead | Affected stories / docs | Add it back when | How to add it back |
|---|---|---|---|---|---|---|
| D-05 | Docker, Docker Compose, Dockerfiles, Testcontainers | Deferred | PostgreSQL 17 or later installed directly on the developer machine and on the pharmacy server; tests run against a configured connection string using a throw-away test database created by the test fixture | Execution plan T-0.9; Phase 0 plan Tasks 0.4–0.9; DEPLOYMENT-ARCHITECTURE; MASTER-TEST-STRATEGY §2/§8; INTEGRATION-TEST-PLAN §2 | More than one server, or a need for repeatable environments | Add Dockerfiles for API and web, a compose file, and replace the connection-string test fixture with Testcontainers (the fixture is the only place that changes). |
| D-06 | MinIO / S3-compatible object storage | Simplified | A private folder on the server behind `IFileStorage`; files are served only through authorized API endpoints (no public URLs) | ADR-006; execution plan T-0.13; US-08-05, US-08-06 | Server disk becomes a concern, or files must be shared across servers | Add an S3 implementation of `IFileStorage` and a one-off copy job; switch by configuration. |
| D-07 | Redis backplane, multiple API instances, load balancer | Deferred | One API instance | DEPLOYMENT-ARCHITECTURE §10 | Load needs more than one server | Follow DEPLOYMENT-ARCHITECTURE §10. |
| D-08 | CI pipeline with container jobs, image publishing, automated deployment | Simplified | A publish script and a manual deployment checklist; CI builds and tests without containers if a hosted runner with PostgreSQL is available | Execution plan T-0.9; DEPLOYMENT-ARCHITECTURE §6 | A team or several environments exist | Add the container stages described in DEPLOYMENT-ARCHITECTURE §6. |

### C. Lighter technical choices

| ID | Item | Status | Ships now instead | Affected stories / docs | Add it back when | How to add it back |
|---|---|---|---|---|---|---|
| D-09 | SignalR real-time notifications | **Added 2026-12-29** | New notifications and the number of unread ones reach open pages at once; without a WebSocket the page asks every 60 seconds. Stock hints and messages about transfers are not built | US-10-12; API-DESIGN §14 | – | Done. More than one instance of the API needs a Redis backplane (D-07). |
| D-10 | Multi-factor authentication (TOTP) | **Added 2026-12-28** | Two-step sign-in, off until a user turns it on or the owner requires it | US-01-18, US-01-19 | – | Done. **Before the system can be reached from outside the pharmacy network, turn on `RequireMfaForOwnerAndManager`.** |
| D-11 | Audit hash chain and verification job | **Added 2026-12-28** | Hash chain, sealing job, nightly and weekly checks, page for the owner. Still open: the external anchor (ADR-008 §4) | US-10-03; ADR-008; SECURITY-TEST-PLAN SEC-L-04 | Anchor: an auditor asks for proof against a database administrator | Anchor: a daily job that copies number and hash to storage that nobody can overwrite. |
| D-12 | Signing-key rotation schedule (90 days, publish-ahead) | Simplified | One signing key in configuration, rotated manually | ADR-005 amendment; SECURITY-ARCHITECTURE | Several clients or compliance demand | Add the key ring and rotation job per ADR-005. |
| D-13 | Transactional outbox and asynchronous integration events | Simplified | Synchronous in-process events (same transaction) through an `IDomainEventPublisher` interface | SYSTEM-ARCHITECTURE §5; execution plan T-0.7 | A module is split out or work must be retried after failure | Add the outbox table and dispatcher behind the same interface. |
| D-14 | OpenTelemetry traces and metrics | Deferred | Structured Serilog logs with correlation id | Execution plan T-0.11; DEPLOYMENT-ARCHITECTURE §8 | Performance investigation needs tracing | Add OpenTelemetry packages and an exporter. |
| D-15 | Hangfire (persistent job server) | Simplified | ASP.NET Core `BackgroundService` jobs (nightly expiry flagging, low-stock scan, reconciliation) that are idempotent and record their last run | ADR-007 (amended 2026-11-11); US-04-15, US-04-16, US-04-18 | Jobs need a dashboard, retries, or several workers | Replace the job host with Hangfire; the job classes stay. |
| D-16 | Load testing (k6), external penetration test, multi-browser E2E, restore drills automation | Simplified | Unit, integration and API tests; one browser (Chromium) E2E for the core journeys; manual UAT; a manual backup-restore test before go-live | PERFORMANCE-TEST-PLAN; SECURITY-TEST-PLAN S9; E2E-TEST-PLAN | Before growth or when the pharmacy handles larger volume | Run the plans as written. **Risk R-26:** go-live without an external penetration test; keep the system on the pharmacy network until one is done. |
| D-21 | Import of medicines: XLSX files (template, file, report) and a persistent background job with progress (decided 2026-12-27) | Simplified | CSV in UTF-8 with comma or semicolon, which Excel saves itself, as for opening balances (decision 2026-12-24). An XLSX file is a compressed archive that needs a library or a reader of its own, with new risks from hostile files, and shows dates and numbers with the same mistakes. The import runs within its request: 20,000 rows take 3 s to check and 36 s to save, of 60 s and 180 s allowed (NFR-03-005) | The XLSX part of US-03-14-AC1 and AC2, "asynchronous" in US-03-15-AC1, the progress in NFR-03-005; FR-03-034, FR-03-035, FR-03-037 | Users cannot manage with CSV, or files need more than about a minute | Add an XLSX reader that returns the same rows as `CsvUpload`. For the job: store the file with `IFileStorage`, add the states `Queued` and `Running` to `catalog.import_jobs`, and run `MedicineImport` from an `IBackgroundJob`. The answer is already a job with its own address |

### D. Features already planned after the MVP (unchanged, listed for completeness)

These stay in the specs and stories and are scheduled in [RELEASE-PLAN.md](RELEASE-PLAN.md) §5 (V1) and §6 (Future): purchasing suggestions and supplier analytics (US-05-22…24; US-05-09…21 were built as V1.1 on 2026-12-28); stock transfers (US-04-19…22, US-04-27, US-04-28, US-02-12; quarantine, recalls and stocktakes, US-04-17 and US-04-23…25, were built on 2026-12-28); catalog export, alternatives, internal barcodes, labels (US-03-13, US-03-16…18; the import US-03-14 and US-03-15 moved into the first release on 2026-12-27); patient history, privacy tools, export, anonymize, merge (US-07-08…17); prescription refills, substitution, labels, OCR, interaction checks (US-08-16…22); loyalty and e-invoice readiness (US-06-28…30); expense workflow, advanced reports, dashboards, analytics, background exports (US-09-02, 04, 06, 09, 11, 12, 14…17, 19…22); notification rules, e-mail/SMS, platform health (US-10-10, 11, 14…16, 24).

### E. Branches and clinical scope

| ID | Item | Status | Ships now instead | Affected stories | Add it back when | How to add it back |
|---|---|---|---|---|---|---|
| D-17 | Several branches (stock transfers, multi-branch visibility and rebalancing, branch deactivation, transfer policy, cross-branch reporting) | **Deferred — decided 2026-11-11: the pharmacy has one branch** | One branch created by the bootstrap command; `branch_id` kept on every branch-scoped table; branch authorization stays in the code (one branch); US-02-09 stays but all users belong to the single branch | US-02-11, US-02-12, US-02-13, US-04-19…22, US-04-27, US-04-28 (moved to Future); SPEC-02, SPEC-04 | A second branch opens | Implement the listed stories in order: US-02-06 (create branches), US-02-12 (transfer policy), US-04-19…22 (transfer workflow, CS-06), US-04-27/28, US-02-13; add the cross-branch tests of SECURITY-TEST-PLAN §5 with real second-branch data. |

### E2. Clinical scope (decided)

| ID | Question | Decision |
|---|---|---|
| D-18 | Are patients and prescriptions required from the first day, or does the pharmacy only sell at first? | **Decided 2026-11-11: included in the first release.** EPIC-07 (patients) and EPIC-08 (prescriptions) MVP stories stay in Phase 6; Rx-only and controlled-medicine enforcement (BR-G-21/22) applies from day one. Nothing is deferred here, so these stories carry no scope note. |

No scope questions are open.

### F. Process decisions

| ID | Item | Status | Note |
|---|---|---|---|
| D-19 | Sending the regulatory questions pack (REGULATORY-CONSIDERATIONS-EGYPT §4) to a lawyer, tax advisor and pharmacist | Not sent (owner decision 2026-11-10) | All REG-xx items stay "Unverified". The configurable defaults in the specs still apply. Release R1 go-live remains gated on the *Blocking for go-live* items in the Regulatory document; the gate is not removed, only postponed. |
| D-20 | Git repository and publishing | Repository created 2026-11-10; the documentation was published once | Later commits are local until the owner asks to publish. |

## 3. Where every item is written

The notes below are generated by `node scripts/docs/gen-scope-notes.mjs` (specs and stories) and `node scripts/docs/gen-test-cases.mjs` (test cases). They are part of the validation run. Counts at 2026-11-11:

| Artifact | Coverage |
|---|---|
| Specifications | **10 of 10** have a section *4.1 Deferred scope* listing, per item, the requirements (FR-xx) that mention it and the first-release behavior |
| User stories | **201 of 223** carry a *Scope note* under the title listing the affected acceptance criteria and test scenarios (the other 22 touch no deferred item). 21 stories also carry a *Status: Deferred* banner |
| Items by story count | D-03 cross-organization checks: 191 · D-02 RLS: 77 · D-13 outbox: 16 · D-01 multi-organization: 15 · D-17 single branch: 11 · D-06 storage: 8 · D-15 Hangfire: 4 · D-09 real-time: 3 · D-12 key rotation: 3 |
| Test cases | **278 of 1,233** are tagged with the deferred item(s) they touch ([test-cases/README.md](../test-cases/README.md)) |
| Architecture, ADRs, test plans, roadmap | 29 documents carry an *Amended 2026-11-11* banner; ADR-011 records the decision |

## 4. Marking convention

- A deferred story file starts with a banner line directly under its title (and every affected story also has a generated *Scope note* between `<!-- scope-note:start -->` and `<!-- scope-note:end -->`; never edit inside those markers): `> **Status: Deferred (single-pharmacy scope, 2026-11-11)** — … See DEFERRED-SCOPE.md D-xx.` (with a relative link to this file) The story content is unchanged.
- The epic README MVP column shows `No (Deferred D-xx)`.
- Deferred items never reuse IDs; when an item is added back, remove the banner, set its release, regenerate the release plan and test cases (`node scripts/docs/gen-release-plan.mjs`, `node scripts/docs/gen-test-cases.mjs`), and update this register's status to **Added** with the date.

## 5. Acceptance criteria outside the first release

MVP stories stay as written, also where a decision takes one criterion out of the first release. This list says which criteria those are, so that [STORY-COVERAGE.md](STORY-COVERAGE.md) can tell them from forgotten ones. **It decides nothing:** a row needs a decision that is already written somewhere else. When an item is added back, remove its criteria here and write their tests. The script reads the ids between the markers.

<!-- BEGIN:CRITERIA -->

| Criteria | Decision | Why it cannot be met now |
|---|---|---|
| US-01-14-AC4, US-02-01-AC3, US-02-01-AC4, US-02-06-AC8, US-02-10-AC2, US-03-01-AC7, US-03-05-AC8, US-03-06-AC10, US-03-07-AC4, US-03-08-AC4, US-10-04-AC6, US-10-09-AC4, US-10-13-AC4, US-10-17-AC4, US-10-18-AC4, US-10-19-AC4, US-10-20-AC4, US-10-21-AC4, US-10-22-AC4, US-10-23-AC4 | D-03 | They need data of a second organization, and there is one |
| US-01-02-AC6, US-02-01-AC7, US-10-02-AC6 | D-01 | There are no platform administrators and no support access |
| US-02-04-AC2, US-02-04-AC4, US-02-04-AC7 | The paragraph "First release" of [US-02-04](../stories/EPIC-02-ORGANIZATION-BRANCHES/US-02-04-provision-organization.md) | The pharmacy is created by a command, not by an endpoint with an invitation and an idempotency key |
| US-02-01-AC5 | D-02, decided by the owner on 2026-12-28 | The database refuses such a row and rolls everything back (composite foreign keys, `TenancyTests`). Only the log event `COMMON.TENANT_MISMATCH` is missing; it comes with row-level security |
| US-02-01-AC6 | D-15 (named by the scope note of the story) | Jobs are not enqueued with an organization; they run for the whole server and take it from the rows they read |
| US-03-19-AC3, US-04-02-AC7 | D-13 and [ASSUMPTIONS-AND-OPEN-DECISIONS.md](../ASSUMPTIONS-AND-OPEN-DECISIONS.md) §2 (2026-12-24) | No outbox, and the events are not published because nothing subscribes to them |
| US-04-07-AC2, US-04-26-AC2 | D-17 | No stock transfers, so nothing is in transit |
| US-06-01-AC5, US-06-02-AC4 | [RELEASE-PLAN.md](RELEASE-PLAN.md) §2: P2 is Future; both criteria are marked P2 | No alternatives at the point of sale, and barcodes are read without the batch of GS1 data |
| US-10-10-AC1, only the types `TRANSFER_REQUESTED`, `TRANSFER_DISPATCHED`, `TRANSFER_RECEIVED` and `OCR_EXTRACTION_READY` of FR-10-027 | D-17; [RELEASE-PLAN.md](RELEASE-PLAN.md) §6: OCR (US-08-20) is Future | There are no stock transfers and there is no text recognition, so nothing could raise them. The other types are built and tested |
| US-10-11-AC1, only the values `DailyDigest` and `Email` of FR-10-028 | [RELEASE-PLAN.md](RELEASE-PLAN.md) §6: US-10-15 (digest and e-mail) is Future | Both values are refused until something acts on them. Everything else of the rules is built and tested |
| US-08-06-AC2 | D-06 (named by the amended criterion) | There is no link that could expire: every download needs a valid access token |

<!-- END:CRITERIA -->
