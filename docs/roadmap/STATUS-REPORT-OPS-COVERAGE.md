# Status report: `work/ops` and `work/coverage`

Written on 2026-12-25 for the Claude who reviews and merges this work. Facts come from git and from the saved output of the runs; "not run" means exactly that. Times are local (+02:00).

## 1. Branches

`git fetch` was run first. `origin/main` was at `5ae9978`.

| | `work/ops` | `work/coverage` |
|---|---|---|
| Last commit | the commit of this report; before it `3b97b10` | `77cd7cd` |
| Pushed | yes | yes |
| Working tree | clean | clean |
| Newest commit of `origin/main` in it | `7837266` | `7837266` |
| Commits of `origin/main` it lacks | `70a59f1`, `5ae9978` | `70a59f1`, `5ae9978` |

`work/ops` contains all of `work/coverage`. The branch `local/perf` (`a15126e`) exists only on this computer and is merged into `work/ops`. Nothing is half done.

## 2. Done since `15b0a9b` (ops) and `a139617` (coverage)

| Commit | What | Files that matter | Proof |
|---|---|---|---|
| `77cd7cd` (both branches) | Imports of opening balances and reorder levels, and the export of the stock card: 10 an hour for each user and endpoint, then 429 with `Retry-After` (SPEC-04 §17, US-04-10) | `BuildingBlocks.Web/HourlyLimit.cs`, three endpoint files of Inventory | `InvalidInputTests.Files_are_limited_to_ten_an_hour_for_each_user`. It was only seen passing: its first run did not compile |
| `1361cdd` | Generator of the MVP data profile, and a check of its invariants | `tools/perf/generate.mjs`, `verify.mjs` | `verify.mjs`: 17 of 17 rules hold, 0 broken rows for 166 foreign keys (end of the last contention run) |
| `5a3d916` | Measuring, contention, comparison of the returns index, import tool and its rehearsal | `tools/perf/measure.mjs`, `contention.mjs`, `returns-index.mjs`, `opening-balance.mjs`, `rehearse-import.mjs` | Sections 3 and 4. No automated test covers these tools |
| `a15126e` | Results and the guide for the import | `docs/test-plans/PERFORMANCE-RESULTS.md`, `docs/operations/OPENING-BALANCE-IMPORT.md` | documents |
| `cd02b6b` | Merge of the above. New and restored databases get `max_parallel_workers_per_gather = 0` | `scripts/server/install.ps1`, `restore.ps1` | `run-tests.ps1` passes with these lines; it does not check the setting itself |
| `b16f022`, `5fb593a` | Merges | – | the full check on `a1c1f49` |
| `a1c1f49` | The hostile requests and axe run without exceptions | `HostileRequestTests.cs`, `accessibility.e2e.ts` | both pass on this commit |
| `72b1a81`, `3b97b10` | Documents only: results, progress of phase 9, manual checks MC-08 and MC-09 | `docs/` | `docs-check`: 0 errors |

## 3. Checks

Own PostgreSQL 18.4 on port 5436, Windows 11, laptop i7-1165G7, 16 GB, other programs running.

| Command | Commit | Passed | Failed | Skipped | Duration | Rerun |
|---|---|---|---|---|---|---|
| `scripts/dev/test-all.ps1` | `77cd7cd` | "All checks passed", exit 0 | 0 | 0 | total not recorded | none |
| – backend unit and architecture tests | | 564 | 0 | 0 | seconds each | |
| – backend integration tests | | 810 | 0 | 0 | 5 min 6 s | |
| – web (vitest) | | 286 in 25 files | 0 | 0 | 95 s | |
| – web build, lint, documents | | pass | | | not recorded | |
| `scripts/dev/test-all.ps1` | `a1c1f49` | "All checks passed", exit 0 | 0 | 0 | total not recorded | none |
| – backend unit and architecture tests | | 564 | 0 | 0 | seconds each | |
| – backend integration tests (includes the security suites) | | 835 | 0 | 0 | 4 min 1 s | |
| – web (vitest) | | 286 in 25 files | 0 | 0 | 61 s | |
| End-to-end, both languages: identity, stock, pages, sale, returns, prescription, reports, concurrency | `a1c1f49` | 40 | 0 | 0 | 4.7 min | none on this commit |
| End-to-end: accessibility, both languages | `a1c1f49` | 10 | 0 | 0 | 5.8 min | none on this commit |
| `node scripts/security/scan.mjs` | tree of `72b1a81` | "Nothing found." | 0 | – | not recorded | while it was written it reported two invented secrets in `LoggingTests.cs`; they are now on its list of public values |
| `scripts/server/tests/run-tests.ps1` | `a1c1f49` and uncommitted documents | 18 | 0 | 0 | 80 s | repeated because `install.ps1` and `restore.ps1` changed |
| `scripts/server/tests/rehearse.ps1` | before `e5ac0e4` | 0 failed | 0 | – | about 3 min | not repeated after the change of the two scripts |

