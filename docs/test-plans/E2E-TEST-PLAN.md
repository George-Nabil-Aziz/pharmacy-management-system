# End-to-End Test Plan

> **Amended 2026-11-11 (scope decision, [ADR-011](../architecture/decisions/ADR-011-SINGLE-PHARMACY-DEPLOYMENT.md)):** Chromium only in the first release; the multi-browser matrix and V1 journeys are deferred (D-16). Full add-back procedure: [DEFERRED-SCOPE.md](../roadmap/DEFERRED-SCOPE.md).

**Version:** 1.0 (2026-11-10) · **Parent:** [MASTER-TEST-STRATEGY.md](MASTER-TEST-STRATEGY.md)
**Tool:** Playwright (TypeScript) against the full Docker Compose stack seeded with the demo dataset ([TEST-DATA-STRATEGY §4](TEST-DATA-STRATEGY.md)).

## 1. Scope and principles

- E2E tests cover **critical user journeys** across modules through the real UI. Rules and edge cases belong in the integration and component tests. E2E proves the pieces work together for a real role, in Arabic and English.
- Each journey runs in **two locales**:
  - `ar`: RTL, Arabic UI, Latin digits by default;
  - `en`: LTR.
  The core POS journey also runs in dark theme.
- Browsers: Chromium for every nightly run. WebKit and Firefox run on the release candidate.
- Selectors use `data-testid` or accessible roles and names, never CSS structure, so that RTL mirroring does not break tests.
- Each journey asserts UI state **and** verifies backend effects through read APIs: stock, documents, audit entries.
- Barcode scanning is simulated as keyboard-wedge input (characters plus Enter) per the SPEC-06 assumption.

## 2. Journeys

### 2.1 MVP journeys (release gate G8)

