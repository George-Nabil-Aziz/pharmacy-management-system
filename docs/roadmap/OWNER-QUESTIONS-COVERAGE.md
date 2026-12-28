# Questions and hand-over of the branch `work/coverage`

Written on 2026-12-25 while closing the acceptance criteria of US-01 to US-05 and US-10. Nothing below was changed in the code.

## For the owner

| # | Question | Recommendation | Until you decide |
|---|---|---|---|
| 1 | **US-02-01-AC5** asks that a row with the id of another pharmacy is refused, everything is rolled back, and the security log gets `COMMON.TENANT_MISMATCH`. The database refuses and rolls back (composite foreign keys, tested in `TenancyTests`), but the special log entry does not exist. Build it, or defer it with D-02? ([SDD-GAPS](SDD-GAPS.md) §1 already asked.) | Defer it with D-02. With one pharmacy such a row can only come from a programming error, which the foreign key stops, and D-02 brings the full check | **Decided 2026-12-28: deferred with D-02** ([DEFERRED-SCOPE](DEFERRED-SCOPE.md) §5) |
| 2 | **US-02-01-AC4** asks for 422 `COMMON.REFERENCE_NOT_FOUND` when a user is given a branch of another pharmacy. US-02-09 and US-01-14 (corrected later) say 404 `ORG.BRANCH_NOT_FOUND`, and the code does that. Is it right that the later text wins? | Yes. Nothing is stored in both cases | The test names US-02-01-AC4 and checks the 404 |
| 3 | **Answered by the plan (T-3.5): all these screens are built, with E2E-13 and E2E-26.** The question was: **There are no screens for stock.** Opening balances (US-04-09, US-04-10), adjustments, write-offs and their approval (US-04-11 to US-04-13), the stock overview and stock card (US-04-07, US-04-08), batches, reorder levels and reconciliation exist only on the server. T-3.5 of the plan says "queries + UI" and NFR-04-011 speaks of "all inventory screens". Without them nobody in the pharmacy can enter the first stock, write off expired medicines or correct a count. Which screens belong to the first release? | Build at least the opening balance import, the adjustments and write-offs with their approval, and the stock overview before go-live. E2E-13 cannot be written without them | Not built: it is a scope decision and several days of work |
| 4 | **Found stock with a selling price:** an inventory keeper has no permission to change prices, but may enter a selling price for a found batch, which is then sold at that price without approval. Should this need `catalog.prices.update`, as changing the price of a batch does (FR-04-042)? | Yes: refuse the price without that permission | **Decided 2026-12-28: as recommended** |
| 5 | **Low stock of deactivated medicines:** a medicine with its own reorder level still raises a low-stock notice and an order suggestion after it was deactivated. Leave such medicines out? | Yes. No rule says it, and BR-03-005 forbids ordering them | **Decided 2026-12-28: as recommended** |
| 6 | **Edited users:** when a user signs in while an administrator edits them, saving answers "changed by someone else" (412), because the time of the last sign-in is in the same row. Nothing is lost; the administrator repeats the change. Correct it? | Later: it needs a migration and happens rarely | **Corrected 2026-12-28** without a migration: the version of a user no longer contains the time of the last sign-in |

## Defects found and corrected on this branch

Each has a test that failed before. Most were found by reading, some need a program and not a screen to happen.

