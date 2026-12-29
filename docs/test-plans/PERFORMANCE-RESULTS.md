# Performance Results

**Date:** 2026-12-25, again 2026-12-28 and 2026-12-29 · **Covers:** T-9.2, gate G9 at the MVP profile · **Plan:** [PERFORMANCE-TEST-PLAN.md](PERFORMANCE-TEST-PLAN.md) · **Data:** [TEST-DATA-STRATEGY.md](TEST-DATA-STRATEGY.md) §5.1

**Result: every limit was met on the development computer with the database setting that `install.ps1` makes** (section 4), in the calmest run (other programs at 30 to 45% of the processors). Contention: every assertion held, also the invoice counter (12.4 ms, limit 20).

| Calmest run, 2026-12-25, `measure.mjs --full --serial` | Limit p95 ms | p95 ms | Samples |
|---|---|---|---|
| POS search / barcode | 300 / 100 | 43 / 24 | 1,794 / 1,747 |
| Quote / sale, 1 to 7 lines | 300 / 800 | 32 / 72 | 1,063 |
| FEFO allocation | 50 | 25 | 40 |
| Stock list | 500 | 309 | 115 |
| Sales history search (PT-11) | 500 | 238 | 115 |
| Slowest report of one year | 5,000 | 1,397 | 20 |
| TS-08-073, extra time for 10 prescription lines | 150 | 28 | 40 pairs |
| 20 cashiers at once, 20 sales a second | 800 | 34 | 608 |

With the default settings of PostgreSQL, PT-11 missed its limit in every run (section 4). When other programs used all processors, single other limits were missed too. The sections below describe those earlier, disturbed runs. Gate G9 still needs one run on the server of the pharmacy.

**Measured again on 2026-12-28** with the complete first release (commit 42eb7ce) and new data of the same size, `measure.mjs --full --serial`, two runs. Other programs used 31 to 67% of the processors, so both are disturbed runs:

| Operation | Limit p95 ms | Run 1 (45 to 67% other load) | Run 2 (31 to 35%) |
|---|---|---|---|
| POS search / barcode | 300 / 100 | 78 / 39 | 73 / 46 |
| Quote / sale, 1 to 7 lines | 300 / 800 | 52 / 113 | 53 / 117 |
| FEFO allocation | 50 | **51, missed** | 33 |
| Stock list | 500 | **560, missed** | 482 |
| Sales history search (PT-11) | 500 | 269 | 312 |
| Slowest report of one year | 5,000 | 1,628 | 1,414 |
| All other limits | | met | met |

The stock list is the closest to its limit: watch it on the server of the pharmacy. Since 2026-12-25 its query rounds the value of each batch. Measured in turns, 60 times each, that costs about 2 ms (p50 89 instead of 87), so it does not explain the difference. `contention.mjs` with 20 cashiers: every assertion held but the time of the invoice counter (30.2 ms, limit 20, 42 to 56% other load); no deadlock, no lock timeout, slowest group of sales 128 ms at p95.

**Measured again on 2026-12-29** with all of V1, new data of the same size and ten more operations, on the development computer with the usual office programs open. `--pause 1` is new: a cashier waits 1 second on average before each step (1.3 sales a second, where the plan expects 0.08 for 5 cashiers). Two users in the office read without a pause.

| Operation | Limit p95 ms | Without pauses, before the changes below | Without pauses, after | `--pause 1`, two runs |
|---|---|---|---|---|
| POS search / barcode | 300 / 100 | 142 / 40 | 96 / 23 | 43 / 25, 38 / 12 |
| Quote / sale, 1 to 7 lines | 300 / 800 | 52 / 135 | 32 / 87 | 26 / 72, 19 / 47 |
| FEFO allocation | 50 | 37 | 33 | **85, missed** / 38 |
| Stock list | 500 | **795, missed** | **811, missed** | 185 / 147 |
| Sales history search (PT-11) | 500 | **824, missed** | **546, missed** | 124 / 108 |
| Dashboard | 1,000 | – | 215 | 417 / 473 |
| Slowest report of one year | 5,000 | 1,908 | 1,859 | 2,361 / 4,401 |
| All other limits | | met | met | met |
| Load of other programs, before / after the run | | 44% / 100% | 39% / 40% | 100% / 29%, 57% / 72% |