| ID | Journey | Role(s) | Stories | CS |
|---|---|---|---|---|
| E2E-01 | Login, refresh across idle period, logout; locked account message | Cashier | US-01-02, US-01-03, US-01-04, US-01-07 | — |
| E2E-02 | Owner configures branch settings (near-expiry 60 days), invites a cashier, assigns branch, cashier accepts invitation and logs in | Owner, Cashier | US-02-07, US-01-11, US-01-14 | — |
| E2E-03 | Create medicine with two barcodes, pack size 20, split-pack allowed, Rx-only; set price; search it in Arabic with normalized spelling | Pharmacist | US-03-04, US-03-06, US-03-07, US-03-09, US-03-11 | — |
| E2E-04 | Direct goods receipt: two batches with different expiries; post; stock card shows two `Receipt` movements | Inventory staff | US-05-04, US-05-05, US-05-06, US-04-08 | — |
| E2E-05 | **Core POS sale**: open cash session → scan barcode → add pack and units → line discount within limit → cash + card split → print 80 mm receipt; stock deducted FEFO from the earliest batch | Cashier | US-06-08, US-06-02, US-06-03, US-06-06, US-06-12, US-06-13, US-06-16, US-04-04 | — |
| E2E-06 | Discount above limit requires manager override at the POS | Cashier, Manager | US-06-07, US-01-17 | — |
| E2E-07 | Expired batch not offered; only stock is expired → POS shows insufficient sellable stock | Cashier | US-06-12, US-04-15 | CS-02 |
| E2E-08 | Card payment not confirmed / cashier cancels payment dialog → no sale, stock unchanged | Cashier | US-06-13 | CS-09 |
| E2E-09 | Partial return of a sale, then return of the remainder; third attempt blocked; refund in cash; pharmacist inspects and restocks one line, discards another | Cashier, Pharmacist | US-06-21, US-06-23, US-06-24 | CS-05 |
| E2E-10 | Void the last sale in the same session; stock restored | Manager | US-06-20 | — |
| E2E-11 | **Prescription flow**: register Rx with image for patient with allergy; pharmacist verifies; POS dispenses 30 of 60 tablets with allergy alert acknowledged; next day dispenses remaining 30; status FullyDispensed | Pharmacist | US-08-03, US-08-05, US-08-08, US-08-12, US-06-25, US-06-27, US-07-07 | CS-04 |
| E2E-12 | Rx-only medicine without prescription blocked at POS; controlled medicine by cashier blocked | Cashier | US-06-26, US-08-13 | CS-13 |
| E2E-13 | Stock adjustment above threshold requires approval by a different user; approval posts movement | Inventory staff, Manager | US-04-11, US-04-12 | — |
| E2E-14 | Close cash session with blind count; variance above tolerance requires note; Z-report printed | Cashier | US-06-10, US-09-07 | — |
| E2E-15 | Reports: daily sales, gross profit, stock valuation, near-expiry; CSV export; numbers match seeded golden totals | Owner, Accountant | US-09-03, US-09-05, US-09-08, US-09-10, US-09-18 | — |
| E2E-16 | Notifications: near-expiry and low-stock appear in notification center after nightly job | Manager | US-10-09, US-10-13 | — |
| E2E-17 | Language and theme switch persists across sessions; RTL layout of POS and invoice | Any | US-10-20, US-10-21, US-10-23 | — |
| E2E-18 | Branch isolation in UI: cashier of branch A cannot open branch B pages (deep link shows 403 page); other organization's sale URL shows 404 page | Cashier | US-02-10, US-01-10 | CS-07, CS-08 |
| E2E-19 | Audit search shows the void, the override, and the adjustment from previous journeys | Owner | US-10-04 | — |
| E2E-26 | Stock levels, stock card with its file, correction and own price of a batch, reorder levels by hand and from a file, low stock, reconciliation on demand; each page fits a screen of 375 px | Cashier, Inventory staff, Manager, Owner | US-04-01, US-04-07, US-04-08, US-04-14, US-04-16, US-04-18 | — |
| E2E-27 | A new pharmacy imports its medicines at 375 px (errors with rows, preview, confirmation, the same file again), then their first stock, and a cashier finds one at the point of sale with another Arabic spelling | Owner, Cashier | US-03-14, US-03-15, US-04-10, US-03-11 | CS-11 |
| E2E-40 | Chronic condition refused without consent, then recorded with an Arabic-Indic year and closed; a note with its correction; past medicines and prescriptions; the access log has every reading; a cashier sees only the sales | Pharmacist, Cashier | US-07-08, US-07-09, US-07-10, US-07-11 | — |
| E2E-41 | National ID masked and revealed; the copy of the data made in the background and downloaded; wrong and right confirmation of the anonymization; name, number, phone search and copy are gone, the sale stays | Owner | US-07-13, US-07-16, US-07-17 | — |
| E2E-70 | A second file of the same person: the warning with the masked patient, added all the same; found in the list of possible duplicates; compared side by side and merged with a reason; allergy, sale and timeline of both in one file; the old address leads there, and the point of sale warns with the allergy of the merged file | Owner, Pharmacist | US-07-12, US-07-14, US-07-15 | — |
| E2E-42 | An alternative linked from the suggestions, and offered at the point of sale when the medicine is out of stock | Pharmacist | US-03-13, US-06-01-AC5 | — |

### 2.2 V1 journeys