- **`guide.e2e.ts`** makes the pictures of the user guide and is not part of these runs. It last passed before `15b0a9b` (5 of 5).
- **Nothing here ran on `5ae9978`** or on a merge with it.
- **The restore is not proven.** `run-tests.ps1` and `rehearse.ps1` used stand-ins for `psql`, `pg_dump` and `pg_restore`, because the real programs are not on this computer and the owner does not want to download them now. With the stand-ins every row of 78 tables and 5 pictures was equal, and existing database, non-empty folder, changed dump, missing picture and unreachable backup place were refused.
- **Never executed, only read or dry-run:** Windows services, access rights, firewall, scheduled tasks, the event log source, and the Caddyfile.

## 4. Performance

- **Computer:** the laptop above; API, database and load generator together. Other programs used 45% of the processors before and 30% after the run.
- **Data:** 1 branch, 10,050 medicines, about 51,000 batches, 440,000 movements, 113,000 to 115,000 sales, 20,000 patients, 10,992 prescriptions.
- **Code:** Release build of `a15126e`. **That is older than the defect fixes of `work/coverage`** (merged from `7afafc1` on), so the numbers do not cover them.
- **Setting:** `max_parallel_workers_per_gather = 0`, as `install.ps1` now makes it. Command: `node measure.mjs --full --serial`.

| Id | Operation | Limit p95 ms | p95 ms | Samples | Result |
|---|---|---|---|---|---|
| PT-01 | POS search | 300 | 43 | 1,794 | pass |
| PT-01 | Catalog search | 300 | 40 | 113 | pass |
| PT-02 | Barcode lookup | 100 | 24 | 1,747 | pass |
| PT-03 | Quote, 1 to 7 lines / 50 lines | 300 | 32 / 18 | 1,063 / 40 | pass |
| PT-04 | Sale, 1 to 7 lines (p99 89, limit 1,500) | 800 | 72 | 1,063 | pass |
| PT-04 | Sale, 20 lines / 10 prescription lines | 800 | 34 / 52 | 40 / 40 | pass |
| TS-08-073 | Extra time for 10 prescription lines | 150 | 28 | 40 pairs | pass |
| PT-05 | FEFO allocation over HTTP, without locks | 50 | 25 | 40 | pass |
| PT-06 | Stock list / stock card | 500 / 300 | 309 / 29 | 115 | pass |
| PT-08 | Lists / details | 500 | 69 / 22 | 115 | pass |
| PT-09 | Reports of a year: daily sales / profit by day / profit by medicine | 5,000 | 695 / 973 / 1,397 | 20 each | pass |
| PT-09 | Cash reconciliation of a year / valuation / near expiry | 5,000 | 6 / 345 / 218 | 20 each | pass |
| NFR-09-001 | Daily sales and profit, 31 days | 1,500 | 265 | 40 | pass |
| NFR-09-010 | CSV, up to 5,000 rows | 5,000 | 218 | 20 | pass |
| PT-10 | Z-report, 1,000 sales | 2,000 | 44 | 20 | pass |
| PT-11 | Sales history search | 500 | 238 | 115 | pass |
| PT-12 / 13 | Patient search / allergy check of 50 medicines | 300 / 200 | 5 / 16 | 200 / 100 | pass |
| PT-14 | Prescription list | 500 | 33 | 113 | pass |
| NFR-08-007 | Dispensing context | 500 | 10 | 40 | pass |
| PT-15 / 16 | Audit search / unread count / notifications | 2,000 / 100 / 300 | 22 / 16 / 20 | 113 | pass |
| NFR-06-014 | Return / void | 800 | 16 / 26 | 40 / 40 | pass |
| NFR-05-001 | Receipt of 100 / 500 lines | 2,000 / 6,000 | 197 / 461 | 10 / 5 | pass |
| CS-01 | 20 cashiers, 20 sales a second: hot carts / other carts | 1,500 / 800 | 34 / 34 | 194 / 414 | pass |
| Plan §6 | Invoice counter held (estimate; the sampling step is as long as the result) | 20 | 12.4 | 55 | pass |
| CS-01 | The last pack, 40 rounds of 20 sales | one sale | 40 of 40 | – | pass |

