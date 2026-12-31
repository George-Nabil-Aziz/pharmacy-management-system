# Pharmacy Management System

Pharmacy management system for one pharmacy in Egypt: medicine catalog, batch inventory with FEFO and expiry control, stocktakes, purchasing, POS sales and returns, patients and prescriptions, expenses and reports, audit, Arabic/English.

**Stack:** ASP.NET Core (.NET 10) modular monolith with Clean Architecture, plain SQL on Npgsql (EF Core only for the organization settings), PostgreSQL, React + TypeScript + Vite, Tailwind, i18next (Arabic RTL / English), Zustand, TanStack Query.

**Status (2026-12-31):** the code of the first release, of V1 (purchasing on account, stocktakes and recall, custom roles and two-step sign-in, expenses and reports, the full patient record, notifications at once, state of the server) and of V2.1 (labels and internal barcodes, purchasing suggestions, merging of patients, refills and substitution, approval of large expenses, analytics, notifications by e-mail) is complete. Open: the installation on the real server and the trial ([go-live checklist](docs/operations/GO-LIVE-CHECKLIST.md)). What is built and what comes next: [MASTER-SDD §0](docs/MASTER-SDD.md#0-state-of-the-system). To continue the work: [docs/CONTINUE-PROMPT.md](docs/CONTINUE-PROMPT.md). Scope: one pharmacy, one branch, no Docker. See [docs/README.md](docs/README.md) and [docs/roadmap/DEFERRED-SCOPE.md](docs/roadmap/DEFERRED-SCOPE.md).

## Requirements

| Tool | Version |
|---|---|
| .NET SDK | 10.0 |
| Node.js | 22 or later |

No PostgreSQL install and no Docker: `tools/db-local` downloads and runs a real PostgreSQL server (embedded-postgres) on port 5434.

## Run

```powershell
# Everything: database, API (http://localhost:5080) and web app (http://localhost:5173)
powershell -ExecutionPolicy Bypass -File scripts/dev/run.ps1 all

# Or one part at a time: db | api | web
powershell -ExecutionPolicy Bypass -File scripts/dev/run.ps1 db
```

After a pull that changed `web/package-lock.json`, run `npm ci` in `web`: the scripts install packages only when there are none, or not at all.

Stop the database with `npm run stop` in `tools/db-local`.

## Test

```powershell
# All checks: database start, backend tests, frontend tests, build, lint, documentation validation
powershell -ExecutionPolicy Bypass -File scripts/dev/test-all.ps1
```

Integration tests create a private database per test class on the local server and drop it afterwards. To use another PostgreSQL server, set `PHARMACY_TEST_ADMIN_CONNECTION`.

The end-to-end journeys run apart from these checks: `npm run e2e` in `web`, after `npx playwright install chromium` once. See [E2E-TEST-PLAN §5](docs/test-plans/E2E-TEST-PLAN.md#5-as-built-2026-12-25).

## Repository layout

| Path | Contents |
|---|---|
| `docs/` | Specifications, user stories, test cases, architecture, ADRs, roadmap |
| `src/Host` | ASP.NET Core host |
| `src/BuildingBlocks` | Shared building blocks: money, errors, audit, jobs, files, logging |
| `src/Modules` | Business modules (Clean Architecture per module) |
| `tests/` | Architecture, unit and integration tests |
| `web/` | React front end |
| `tools/db-local` | Local PostgreSQL for development and tests |
| `scripts/` | Development scripts and documentation tooling |