| ID | Journey | Stories | CS |
|---|---|---|---|
| E2E-20 | Purchase order → approval → partial receipt (60/100) → remaining receipt → supplier invoice match | US-05-09, US-05-10, US-05-12, US-05-13, US-05-14 | CS-03 |
| E2E-21 | Transfer A1 → A2: request, approve (reservation), dispatch, short receipt, in-transit view | US-04-19 … US-04-22 | CS-06 |
| E2E-22 | Stocktake with blind count by scanner and keyboard, a found batch, a recount, a sale meanwhile; approval by another person (built 2026-12-28) | US-04-23 … US-04-25 | — |
| E2E-23 | Supplier return from a specific supplier's batch and payment allocation | US-05-16 … US-05-19 | — |
| E2E-24 | Real-time notification arrives without refresh; reconnect catch-up (built as E2E-50) | US-10-12 | — |
| E2E-25 | MFA enrollment and login for Owner | US-01-18, US-01-19 | — |
| E2E-50 | A stock document that waits is told to the manager at once and after a break of the connection; the owner changes who receives a kind of notification (added 2026-12-29) | US-10-10, US-10-11, US-10-12 | — |
| E2E-51 | The owner reads the state of the server and records a restore drill; a manager does not see the page (added 2026-12-29) | US-10-24 | — |
| E2E-60 | A known allergy is acknowledged at the verification and not asked again; a substitute is approved and sold from a picked batch; labels of 50 × 30 mm with nothing cut off; a refill; the invoice data has no patient (added 2026-12-29) | US-08-16, US-08-17, US-08-18, US-08-19, US-06-15, US-06-30 | — |
| E2E-28 | A pharmacist quarantines a batch and releases it; the owner recalls the number, and a delivery with it is refused (added 2026-12-28) | US-04-17, US-05-06 | — |
| E2E-29 | A manager pays an expense from the own drawer, keeps the receipt and reverses it; the drawer and the expenses report know both (added 2026-12-29) | US-09-14, US-09-15 | — |
| E2E-30 | The owner starts with the figures of today, finds the same in the reports, and has the file of a long period made in the background (added 2026-12-29) | US-09-04, US-09-19 … US-09-21 | — |
| E2E-70 | A manager records a large expense from the own drawer; it waits, the accountant opens it from the notification and approves it, and only then the drawer and the report know it (added 2026-12-29) | US-09-16 | — |
| E2E-71 | The owner finds yesterday's voids of a cashier and opens their audit entries, chooses a daily digest for one kind of notification, and reads the four analyses (added 2026-12-29) | US-10-07, US-10-15, US-09-22 | — |

### 2.3 Concurrency journey (UI level, release candidate)

| ID | Journey | CS |
|---|---|---|
| E2E-C1 | Two browser contexts (two cashiers) add the last unit and press Pay at the same time (synchronized by a test barrier): one receipt printed, the other sees an "insufficient stock" message with refreshed availability | CS-01 |
| E2E-C2 | Double-click / network retry on Pay (request intercepted and replayed) produces one sale and one invoice number | CS-11 |

## 3. Data and environment

> **As built (2026-12-25).** `npm run e2e` in `web` (once before: `npx playwright install chromium`; the server of `tools/db-local` must be running). It creates the database `pharmacy_e2e` again, provisions the pharmacy with the command of the deployment, builds the web application and the API, and serves the build with `vite preview`, so the content security policy applies. Every journey is one test that runs in the projects `ar` and `en`; an error of the page or a violation of that policy fails it. E2E-01 to E2E-19 and E2E-26 exist. `pages.e2e.ts` opens every page of the pages list in `pages.ts` on a desktop and a phone and fails when one does not open, is wider than the screen or shows the key of a missing text; add new pages there. With `PHARMACY_E2E_PICTURES=<folder>` it also saves a picture of each. `web/tests/e2e/pharmacy.ts` has what a new journey needs: `journey.user(role)`, `journey.signIn`, elements by their text key, `api`, `createMedicine`, `createSupplier`, `scan`, `lastEmail`. The variables of `web/tests/e2e/environment.ts` change ports and database, and `PHARMACY_E2E_BUILT=1` skips both builds. There is no demo dataset and no time travel yet.

- Nightly re-seed of the demo dataset. Each journey creates its own medicines and batches through API helpers, with a unique run suffix, so journeys can run in parallel without collisions.
- The clock is controlled through a test-only time-travel endpoint, enabled only in E2E builds. It is used for the next-day dispensing in E2E-11 and the nightly jobs in E2E-16.
- Printing is captured by intercepting the print preview HTML, and assertions are made on content: Arabic text, totals, invoice number, the "COPY" marking.

## 4. Reporting and gates

- Playwright HTML report, plus trace and video on failure, published as CI artifacts.
- **G8:** 100% of §2.1 journeys pass in both `ar` and `en` on the release candidate. A flaky journey blocks release until fixed.
- E2E-C1 and E2E-C2 must pass 20 consecutive runs on the release candidate.

## 5. As built (2026-12-25)

### 5.1 Running the journeys

The PostgreSQL server of `tools/db-local` has to run. Then, in `web`:

```powershell
npm ci
npx playwright install chromium     # once
npm run e2e                         # everything, in Arabic and English
npm run e2e -- -g E2E-05            # one journey
npm run e2e -- --project=ar sale    # one file in one language
npm run e2e -- -g "E2E-C" --repeat-each=20   # gate G8 for the concurrency journeys
```

A run builds the API and the web application, creates its database again, sets the pharmacy up with the provisioning command, and stops both servers at the end. Two runs on one computer need ports and a database of their own: `PHARMACY_E2E_API_PORT` (5091), `PHARMACY_E2E_WEB_PORT` (5191) and `PHARMACY_E2E_DATABASE` (`pharmacy_e2e`; the name has to contain `e2e`, because every run drops the database). `PHARMACY_E2E_BUILT=1` uses the API and the web application that are already built. A failure leaves its trace in `web/node_modules/.tmp/e2e`.

On Windows use Node 24.24 or later. Node 24.15 sometimes ends without a message (exit code 3221226505, `0xC0000409`) when it opens many connections; then a journey fails with "worker process exited unexpectedly" or every later one with "fetch failed". It happens without the application too: 1,500 HTTP requests in a small script ended like this in 3 of 36 processes, and in none of 120 with Node 24.24. WebSockets that are cut make it likelier (2 of 5 processes with up to 3,000 of them, none of 4 with as many HTTP requests, 2026-12-29). So only journeys with the tag `@live` (E2E-50, E2E-51) open the real line for notifications; in the others nobody answers it, and the page asks every minute.

### 5.2 Writing a journey

- `web/tests/e2e/pharmacy.ts` has the sign-in, the users and the texts; `counter.ts` has the data and the screens of selling. Each journey creates its own medicines, stock and users through the API.
- A journey that sells or returns takes `test` from `counter.ts`. The daily sales report has no filter, so E2E-15 waits until nobody else sells, and the others wait for it.
- Any error of a page and any violation of its content security policy fails the journey. The application is the built one, because only that has the policy.
- `window.print` is replaced by a counter. The element `.print-area` is read with the look it has on paper.

### 5.3 Differences from this plan

| Plan | First release | Decision |
|---|---|---|
| Docker Compose stack, demo dataset seeded every night (header, §3) | Local servers and an empty, provisioned pharmacy for every run; each journey prepares its own data | D-05, D-08 |
| WebKit and Firefox on the release candidate (§1) | Chromium | D-16 |
| Test-only endpoint that moves the clock (§3) | Not built: tests put no hooks into the application (decision of 2026-12-24 about injected failures). In E2E-11 another pharmacist dispenses the second half on the same day. The integration tests cover the second visit (US-08-12-AC3) and, with their own clock, the business dates | ASSUMPTIONS-AND-OPEN-DECISIONS §2 |
| E2E-07: stock that may not be sold | Only expired stock. Quarantine has its own journey (E2E-28), and the do-not-sell window is a setting of the whole branch; the integration tests cover both | US-04-17, D-17 |
| E2E-12: controlled medicine by a cashier, also while `EnforcePrescriptionForRxOnly` is off (US-06-26-AC4) | Only while it is on: the setting belongs to the whole organization, and the journeys run side by side. The integration tests cover the other case | D-01 |
| E2E-15: totals of the seeded data | The figures of the reference period in SPEC-09 §6.3, with everything on one day. Profit, stock value and expiring stock are read for a category of the journey; of the daily sales, what was there before is taken off | D-05 |
| E2E-16: "after nightly job" | The journey removes the records "already looked" and "already told today" from its own database, so that the expiry job tells again at once. Before 06:00 in Cairo it is skipped, because nothing is told then | FR-10-026 |
| E2E-18: a sale of another organization and a branch of the same one | Ids that do not exist, which answer 404. The 403 for a branch without assignment is in the integration tests, and `OtherOrganizationTests` calls every route with the ids of a second pharmacy | D-01, D-03 |

## 6. Manual exploratory and UAT sessions

Before each release, a pharmacist SME runs 2-hour exploratory sessions in Arabic covering the following, with findings logged as defects:
- dispensing;
- returns;
- controlled medicines;
- receipt readability on an 80 mm thermal printer;
- keyboard-only POS use with a real USB barcode scanner.