- **Result:** at a pace of about 16 times the plan, every limit was met in the second run. In the first one only the FEFO allocation missed its limit. It was repeated alone, 4 times 50 samples: p95 46, 46, 39 and 25 ms. It is the closest to its limit, so watch it on the server.
- Without any pause (19 and 29 sales a second, more than 200 times the plan) the stock list and the sales history miss their limits on this computer. Alone they take 72 and 11 to 63 ms (p50).
- The new reports of V1 (sales by medicine and by cashier, returns, purchases, operating summary, tax, losses, changes of the stock value, valuation of a past day) are measured with 20 samples each over one year. The slowest was the report of returns with 4,401 ms at p95 in the last run, when other programs used up to 72%, and 607 ms in the calmest one.
- **Changed:** a page of the sales history reads the payments of its own 25 sales and not of all pages before it (page 500: 52 to 9 ms in the database). The stock list adds up the values only for the medicines it shows, unless it is sorted by value.
- `contention.mjs`, 20 cashiers with a pause of 1 second: every assertion held, also the invoice counter (17.7 ms, limit 20), which had missed its limit on 2026-12-28.
- 1,838 comparisons of the reports with the documents: no difference.
- `SupplierAgingPerformanceTests` failed now and then because test databases used parallel workers and the server does not (section 4). They have the setting of the server now: the account of a supplier with 50,000 entries takes 32 to 88 ms instead of 63 to 252 (limit 500).

**Import of medicines (NFR-03-005), measured on 2026-12-27** by `CatalogImportPerformanceTests` through the API of the test host (Debug build), with a file of 20,000 rows, 700 ingredients and 300 manufacturers, while other programs kept the computer busy:

| Step | Limit | Time |
|---|---|---|
| Preview | 60 s | 3 s |
| Import of 20,000 new medicines | 180 s | 36 s |
| The same file again, nothing changes | 180 s | 3 s |
| Another pack size for all 20,000 | 180 s | 26 s |

## 1. How to repeat it

```powershell
cd tools/perf
npm ci
node generate.mjs --build      # builds the Release host, creates the database perf_mvp and checks it: 1 to 2 minutes
node measure.mjs --full        # all limits of section 3
node measure.mjs --full --serial   # the same without parallel workers (section 4)
node measure.mjs --full --serial --pause 1 --seconds 45   # cashiers who wait between their steps
node contention.mjs            # section 6; with --pause 0 the stress run
node returns-index.mjs         # section 5
```

- The tools use the PostgreSQL of `tools/db-local` on port 5436 and the API on port 5481. `PERF_PG_PORT`, `PERF_PG_HOST`, `PERF_PG_USER`, `PERF_PG_PASSWORD` and `PERF_API_PORT` change that. They refuse a database whose name does not start with `perf_`.
- `measure.mjs` and `contention.mjs` end with exit code 1 when a limit is missed or an answer is not the expected one. They print the load of other programs before and after the run. Above 25% the times are too high and the run should be repeated.
- A run takes 1.5 to 3 minutes, depending on the load. It sells from the generated stock, so the volume grows a little each time.

## 2. Conditions

| | |
|---|---|
| Computer | Laptop, Intel Core i7-1165G7 with 4 logical processors in use, 16 GB, SSD, Windows 11 Pro. API, database and load generator run on it together |
| Versions | .NET 10 (SDK 10.0.400), Release build, environment `Production`, logging as `scripts/server/install.ps1` sets it. PostgreSQL 18.4 with its default settings (`shared_buffers` 128 MB). Node.js 24.15 |
| Changed for the test | Only `RateLimits:RequestsPerUserPerMinute`: a virtual user sends in a minute what a person sends in an hour |
| Data | 1 branch, 10,000 medicines, 41,000 batches, 411,000 stock movements, 111,000 sales in one year, 20,000 patients, 10,900 prescriptions, 131,000 audit entries |
| Load | 5 cashiers without any pause (search or barcode for each line, quote, sale: 30 to 38 sales a second) and at the same time 2 users in the office who read lists, stock, history and audit log. The other operations follow one after another |
| Times | Measured by the client: from sending the request until the answer is read. The limits speak of server time, which is shorter |
| p95 | Nearest rank, over the number of samples in the table. With 20 samples it is the second slowest |

**The computer was busy.** Other work, among it builds and browser tests, used the four processors during all measurements. For the table below it used 42% before the run and 100% after it. This is the least disturbed of three complete runs with these settings; no quiet one was possible. The values are therefore probably too high, but they are what was measured, and a miss is reported as a miss.

## 3. Limits and measured values

Run of 2026-12-25, 02:05 UTC, with the default settings of PostgreSQL. The last column belongs to section 4; both of those runs had 98 to 100% load of other programs.