SAC-09-02: 1,838 comparisons of the reports with payments, drawers and ledger over 112,829 sales, 0 differences.

**Failed in other runs**

- With the default settings of PostgreSQL, PT-11 failed in every complete run: 798, 813, 1,001 and 1,708 ms.
- At 96 to 100% load of other programs, single other limits failed: FEFO allocation (63 ms, and once just above 50), stock list (507), TS-08-073 (171), invoice counter (34 and 62).
- 20 cashiers without any pause (44 sales a second, the plan expects 0.33): hot carts 2,754 ms, other carts 1,217 ms. Not repeated on the calmer computer.

**Not measured:** the real server; the volumes of V1; PT-20 (web application on a slow network); PT-17 with these tools (`InventoryJobPerformanceTests` has it); PT-19 (V1); the FEFO allocation with its locks alone; soak and spike runs (D-16). Gate G9 therefore stays open until the run on the server.

**Import rehearsal (generated data, 6,000 counted lines):** 98.237% after the refused lines were taken out, 99.102% after they were corrected, 100% after the differences to the count were corrected. Without that last step the goal of 99.5% is missed. The 100% is no forecast: the rehearsal knows the truth.

## 5. Defects

**Corrected in the commits above:** only the missing limit for imports and exports (`77cd7cd`, test in section 2). The earlier corrections, already in `main`, are listed with their tests in [OWNER-QUESTIONS-COVERAGE](OWNER-QUESTIONS-COVERAGE.md). That page says that every test failed before; this is not exact for the audited reconciliation run and the hourly limit, whose tests were only seen failing for another reason.

**Found and not corrected**

| Defect | How to reproduce | Why not |
|---|---|---|
| The same opening balance file posted twice doubles the stock | Import and post a file, import it again (a new draft), post that too | The batches are right to merge (E-15). Only `opening-balance.mjs` guards against it |
| Drafts of an import cannot be deleted | There is no DELETE for `…/inventory/opening-balances/{id}` | New endpoint; not requested |
| Found stock takes a selling price without `catalog.prices.update` | As INVENTORY, submit a `FoundStock` line with `newBatch.sellingPriceOverride` | Permission: owner question 4 |
| A deactivated medicine with its own reorder level still raises low-stock notices | Set a level, deactivate the medicine, run `LowStockJob` | Owner question 5 |
| Saving a user answers 412 after that user signed in | GET the user, let them sign in, PATCH with the old ETag | Corrected 2026-12-28 without a migration |
| Quantities above 2,147,483,647 base units overflow | 5,000 lines of 1,000,000 units of one medicine | Far from real use. Found by reading, not reproduced |
| A branch code changed in the same instant as the first document may leave the old code in its number | Two simultaneous requests | Found by reading, not reproduced |

## 6. Changes that need a careful review

Compared with `origin/main`:

- **API contract:** 429 `COMMON.RATE_LIMITED` is new on `POST …/opening-balances/import`, `POST …/reorder-settings/import` and `POST …/stock-card/export`. Refused files count too. The counter is in memory and starts again with the application.
- **Settings:** new optional key `RateLimits:FilesPerUserPerHour` (default 10). New databases run without parallel workers.
- **Stock:** no rule of stock changed in these commits. `tools/perf/opening-balance.mjs` writes stock through the API; read it before a pharmacy uses it. **It was not run again after the limit of 10 imports an hour**, and it sends one import for each piece of a large file and each repetition.
- **Migrations, permissions, money, patient data:** no change in these commits. The last migration of these branches, `0006_InventoryDocumentEditors.sql`, is already in `main`.
- **Packages:** `pg` in `tools/perf` only, which is no part of the product.

## 7. Not done or incomplete

