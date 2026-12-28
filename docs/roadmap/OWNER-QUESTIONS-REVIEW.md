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
| R-8 | **New pack price without a new unit price** (added 2026-12-28). When an import file changes only `sellingPrice` of a medicine that has its own price for one unit, that unit price stays, because an empty cell changes nothing (SPEC-03 §8.6). Single tablets then sell at the old price | The unit price stays, and the preview does not mention it | Keep the rule, and show a note on such rows in the preview |

## 2. Known and not corrected

Found by reading, not reproduced. None gives a wrong sale in normal use.

| Subject | Effect |
|---|---|
| Sale paid with two cards | The return offers one card refund with one reference. A terminal may refuse to give back more than one card paid |
| Return or cash movement whose answer was lost | It can be repeated safely only while the page or dialog is open; the point of sale also remembers it after a reload |
| Payment dialog | It closes when the price cannot be calculated for a moment, and typed card references are lost |
| Reclassification into an existing batch with a price of its own | The moved stock takes that price without a message |
| Total in the expiry notification | Rounded once and not for each batch, so it can differ from the report by piasters |
| Reorder level that somebody else created meanwhile | Saving is refused without a button to reload |
| Reference data deleted in the moment a medicine is saved with it | Suspected: answers 500 instead of a clear refusal |
| Patient, user and settings pages | They do not ask before typed values are lost |
| Search of patients | After another user signed in in the same tab, Back can show what the user before searched for |
| New pictures of prescriptions | Not flushed to the disk before the database commits; a power failure in that moment can lose one (go-live check 1.2, power supply) |
| `identity.login_locks` | Keeps a row for each unknown address that somebody tried |
| Alerts after the clock of the server was ahead | A repeated alert can stay silent until that date |
| Backup of files | A file that was copied before is compared by its length only; the monthly restore test finds a damaged one |
