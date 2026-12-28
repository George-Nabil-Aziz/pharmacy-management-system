# Questions for the owner: final review

Written on 2026-12-27, when the whole first release was reviewed. Nothing was decided or changed for these, except where the last column says so. Earlier questions: [coverage](OWNER-QUESTIONS-COVERAGE.md), [operation](OWNER-QUESTIONS-OPS.md).

## 1. Questions

| # | Question | Before the decision | Recommendation |
|---|---|---|---|
| R-1 | **Found stock with a cost of 0.** An adjustment needs a second person above a value, and the value uses the cost that is typed for found stock. With a cost of 0 any quantity stays below it, unless the medicine is controlled | No second person | Ask for approval when the typed cost is 0 or below the last purchase cost. **Decided 2026-12-27: as recommended, built** |
| R-2 | **Bonus goods set the last purchase cost to 0.** A receipt line with only bonus packs or 100% discount does that (FR-05-019 as written), and found stock then takes 0 as its cost | Cost 0 | Leave such lines out of the last purchase cost. **Decided 2026-12-27: as recommended, built** |
| R-3 | **Correcting an expiry date to a later one** makes expired stock sellable again, below the threshold without a second person | No second person | Always ask for approval when expired stock becomes sellable. **Decided 2026-12-27: as recommended, built** |
| R-4 | **The blind count of the drawer.** A count that differs too much and has no note is refused, and nothing records it. A cashier can try amounts until one is accepted, which hides a shortage | No trace | Audit every refused count and show the number of attempts to the manager. **Decided 2026-12-27: as recommended, built** |
| R-5 | **The approval limit of returns** counts each return alone: two returns of 900 on one sale need nobody, one of 1,800 does | Each return alone | Add up all returns of the same sale. **Decided 2026-12-27: as recommended, built** |
| R-6 | **Old notifications.** Somebody who loses a role or a branch still sees the notifications of that time, some with stock values | They stay visible | Hide them, after the first release |
| R-7 | **Allergies written as free text** never stop a sale; the cashier sees only how many there are (SPEC-07) | As specified | Keep it, and teach the staff to choose the ingredient from the catalog |
| R-8 | **New pack price without a new unit price** (added 2026-12-28). When an import file changes only `sellingPrice` of a medicine that has its own price for one unit, that unit price stays, because an empty cell changes nothing (SPEC-03 §8.6). Single tablets then sell at the old price | The unit price stays, and the preview does not mention it | Keep the rule, and show a note on such rows in the preview. **Decided 2026-12-28: as recommended, built** |

## 2. Known defects

All defects that this review had listed here were corrected on 2026-12-28, each with a test except the flush to the disk, which a test cannot see. What is left is small, and none gives a wrong sale in normal use.

| Subject | Effect |
|---|---|
| Dialogs, and the forms of suppliers and medicines | They do not ask before typed values are lost. The pages of patients, users and settings do |
| Record of a patient or their prescriptions, in the history of the browser | After another user signed in in the same tab, Back can open it, with the permissions of that user only. It shows which patient was looked at before |
| Browser that stores nothing (private window, storage blocked) | A return or cash movement whose answer was lost can be repeated safely only while the page is open |
| Sale paid with several cards | The refund is divided over the cards in the order of the payments. To let the staff choose the card, refunds need a new column |
| Drafts of found stock with a selling price, saved before 2026-12-28 | The permission of whoever typed the price was not checked, and is not checked later |
| Selling price in opening balances and their import | Needs no price permission. No role can use this today; decide it together with custom roles (US-01-09) |
| Address that was tried 1 to 4 times with a wrong password | Its counter stays until the attempts are deleted, 180 days by default |
| Alerts after a clock that was ahead by less than an hour | A repeated alert can stay silent for up to 25 hours |
| Credit limit of a supplier | Goods received and not invoiced yet, and orders that wait for approval, do not count. Several orders together can exceed the limit |
| Draft return to a supplier | It holds its stock without a time limit and without a reminder |
| Posted return to a supplier | It cannot be reversed; a mistake needs an adjustment, and the debit note stays |
| Opening balance of a supplier | It cannot be marked as paid: the payment stays beside it as credit. The total is right |
| Storekeeper and purchase orders | A storekeeper cannot cancel their own draft; the manager does |
| Whoever enters a supplier invoice | May also accept its difference, when they hold both permissions (manager, owner). Nobody is notified that a draft waits for this |
