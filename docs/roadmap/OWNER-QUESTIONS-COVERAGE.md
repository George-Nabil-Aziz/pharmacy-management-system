# Questions and hand-over of the branch `work/coverage`

Written on 2026-12-25 while closing the acceptance criteria of US-01 to US-05 and US-10. Nothing below was changed in the code.

## For the owner

| # | Question | Recommendation | Until you decide |
|---|---|---|---|
| 1 | **US-02-01-AC5** asks that a row with the id of another pharmacy is refused, everything is rolled back, and the security log gets `COMMON.TENANT_MISMATCH`. The database refuses and rolls back (composite foreign keys, tested in `TenancyTests`), but the special log entry does not exist. Build it, or defer it with D-02? ([SDD-GAPS](SDD-GAPS.md) §1 already asked.) | Defer it with D-02. With one pharmacy such a row can only come from a programming error, which the foreign key stops, and D-02 brings the full check | It stays the only open criterion of these epics |
| 2 | **US-02-01-AC4** asks for 422 `COMMON.REFERENCE_NOT_FOUND` when a user is given a branch of another pharmacy. US-02-09 and US-01-14 (corrected later) say 404 `ORG.BRANCH_NOT_FOUND`, and the code does that. Is it right that the later text wins? | Yes. Nothing is stored in both cases | The test names US-02-01-AC4 and checks the 404 |

## For the other Claude

1. **`SaleHistoryTests.A_later_change_of_the_tax_mode_does_not_touch_a_completed_sale`** was taken out. The product is right and the test was wrong: it compared the whole `sale` object of the original print and of the copy, but `sale.prints` of the copy contains the original print. US-02-07-AC5 is now proven by `SettingsTests.A_change_of_the_tax_mode_does_not_touch_a_completed_sale`, which compares amounts, taxes, lines and payments. Nothing is left to do.
2. **`OtherOrganizationTests` also covers your modules.** It creates a second pharmacy and calls every route, also those of sales, returns, patients, prescriptions and reports, with ids of the first one. All of them answer 404 like an unknown id, no list shows anything, and no row changes. If you agree, name these criteria in it: US-06-25-AC5, US-08-06-AC5, US-09-01-AC7, US-09-10-AC4, US-09-18-AC4, and the part about another organization in US-06-12-AC8, US-06-16-AC5, US-06-17-AC4 and US-06-18-AC5 (the permission and branch parts are in `AuthorizationTests`). I left your stories alone.
3. **End-to-end helpers:** see "As built" in [E2E-TEST-PLAN](../test-plans/E2E-TEST-PLAN.md) §3. Two traps: a click on a link returns before a lazily loaded page is there, so wait for its heading before filling a field (the list before it may have a field with the same label); and names of people may not contain digits.