| Id | Operation | Samples | Limit p95 ms | **p95** | p50 | p99 | Slowest | Result | p95 without parallel workers, two runs |
|---|---|---|---|---|---|---|---|---|---|
| PT-01 | POS search: name, generic name, Arabic, typing errors | 1536 | ≤ 300 | **47** | 23 | 70 | 129 | met | 69 / 81 |
| PT-01 | Catalog search | 76 | ≤ 300 | **37** | 17 | – | 60 | met | 72 / 57 |
| PT-02 | POS barcode lookup | 1557 | ≤ 100 | **29** | 11 | 47 | 99 | met | 44 / 60 |
| PT-03 | Quote, 1 to 7 lines | 925 | ≤ 300 | **38** | 14 | 55 | 72 | met | 51 / 70 |
| PT-03 | Quote, 50 lines | 40 | ≤ 300 | **20** | 14 | – | 23 | met | 48 / 50 |
| PT-04 | Sale completion, 1 to 7 lines | 925 | ≤ 800 | **86** | 47 | 112 (≤ 1500) | 165 | met | 110 / 146 |
| PT-04 | Sale completion, 20 lines | 40 | ≤ 800 | **45** | 29 | – | 54 | met | 63 / 154 |
| PT-05 | FEFO allocation, 10 lines with 50 batches each | 40 | ≤ 50 | **23** | 20 | – | 34 | met | 47 / 47 |
| PT-06 | Stock list, first page | 78 | ≤ 500 | **320** | 236 | – | 347 | met | 375 / 507 |
| PT-06 | Stock card and ledger, first page | 78 | ≤ 300 | **31** | 11 | – | 41 | met | 51 / 44 |
| PT-08 | Lists: sales, medicines, batches, receipts, suppliers, returns, sessions | 78 | ≤ 500 | **56** | 15 | – | 81 | met | 70 / 103 |
| PT-08 | Details: sale, medicine, batch, patient, prescription | 78 | ≤ 500 | **40** | 11 | – | 65 | met | 55 / 42 |
| PT-09 | Report: daily sales, 1 year | 20 | ≤ 5000 | **488** | 380 | – | 496 | met | 1181 / 1226 |
| PT-09 | Report: gross profit by day, 1 year | 20 | ≤ 5000 | **792** | 527 | – | 847 | met | 1945 / 2170 |
| PT-09 | Report: gross profit by medicine, 1 year | 20 | ≤ 5000 | **1879** | 866 | – | 2586 | met | 2339 / 2873 |
| PT-09 | Report: cash reconciliation, 1 year | 20 | ≤ 5000 | **12** | 8.0 | – | 27 | met | 29 / 21 |
| PT-09 | Report: valuation by batch | 20 | ≤ 5000 | **390** | 270 | – | 549 | met | 430 / 418 |
| PT-09 | Report: near expiry | 20 | ≤ 5000 | **289** | 197 | – | 299 | met | 229 / 285 |
| NFR-09-001 | Reports: daily sales and profit, 31 days | 40 | ≤ 1500 | **248** | 167 | – | 282 | met | 727 / 543 |
| NFR-09-010 | Report as CSV: near expiry, up to 5,000 rows | 20 | ≤ 5000 | **191** | 146 | – | 195 | met | 325 / 341 |
| PT-10 | Z-report of a session with 1,000 sales | 20 | ≤ 2000 | **95** | 78 | – | 96 | met | 63 / 45 |
| PT-11 | Sales history search | 78 | ≤ 500 | **798** | 129 | – | 1172 | **missed** | 327 / 257 |
| PT-12 | Patient search | 200 | ≤ 300 | **11** | 3.6 | 15 | 47 | met | 13 / 28 |
| PT-13 | Allergy check, 50 medicines | 100 | ≤ 200 | **10.0** | 8.4 | 26 | 41 | met | 24 / 61 |
| PT-14 | Prescription list | 76 | ≤ 500 | **35** | 15 | – | 42 | met | 46 / 47 |
| NFR-08-007 | Dispensing context, 10 items | 40 | ≤ 500 | **38** | 9.1 | – | 40 | met | 15 / 75 |
| PT-15 | Audit search, 31 days | 76 | ≤ 2000 | **22** | 9.7 | – | 59 | met | 50 / 57 |
| PT-16 | Notifications: unread count | 76 | ≤ 100 | **19** | 6.8 | – | 32 | met | 33 / 55 |
| PT-16 | Notifications: list | 76 | ≤ 300 | **28** | 7.6 | – | 43 | met | 27 / 43 |
| NFR-06-014 | Return creation | 40 | ≤ 800 | **44** | 21 | – | 147 | met | 27 / 129 |
| NFR-06-014 | Void | 40 | ≤ 800 | **39** | 16 | – | 50 | met | 20 / 111 |
| PT-04 | Sale completion, 10 prescription lines | 40 | ≤ 800 | **73** | 52 | – | 81 | met | 60 / 258 |
| TS-08-073 | What 10 prescription lines add to a sale (pairs) | 40 | ≤ 150 | **40** | 24 | – | 53 | met | 31 / 171 |
| NFR-05-001 | Goods receipt posting, 100 lines | 10 | ≤ 2000 | **280** | 99 | – | 280 | met | – / 348 |
| NFR-05-001 | Goods receipt posting, 500 lines | 5 | ≤ 6000 | **413** | 295 | – | 413 | met | – / 1439 |