| What | Why | Next step |
|---|---|---|
| Restore with the real `pg_dump` and `pg_restore` | The programs are missing; the owner said "not now" on 2026-12-25 | Put PostgreSQL 18 programs on the computer, make two releases with `publish.ps1`, run `rehearse.ps1 -PgBin <folder>` |
| Restore on a second computer (G12) | No second computer | Technician, checklist 2.3 |
| Performance of the merged code and on the server (G9) | Measured on `a15126e`, on a laptop | Run `tools/perf` on the merged `main`, then on the server |
| Import tool with the new hourly limit | Not run | `node tools/perf/rehearse-import.mjs`, on the merged code |
| OWASP ZAP, CodeQL, external penetration test | Not installed; S9 is deferred (D-16) | Technician; owner |
| Screen reader, scanner, printer, mail server, ClamAV, services, web server | Need devices or the server | [GO-LIVE-CHECKLIST](../operations/GO-LIVE-CHECKLIST.md), every line there is OPEN |
| US-02-01-AC5 | The owner decides: build or defer | Question 1 below |
| Screens for stock | Not part of this work; `main` says that they are being built | The user guide (`docs/user-guide/README.md`, `storekeeper.md`, `manager.md`) says that they do not exist: correct it when they land |

## 8. Merging

1. Merge `work/ops`; it brings `work/coverage` (one commit, `77cd7cd`) with it. `work/coverage` alone merges without a conflict.
2. A trial merge (`git merge-tree`) of `origin/main` `5ae9978` with `3b97b10` gives two conflicts, both in documents:
   - `docs/roadmap/OWNER-QUESTIONS-COVERAGE.md`: keep the row about imports and exports;
   - `docs/roadmap/OWNER-QUESTIONS-OPS.md`: keep "Both corrected" of `main`, drop the two faults, keep the section "Performance" of this branch.
3. Keep `Combobox.tsx`, its test and `preserveStaticLogger` of `main`: this branch does not touch them, git keeps them by itself.
4. Afterwards run `node scripts/docs/story-coverage.mjs --write`, `scripts/dev/test-all.ps1`, the end-to-end tests and `scripts/server/tests/run-tests.ps1`. No migration has to be applied for these commits.
5. A database that exists already does not get the new setting: `ALTER DATABASE <name> SET max_parallel_workers_per_gather = 0;`

## 9. Questions for the owner

Full text: [OWNER-QUESTIONS-COVERAGE](OWNER-QUESTIONS-COVERAGE.md) (C) and [OWNER-QUESTIONS-OPS](OWNER-QUESTIONS-OPS.md) (O).

| # | Question | Recommendation | Until it is answered |
|---|---|---|---|
| C1 | US-02-01-AC5: build the security log entry for a row of another pharmacy, or defer it with D-02? | Defer; the database already refuses such a row | The only open criterion |
| C2 | Does 404 `ORG.BRANCH_NOT_FOUND` win over 422 for a foreign branch? | Yes | 404 |
| C3 | Which stock screens belong to the first release? `main` says they are being built, so only the list is open | Opening balances, adjustments and write-offs with approval, stock overview | Server only on this branch |
| C4 | Does the price of found stock need `catalog.prices.update`? | Yes | No permission needed |
| C5 | Leave deactivated medicines out of low-stock notices? | Yes | They are included |
| C6 | Correct the 412 after a sign-in of the edited user? | Later. **Corrected 2026-12-28** | The administrator saves again |
| O1 | Is a full backup every 10 minutes enough instead of point-in-time recovery? | Yes | Every 10 minutes |
| O2 | How are the backups protected? | BitLocker on both disks | Not encrypted by the script |
| O3 | Who keeps a copy outside the pharmacy? | The owner, an encrypted disk changed weekly | No copy outside |
| O4 | Are 35 days of backups right? | Yes, until REG-05 is answered | 35 days |
| O5 | Who looks at the daily check? | One named person and a replacement | No alarm to anybody |
| O6 | Is the command for a forgotten owner password wanted? | Keep it | It exists and is audited |
| O7 | May the PostgreSQL programs be downloaded for the proof? | Yes | Answered "not now"; the proof stays open |
| P-1 | Bring the import of medicines forward from V1? | Yes, before the first pharmacy | Typed one at a time |
| P-2 | Is the command line tool enough for opening balances? | Yes for one pharmacy with a technician | The tool |
| P-3 | RC-04 cannot be exactly 0.00 because of rounding (215.94 on 41.1 million). Which figure counts? | The value of each batch; show the rest as "rounding" | RC-04 is not tested |