| Defect | Test |
|---|---|
| Whoever changed the lines of an adjustment or write-off could approve it, if somebody else had begun and submitted it (BR-G-28). Migration `0006_InventoryDocumentEditors.sql` | `InventoryCorrectionTests.Whoever_changed_the_draft_cannot_approve_it` |
| A manager's approval could still be used after the manager was deactivated, lost the role or the branch (BR-01-015) | `ManagerOverrideTests.An_approval_ends_with_the_rights_of_the_approver` |
| An import row with `12,50` instead of `12.50` was accepted with every later value one column too far: wrong stock without a message. Row numbers of errors were wrong after an empty row | `InventoryOpeningBalanceTests.A_row_with_more_cells_than_columns_…` |
| Another selling price for a batch that is already in stock was ignored silently | `InventoryOpeningBalanceTests.Another_price_for_a_batch_in_stock_is_reported` |
| Addresses of requests, with the searched names and telephone numbers of patients, were written to the log (SECURITY-ARCHITECTURE §9) | `InvalidInputTests.Addresses_of_requests_are_not_logged` |
| A password reset link asked for earlier still worked after the user changed the password | `PasswordResetTests.Changing_the_password_ends_an_earlier_link` |
| A new user could not sign in, and nobody could unlock them, when wrong sign-ins with that address had been tried before | `LockoutTests.A_new_user_does_not_inherit_the_lock_of_the_address` |
| A money setting with a line break was stored and then stopped every operation that reads it, for example closing a cash session | `SettingsTests.A_value_that_could_not_be_read_again_is_refused` |
| A line break in the name of the pharmacy made all invitations undeliverable | `InvalidInputTests.A_name_with_a_line_break_is_refused` |
| Expiry `12/9999`, a NUL character and a broken upload answered 500; 413 and 415 of the framework had no code | `InvalidInputTests` |
| A job that timed out stopped all jobs after it | `JobSchedulerTests.A_job_that_times_out_does_not_stop_the_others` |
| The strength text of a medicine stayed old when two ingredients had the same position | `CatalogCompositionTests.Rows_with_the_same_position_…` |
| The sign-in page appeared although the session was alive, when the server restarted or refused a renewal (30 page loads in a minute). Now the page says so and offers to try again | `App.test.tsx`, *offers to try again when the session cannot be checked* |
| A page opened from the menu started where the page before it was scrolled to, so its title was out of sight (corrected on `work/ops`) | `pages.e2e.ts`, *a page opened from the menu starts at its top* |
| On a phone the menu filled the first screen of every page (`main` corrected it at the same time; its version is kept) | `pages.e2e.ts` opens the 30 pages of these modules in both languages, on a desktop and a phone |
| Imports and exports of stock files had no limit; SPEC-04 §17 and US-04-10 ask for 10 an hour per user | `InvalidInputTests.Files_are_limited_to_ten_an_hour_for_each_user` |
| A reconciliation run on demand was not audited unless it found something (SPEC-04 §17) | `InventoryReconciliationTests.A_run_on_demand_is_audited` |

Known and not corrected, because it is far from real use: more than 2,147,483,647 base units of one medicine overflow, and a branch code that is changed in the same instant as the very first document may leave the old code in that number.

## For the other Claude

**Done on 2026-12-25:** the criteria of point 2 are named, and the tests of tax rates and of a sale with foreign ids are added. Question 3 is answered by the plan (T-3.5, E2E-13): all these screens are built.

1. **`SaleHistoryTests.A_later_change_of_the_tax_mode_does_not_touch_a_completed_sale`** was taken out. The product is right and the test was wrong: it compared the whole `sale` object of the original print and of the copy, but `sale.prints` of the copy contains the original print. US-02-07-AC5 is now proven by `SettingsTests.A_change_of_the_tax_mode_does_not_touch_a_completed_sale`, which compares amounts, taxes, lines and payments. Nothing is left to do.
2. **`OtherOrganizationTests` also covers your modules.** It creates a second pharmacy and calls every route, also those of sales, returns, patients, prescriptions and reports, with ids of the first one. All of them answer 404 like an unknown id, no list shows anything, and no row changes. If you agree, name these criteria in it: US-06-25-AC5, US-08-06-AC5, US-09-01-AC7, US-09-10-AC4, US-09-18-AC4, and the part about another organization in US-06-12-AC8, US-06-16-AC5, US-06-17-AC4 and US-06-18-AC5 (the permission and branch parts are in `AuthorizationTests`). I left your stories alone.
3. **End-to-end helpers:** see "As built" in [E2E-TEST-PLAN](../test-plans/E2E-TEST-PLAN.md) §3. Two traps: a click on a link returns before a lazily loaded page is there, so wait for its heading before filling a field (the list before it may have a field with the same label); and names of people may not contain digits.
