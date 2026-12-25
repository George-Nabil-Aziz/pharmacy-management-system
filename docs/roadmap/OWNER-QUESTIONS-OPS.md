# Questions and hand-over of the branch `work/ops`

## Performance and opening balances (T-9.2, T-9.5)

Written on 2026-12-25 while measuring and rehearsing. Nothing below was changed in the code.

### For the owner

| # | Question | Recommendation | Until you decide |
|---|---|---|---|
| P-1 | **Entering the medicines before go-live.** A stock line needs its medicine in the catalog, but the import of medicines (US-03-13) is planned for V1. A pharmacy has thousands of them, and today each one is typed on its own. Bring the import forward? | Yes, before the first real pharmacy starts. It is the largest piece of work on the way to go-live. A smaller step is a command line tool that sends a file to the existing API, like `tools/perf/opening-balance.mjs` | Medicines are entered one at a time |
| P-2 | **No screen for opening balances.** The server can import and lock them (US-04-09, US-04-10), but the web application has no page for it. Is the command line tool enough? | Yes for one pharmacy, when somebody technical is there on that day ([OPENING-BALANCE-IMPORT](../operations/OPENING-BALANCE-IMPORT.md)). A page is needed when pharmacies do it alone | The tool is used |
| P-3 | **RC-04 of SPEC-09 cannot be exactly 0.00.** It says that the stock value at the end is the value at the start plus the sum of the rounded movements. The value is rounded once for each batch, the movements once for each movement. In the generated year both differ by 215.94 on 41.1 million, in 21,243 of 41,000 batches, although every quantity is right. This is a rounding rule, so nothing was changed. Which figure counts? | Keep the value for each batch, as the reports show it, and let the roll-forward report (US-09-09, V1) show the difference on a line of its own, "rounding" | RC-04 is not tested: the report that needs it is not built. RC-01, 02, 03, 05, 06 and 09 hold to 0.00 |

### For the other Claude

The four modules Sales, Patients, Prescriptions and Finance were measured only. The numbers are in [PERFORMANCE-RESULTS](../test-plans/PERFORMANCE-RESULTS.md).

1. **The index on `sales_returns` by business date (SPEC-09 §6.5) does not help; my advice is not to add it.** It was created for the comparison only (`node tools/perf/returns-index.mjs`). For one year PostgreSQL does not use it, for 31 days it saves about 0.5 ms and for one day 0.2 ms, of reports that take 10 to 1,400 ms. The difference in the times of the API is noise. The reason is the size: 111,000 sales a year have 2,170 returns, which is 100 to 250 blocks. A data set with 250,000 sales and 4,925 returns gives the same picture. Plans and figures: PERFORMANCE-RESULTS §5. Please correct the sentence in SPEC-09 §6.5, or keep it as "when a branch has many more returns".
2. **Sales history search (`SaleQueries.SearchAsync`) missed its limit in every run with the default settings** (PT-11, limit 500 ms: 798, 813 and 1,001 ms), always on a busy computer. Without parallel workers it was met twice. A filter that no index covers (`minTotal`, `status`, `paymentMethod`, `medicineId`, the end of an invoice number) reads all sales of the period, and does it twice: once to count and once for the page. An index on `total_amount` helps only the page and not the count, so it is not worth it. What helps is the server setting of PERFORMANCE-RESULTS §4. If you change the code: take the count and the page from one statement.
3. **The invoice counter is locked longer than the plan allows** (§6: 20 ms at p95; estimated 24 to 62 ms, on a computer with 100% load, so measure it again). After `numbers.NextAsync` the sale still writes its rows, the audit entry and the answer of the idempotency record, and `SaleReader.FindAsync` reads everything back with several queries. All other sales of the branch wait for that. It matters only far above the expected load: the counter is full at about 50 sales a second, and the plan expects one every three seconds from 20 cashiers together. If you want to shorten it, build `SaleDetail` from the rows in memory instead of reading it back.
4. **TS-08-073 has no integration test on purpose.** It is measured by `tools/perf/measure.mjs` in pairs of the same cart with and without a prescription.