The two earlier runs with default settings, at 97 to 100% load of other programs, also missed only PT-11 (1,001 and 813 ms). In the first of them the CSV report was not measured, because the script asked for too many rows. The closest to its limit is the stock list (PT-06), which adds up the stock of all medicines for each page.

Other results of the same run:

- **SAC-09-02:** the reports of the year were compared with payments, refunds, cash movements and the stock ledger, for each day and in total: 1,838 comparisons over more than 110,000 sales, no difference (RC-01, RC-02, RC-03, RC-05, RC-06, RC-09). RC-04 needs a decision ([OWNER-QUESTIONS-OPS](../roadmap/OWNER-QUESTIONS-OPS.md), P-3); RC-07 and RC-08 belong to reports of V1.
- **PT-18:** the reconciliation of 41,000 batches took 1 to 8 seconds and found nothing (limit 30 minutes).
- **PT-07:** posting an opening balance of 4,937 lines took 4 to 6 seconds (limit 30 seconds for 5,000), reading the file less than 1 second (limit 10).
- **Cold start:** the first search, quote and sale after a start took 0.1 to 0.35 seconds each.
- **More sales:** with 251,000 sales, 824,000 lines and 877,000 movements (NFR-09-001) every limit was met but PT-11. The slowest reports of a year: 1.4 seconds by day and 1.7 seconds by medicine at p95 (limit 5).

## 4. Finding: parallel workers make short queries slow on Windows

PostgreSQL starts a new process for each parallel worker. The plan of a search that needed 13 ms in its workers took 132 ms in total; the likely reason is the start of the processes, which is slow on Windows and worse when the processors are busy. The start itself was not measured. The sales history search has such plans.

The same searches in turns, one user, 20 samples each, p50 / p95 in ms:

| Filter over one year | Default (2 workers) | `max_parallel_workers_per_gather = 0` |
|---|---|---|
| Minimum total, highest first | 259 / 474 | 93 / 136 |
| Status | 114 / 226 | 30 / 41 |
| End of an invoice number | 166 / 290 | 88 / 118 |
| One medicine | 77 / 107 | 69 / 102 |
| Payment method | 99 / 156 | 97 / 178 |

The whole measurement was run twice without parallel workers (last column of section 3). PT-11 was met both times, with 327 and 257 ms. The first run met every limit. The second, on a computer with 100% load of other programs, missed two that have nothing to do with the setting as far as known: the stock list with 507 ms (limit 500) and the 10 prescription lines with 171 ms (limit 150). Reports of a year become slower, 0.9 to 2.3 seconds instead of 0.4 to 0.9 at p50, and stay below 5 seconds.

**Recommendation:** confirm it with both commands of section 1 on a quiet computer, then set it for the database of the pharmacy when it is created: `ALTER DATABASE <name> SET max_parallel_workers_per_gather = 0;`. `install.ps1` and `restore.ps1` do it since 2026-12-25. Two more complete runs on the same evening, with other programs at 96 to 100% of the processors: without the setting PT-11 took 1,708 ms at p95 (limit 500, missed), with it 320 ms (met). In both the FEFO allocation was at its limit of 50 ms (63 and 50), which it met in the runs with less load. All other limits were met.

No missing index was found in Identity, Organization, Catalog, Inventory, Procurement and Platform, so no migration was added.

## 5. The index on returns by business date (SPEC-09 §6.5)

Created only for the comparison and dropped again, measured in turns. Time of the query from `EXPLAIN (ANALYZE, BUFFERS)`, time of the report over HTTP; p50 / p95 in ms.

