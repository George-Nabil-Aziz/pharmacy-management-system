# Opening Balance Import

**Date:** 2026-12-25 · **Covers:** T-9.5, US-04-09, US-04-10, FR-04-034, risk R-10, RELEASE-PLAN §7 item 5

How the stock that is already on the shelves comes into the system before the first sale, and how to prove that it is right. The rehearsal at the end was done with invented data.

## 1. What must be decided or ready first

- **The medicines.** A line can only name a medicine that is in the catalog and active. Import the medicines first (US-03-14, US-03-15, since 2026-12-27): the owner opens Medicines, then "Import from a file", and sees a preview before anything is saved ([user guide](../user-guide/owner.md)). A file has at most 20,000 rows. Use the same barcodes or codes in both files, because the stock finds its medicine by them. Without a barcode, give the medicine a code of your own.
- **Screen or tool.** The page "Opening balances" (menu group Stock) types, imports, posts and locks the first stock, for a file of up to 5,000 lines ([user guide](../user-guide/manager.md)). The tool below does the same through the API and adds what the page does not have: files of any length, the comparison with the count, and a guard against importing a file twice. It needs Node.js 22 or later and nothing else.
- **The count.** Count the shelves and write one line for each medicine, batch number and expiry date. This list is the truth that everything is compared with, so two people check it. Do not sell between the count and the end of step 5.
- A user with `inventory.opening-balances.manage` (owner or manager), and a second one for corrections above the approval threshold.
- A backup ([scripts/server](../../scripts/server/backup.ps1)). Posted stock cannot be deleted, only corrected.

## 2. The files

Two CSV files in UTF-8, with a comma or a semicolon between the columns: `typed.csv` for the import, and `counted.csv` with the count. They are worth something only when they are written independently. When both are the same file, the comparison only proves that the import is complete, not that the stock is right.

| Column | Content |
|---|---|
| `medicineCode` | Code or barcode of the medicine |
| `batchNumber` | 1 to 40 letters, digits, `-`, `/` or `.` |
| `expiry` | `2027-03-31`, or `03/2027` for the last day of the month |
| `unitCost` | Cost of one **base unit** (a tablet, not a pack), with a point: `4.25`. Not needed in `counted.csv` |
| `quantity` | A whole number above 0 |
| `unit` | `base` (default) or `pack` |
| `sellingPriceOverride` | Optional: price of a pack of this batch |

In Excel, format the columns as text before typing. Otherwise it changes batch numbers and dates.

## 3. The steps

In PowerShell on the server, in the folder of the repository. The password is asked for and is not stored:

```powershell
$env:PMS_URL = 'http://127.0.0.1:5080'      # address of the API on the server itself
$env:PMS_EMAIL = 'name@pharmacy.example'
$env:PMS_PASSWORD = [Net.NetworkCredential]::new('', (Read-Host 'Password' -AsSecureString)).Password
$tool = 'tools/perf/opening-balance.mjs'
```

1. **Try it:** `node $tool import --file typed.csv`. The server reads the file and saves a draft, which is not stock. One wrong line refuses the whole file (US-04-10-AC2). The wrong lines are then in `typed.csv.refused.csv` with their line number and reason. A file with more than 5,000 lines is sent in parts.
2. **Correct and post:** correct the lines in `typed.csv` and repeat step 1 until nothing is refused. Then `node $tool import --file typed.csv --post`. To post the right lines at once and the others later, add `--skip-refused`, correct `typed.csv.refused.csv`, remove its last two columns and import it as a file of its own.
3. **Look at the message "lines repeat a medicine, batch, expiry date and cost".** The server adds their quantities up. That is right for one batch on two shelves and wrong for a line that was typed twice.
4. **Compare:** `node $tool reconcile --file counted.csv`. It prints the figure of section 4 and writes the differences to `counted.csv.differences.csv`.
5. **Correct the differences** and compare again, until every difference is explained and the figure is at least 99.5%:

   | Difference | Correction |
   |---|---|
   | Too little, or missing | Another opening balance file with only the missing quantity |
   | Too much, or only in the system | Stock adjustment, `Decrease`, reason `DataEntryError` |
   | Right quantity, wrong batch number or expiry date | Stock adjustment with the reason `Reclassification`. A new line with the right date is refused, because the number is known with another one (`INVENTORY.BATCH_EXPIRY_MISMATCH`) |

6. **Run the reconciliation** of balances and ledger: `POST /api/v1/inventory/reconciliation-runs` must report 0 open findings.
7. **Lock:** `node $tool lock --yes`. After that nobody can post an opening balance in this branch. It cannot be undone (OD-04-04), so do it only when the owner accepted the figure.
8. `Remove-Item Env:PMS_PASSWORD`, and keep the two files and the differences with the go-live papers.

**Never import a file twice.** The server cannot tell a repeated file from a second delivery of the same batch and adds it to the stock: in the rehearsal 7 units became 14. The tool leaves `typed.csv.posted.json` beside the file and refuses the same content the second time, also when the posting of a file with several parts stopped halfway. The note then says which documents are posted. Somebody who uses the API directly, or another computer, is not protected.

## 4. The figure

- A **line** is one medicine, batch number and expiry date. Several rows of one batch are one line, also with different costs.
- A line **matches** when the system holds exactly the counted number of base units.
- **Match = matching lines ÷ (counted lines + lines that only the system has).** Stock that nobody counted therefore lowers the figure. It is cut off after three decimals, never rounded up.
- Refused lines are not left out: until they are imported they count as missing.
- The figure compares quantities, not costs. A wrong cost does not lower it. Compare the valuation report with the books for that.
- The goal is at least 99.5% (R-10). The figure alone is not enough: one line with a wrong expiry date can hurt a patient, so every difference is corrected or explained.

## 5. Rehearsal

`node tools/perf/rehearse-import.mjs` creates a database of its own, provisions a pharmacy, creates 1,500 medicines and 6,000 counted lines, writes a typed file with mistakes and goes through the steps above with the real API. Result of 2026-12-25:

| Step | Lines not imported | Wrong lines | Matching | Lines | Match |
|---|---|---|---|---|---|
| 1. File as typed | 6,005 | 6,000 | 0 | 6,000 | 0.000% |
| 2. Right lines imported | 57 | 106 | 5,909 | 6,015 | 98.237% |
| 3. Refused lines corrected | 0 | 54 | 5,961 | 6,015 | 99.102% |
| 4. Differences corrected | 0 | 0 | 6,000 | 6,000 | 100.000% |

- **What the server sees:** all 57 planted lines were refused with the right line number, and no right line was: unknown medicine (10), inactive medicine (3), impossible expiry date (8), zero (8) or negative quantity (4), decimal comma (8), missing batch number (4), formula (2), one batch with two expiry dates (5 pairs).
- **What it cannot see:** 39 wrong but possible lines (a digit too many, another possible expiry date, a wrong batch number, the code of another medicine, packs entered as units, a line typed twice) and 6 forgotten lines. After step 3 no error message was left, and the stock was still below the goal with 54 differences. **Only the comparison with the count finds them.**
- The 100% of step 4 shows that every kind of difference can be corrected. It is not a forecast: the rehearsal knows the truth, a real count has its own mistakes.
- Times: at most 1 second for the import of a file with 5,000 lines (limit 10 seconds) and 4 to 6 seconds for posting 4,937 lines (limit 30 seconds), while other programs kept the computer busy.

The real rehearsal with a copy of the pharmacy's own files, and the physical count itself, are still to be done by the pharmacy (RELEASE-PLAN §7 item 5).
