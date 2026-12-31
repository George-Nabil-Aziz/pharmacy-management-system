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
| R-6 | **Old notifications.** Somebody who loses a role or a branch still sees the notifications of that time, some with stock values | They stay visible | Hide them, after the first release. **Built 2026-12-29:** a user sees only the notifications that they could receive today; with the right back they are there again |
| R-7 | **Allergies written as free text** never stop a sale; the cashier sees only how many there are (SPEC-07) | As specified | Keep it, and teach the staff to choose the ingredient from the catalog |
| R-8 | **New pack price without a new unit price** (added 2026-12-28). When an import file changes only `sellingPrice` of a medicine that has its own price for one unit, that unit price stays, because an empty cell changes nothing (SPEC-03 §8.6). Single tablets then sell at the old price | The unit price stays, and the preview does not mention it | Keep the rule, and show a note on such rows in the preview. **Decided 2026-12-28: as recommended, built** |

## 2. Known defects and small limits

All defects that this review had listed here were corrected on 2026-12-28, each with a test except the flush to the disk, which a test cannot see. What is left is small, and none gives a wrong sale in normal use.

| Subject | Effect |
|---|---|
| Dialog of the payment at the point of sale, and dialogs with a password | They do not ask before typed values are lost; the cart stays. All other dialogs and forms ask (corrected 2026-12-29) |
| Record of a patient or their prescriptions, in the history of the browser | After another user signed in in the same tab, Back can open it, with the permissions of that user only. It shows which patient was looked at before |
| Browser that stores nothing (private window, storage blocked) | A return or cash movement whose answer was lost can be repeated safely only while the page is open |
| Sale paid with several cards | The refund is divided over the cards in the order of the payments. To let the staff choose the card, refunds need a new column |
| Drafts of found stock with a selling price, saved before 2026-12-28 | The permission of whoever typed the price was not checked, and is not checked later |
| Address that was tried 1 to 4 times with a wrong password | Its counter stays until the attempts are deleted, 180 days by default |
| Alerts after a clock that was ahead by less than an hour | A repeated alert can stay silent for up to 25 hours |
| Credit limit of a supplier | Goods received and not invoiced yet, and orders that wait for approval, do not count. Several orders together can exceed the limit |
| Draft return to a supplier | It holds its stock without a time limit and without a reminder |
| Posted return to a supplier | It cannot be reversed; a mistake needs an adjustment, and the debit note stays |
| Opening balance of a supplier | It cannot be marked as paid: the payment stays beside it as credit. The total is right |
| Storekeeper and purchase orders | A storekeeper cannot cancel their own draft; the manager does |
| Whoever enters a supplier invoice | May also accept its difference, when they hold both permissions (manager, owner). Nobody is notified that a draft waits for this |

### Added with V1.2 to V1.4 (2026-12-29)

These are limits that were chosen, not defects. The reasons are in [the decisions](../ASSUMPTIONS-AND-OPEN-DECISIONS.md) §2.

| Subject | Effect |
|---|---|
| Blind stocktake | The count page does not show the expected quantity, but a storekeeper can still open the stock pages and look there |
| Two deliveries with the same batch number and expiry date | The stocktake marks such lines. The system cannot know which pack belongs to which delivery, so the counter divides the packs |
| First full stocktake | Start it a few minutes after the opening stock is posted. Directly after it, the start is much slower |
| Two-step sign-in | Off until a user turns it on or the owner requires it. It must be required for owners and managers before the system can be reached from outside the pharmacy |
| The two keys, for two-step sign-in and for national IDs | When a key is lost with the server, the stored national IDs cannot be read any more, and two-step sign-in must be set up again. The keys must be kept outside the server |
| Protection of the audit log | Somebody with full rights on the database who also calculates the whole chain again is not found by the program. Number and hash of the last good check can be written down from the page; there is no automatic copy outside the server |
| Log of requests | Kept for 180 days, which is not a setting. Requests without a valid sign-in and requests that were refused because there were too many are not in it |
| National ID | Collecting it is off until the legal answer (REG-04). When it is on, everybody who may edit patients can show the full number, cashiers included; each time is logged |
| Anonymized patient | The name can still be readable in prescriptions and their images, in reasons and notes that somebody typed on sales and returns, and in the audit log. Backups from before keep the person for 35 days, and after a restore of one the anonymization must be repeated |
| Suggested alternatives | They compare the recorded ingredients and strengths exactly: 0.5 g and 500 mg do not match, and a medicine without recorded ingredients has no suggestions. Alternatives linked by hand always work |
| Expenses | An approval of large expenses exists since 2026-12-29 and is off until the owner sets an amount. Two expenses below the amount need nobody, also when they belong together. A cashier cannot record an expense from their drawer: the manager records a cash out, or the person gets the role of accountant too |
| Files | Reports, medicines and the audit log are saved as CSV, not as XLSX or PDF. Excel opens them, and a page can be printed as PDF |
| Long files made in the background | One after the other, three unfinished ones per user. A file that needs more than 10 minutes fails; choose a shorter period |
| Cash on the dashboard | A manager with an open drawer does not see the cash of that drawer in the total. This keeps the count of the drawer blind |
| Changes of the stock value | The report has a line for rounding, because a batch is rounded as a whole and its movements one by one |
| Speed with much data | Measured on 2026-12-29 with 111,000 sales of a year on the development computer: every limit was met at a pace far above a real pharmacy. One measurement on the server of the pharmacy is still needed before go-live |