| What | Period | Without the index | With it |
|---|---|---|---|
| Query "returned" | 1 year | sequential scan, 7,549 blocks, 7.9 / 20.0 | the index is not used, 7.5 / 16.8 |
| | 31 days | sequential scan, 1,585 blocks, 1.7 / 2.1 | bitmap scan, 1,529 blocks, 1.7 / 2.0 |
| | 1 day | sequential scan, 129 blocks, 0.3 / 0.4 | index scan, 40 blocks, 0.1 / 0.4 |
| Query "refunded" | 1 year | sequential scan, 155 blocks, 2.2 / 2.8 | the index is not used, 2.2 / 2.8 |
| | 31 days | sequential scan, 155 blocks, 0.8 / 1.5 | bitmap scan, 99 blocks, 0.6 / 1.2 |
| | 1 day | sequential scan, 110 blocks, 0.2 / 0.3 | index scan, 21 blocks, 0.0 / 0.1 |
| Report daily sales | 1 year | 443 / 891 | 485 / 874 |
| | 31 days | 185 / 350 | 180 / 382 |
| | 1 day | 9.4 / 13.2 | 10.3 / 19.0 |
| Report gross profit | 1 year | 686 / 1,324 | 574 / 1,461 |
| | 31 days | 246 / 490 | 274 / 375 |
| | 1 day | 93 / 201 | 114 / 221 |

2,370 returns and 120,750 sales; 20 samples for a query and 40 for a report. With 4,925 returns and 251,000 sales the savings are the same: at most 0.6 ms for a query, nothing measurable for a report. **The index is not worth adding.**

## 6. Contention (plan §6, CS-01)

20 cashiers in one branch. First 40 rounds in which all of them sell the same last pack in the same moment, then 30 seconds in which 30% of the carts want two of 10 medicines with 3 batches each, with the lines in random order and 1% of the sales sent twice with the same key.

| Assertion of the plan | Pause of 1 s on average (20 sales a second) | No pauses (44 sales a second) |
|---|---|---|
| Last pack: exactly one sale, 19 refusals | 40 of 40 rounds | 40 of 40 rounds |
| Hot items: sold + left = received, never below zero | 353 + 847 = 1,200 | 705 + 495 = 1,200 |
| Confirmed sales = stored sales | 658 = 658 | 1,371 = 1,371 |
| Sent twice with one key: one sale, same answer | 10 of 10 | 20 of 20 |
| Deadlocks (0.1%), lock timeouts (0.5%) | 0, 0 | 0, 0 |
| Ledger = balances and all other rules of `verify.mjs` | hold | hold |
| Hot carts, p95 ≤ 1,500 ms | 89 | **2,754, missed** |
| Other carts, p95 ≤ 800 ms, p99 ≤ 1,500 ms | 96, 135 | **1,217, 2,189, missed** |
| Invoice counter held, p95 ≤ 20 ms | **34, missed** (91 samples) | **62, missed** (1,293 samples) |
| Load of other programs before and after | 77%, 100% | 100%, 100% |

- The plan expects one sale a minute from each cashier (§3), so 20 cashiers make 0.33 a second. The run with pauses is 60 times that, the run without pauses 130 times. The second shows where one branch is full: all sales queue for the invoice counter and for the hot batches.
- The time of the counter is an estimate from samples of `pg_stat_activity` every 10 to 12 ms. It counts only sales that blocked another one and adds one sampling step, so it is rather too high; the busy computer adds to it.
- An earlier short run without pauses, also at 97 to 100% load, had 2 lock timeouts (503) in 1,422 sales, which is within the 0.5%. The hot items did not run out completely in any run; the refusals for missing stock come from the rounds with the last pack.

## 7. Not measured

| What | Why |
|---|---|
| The limits at the volume of V1 (50 branches, 500,000 batches, 20 million movements, 500,000 patients, 1 million prescriptions, 50 million audit entries) | The first release has one branch (D-17). The data sets here are 4 to 380 times smaller |
| PT-05 as "database time" and with locks | `fefo-preview` was measured over HTTP; it reads and chooses the same batches but does not lock them. The locks are part of the sale and of section 6 |
| PT-17, PT-19 | Expiry of 100,000 batches is an integration test (`InventoryJobPerformanceTests`). The export of the audit log has no measurement yet |
| PT-18, effect on sales while it runs | It takes seconds at this volume |
| PT-20, web application | Needs a browser and a slow network; `docs/test-plans/MANUAL-CHECKS.md` or the end-to-end tests |
| Soak, spike and stress runs, a separate load generator, the real server | D-16. Repeat section 1 on the server of the pharmacy before go-live |
| Comparison with an earlier release | This is the first measurement; it is the baseline |
