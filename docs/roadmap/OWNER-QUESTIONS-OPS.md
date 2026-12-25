# Questions for the owner: operation

Written on the branch `work/ops`. Nothing was decided or changed for these; the line "Now" says what the safe choice does until you answer.

| # | Question | Now | Recommendation |
|---|---|---|---|
| 1 | NFR-G-05 asks for at most 15 minutes of lost data by archiving the write-ahead log (point-in-time recovery). Is a full backup every 10 minutes enough instead? | A full backup every 10 minutes, which loses at most 10 minutes and the duration of one backup. A restore to an exact second is not possible | Yes for the first release: far simpler to operate and to restore. Come back to it when one backup takes more than about 2 minutes. RELEASE-PLAN §7 item 6 then needs the words "or restore of a backup" |
| 2 | The backups contain health data. How are they protected? | The script does not encrypt; the folder is open only to administrators | BitLocker on the backup disk, and on the disk that leaves the pharmacy |
| 3 | Who keeps the copy outside the pharmacy, and how often is it made? | No copy is made outside | A second encrypted disk, changed every week, kept by the owner |
| 4 | Backups are kept 35 days (all of the last 48 hours, then one a day). Do legal rules ask for longer or for shorter? | 35 days, as in NFR-G-05 and DEPLOYMENT-ARCHITECTURE | Keep 35 days until REG-05 is answered |
| 5 | Who looks at the daily check? The server sends no alarm to anybody | Problems are only in the log and in the Windows event log | Name one person and one replacement. An alarm by e-mail can be built when the mail server exists |
| 6 | A person with administrator rights on the server can give an owner a temporary password (`reset-owner-password`). Is that wanted? | It exists, only works for owners, needs the server itself, and is in the audit log as "by the operator" | Keep it: without it a pharmacy with one owner and no e-mail is locked out for good. Whoever has these rights could change the database anyway |
| 7 | The proof with the real `pg_dump` and `pg_restore` needs the PostgreSQL programs for Windows. They are not on this computer, and no official npm package has them. May they be installed or unpacked (postgresql.org, about 300 MB)? | Not downloaded. The scripts were tested with stand-ins, and the page of evidence says so | Yes. Then run `scripts/server/tests/rehearse.ps1 -PgBin <folder>`; it takes a few minutes |

## For the other Claude

**Both corrected on 2026-12-25**, with tests; the exceptions in the two suites are gone.

1. **Prescriptions: a server error for a list with an empty entry.** `POST /branches/{id}/prescriptions` with `{"items":[null]}` answers 500 instead of 400. Found by `HostileRequestTests.Hostile_bodies_are_refused_without_a_server_error`; the line in `Reported` of that test goes away with the correction. All other endpoints of your modules pass.
2. **Point of sale: the total has a role that a list does not allow.** In `web/src/pages/pos/Totals.tsx` the `<dd role="status">` breaks the list for screen readers (axe: `definition-list`, serious). Put the status inside the `<dd>`: `<dd><span role="status">…</span></dd>`. The line in `REPORTED` of `web/tests/e2e/accessibility.e2e.ts` goes away with the correction. All other pages of yours pass.
