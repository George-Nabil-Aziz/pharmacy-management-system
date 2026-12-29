# Go-live checklist

**State:** 2026-12-25. **Rule:** a pharmacy may work with real data only when every line is done. An open line stays open until a person has done it on the real server and has written date and name. Conditions of the release: [RELEASE-PLAN.md](../roadmap/RELEASE-PLAN.md) §7. How to do things on the server: [RUNBOOK.md](RUNBOOK.md).

"Rehearsed" means: done on a development computer. It is not a replacement for the line.

## 1. Server

| # | Item | Who | State |
|---|---|---|---|
| 1.1 | A computer for the server: Windows, 4 cores, 8 GB of memory when the malware scanner runs on it, a disk for the pharmacy and **another physical disk** for the backups | Owner | OPEN |
| 1.2 | Uninterruptible power supply, automatic start after a power failure, a room that is locked | Owner | OPEN |
| 1.3 | Disk encryption (BitLocker) for both disks, recovery keys kept outside the pharmacy | Technician | OPEN |
| 1.4 | Fixed address in the pharmacy network and a name that every computer finds. Not reachable from the internet (risk R-26: no external penetration test) | Technician | OPEN |
| 1.5 | PostgreSQL 17 or later installed; it listens only on the server itself | Technician | OPEN |
| 1.6 | `install.ps1 -DryRun`, then `install.ps1`. Services, access rights, firewall, tasks and event log were only read and dry-run so far, never executed | Technician | OPEN |
| 1.7 | Restart the server: everything starts by itself, `status.ps1` says "Everything is in order" | Technician | OPEN |
| 1.8 | Web server Caddy: certificate of `caddy\pki\authorities\local\root.crt` installed on every computer; check MC-05. The Caddyfile was never run so far: also check that `logs\web.log` shows `/api/v1/patients?...` after a search for a patient, without the name, and `/hubs/notifications?...` without the access token; and that a new notification appears without waiting a minute (US-10-12) | Technician | OPEN |
| 1.9 | The definition file with the temporary password of the owner is deleted, and the owner has changed the password | Technician | OPEN |
| 1.9a | The values of `Auth:MfaKey` and `Encryption:NationalIdKey` are written down and kept outside the server and away from the backups (RUNBOOK, "Two-step sign-in: the key" and "The key for national IDs"). Without them two-step sign-in and stored national IDs are lost together with the server. The owner decided whether two-step sign-in is required for owners and managers; **required before the system can be reached from outside** | Technician and owner | OPEN |
| 1.10 | Windows updates and the restart they need are planned outside the opening hours | Technician | OPEN |

## 2. Backup and restore

| # | Item | Who | State |
|---|---|---|---|
| 2.1 | Backup and restore with the real `pg_dump` and `pg_restore` (`scripts/server/tests/rehearse.ps1 -PgBin …`). See the first lines of [RESTORE-PROOF.md](RESTORE-PROOF.md) | Developer | OPEN |
| 2.2 | The task "Pharmacy backup" ran for a day without a failure on the real server | Technician | OPEN |
| 2.3 | Restore on a **second computer** as in "The server itself is lost", with date, age of the backup (at most 15 minutes) and duration (at most 4 hours); check MC-04 | Technician | OPEN |
| 2.4 | A copy of the backups outside the pharmacy, encrypted; who carries it and how often | Owner | OPEN |
| 2.5 | Pull out the backup disk: `status.ps1` reports it. Somebody looks at `status.ps1` every day; name | Owner | OPEN |
| 2.6 | A restore test every month is in the calendar; name | Owner | OPEN |

## 3. Devices and services

| # | Item | Who | State |
|---|---|---|---|
| 3.1 | Mail server: settings entered and applied with `apply-settings.ps1` (RUNBOOK, "Change a setting"), check MC-06 passed | Technician | OPEN |
| 3.2 | Malware scanner: the owner decided (OD-G-01) that it is used when the server can carry it. ClamAV installed, check MC-07 passed with a real ClamAV | Technician | OPEN |
| 3.3 | Barcode scanner: ten boxes from the shelf are found at the till, also with an Arabic keyboard | Cashier with technician | OPEN |
| 3.4 | Receipt printer 80 mm: receipt in Arabic and English, check MC-02 in [MANUAL-CHECKS.md](../test-plans/MANUAL-CHECKS.md) | Cashier with technician | OPEN |
| 3.5 | Cash drawer opens as the pharmacy expects it | Cashier with technician | OPEN |
| 3.6 | The application starts within 3 seconds on the slowest computer of the pharmacy, check MC-03 | Technician | OPEN |

## 4. Software

| # | Item | Who | State |
|---|---|---|---|
| 4.1 | `scripts/dev/test-all.ps1` passes for the commit named in `version.txt` of the package | Developer | OPEN: for each release |
| 4.2 | End-to-end journeys pass in Arabic and English | Developer | OPEN |
| 4.3 | Performance limits are met with the data set of the plan. Met on the development computer on 2026-12-29 ([PERFORMANCE-RESULTS.md](../test-plans/PERFORMANCE-RESULTS.md)); once more on the server of the pharmacy | Developer | OPEN: on the server |
| 4.4 | Every row of [SDD-GAPS.md](../roadmap/SDD-GAPS.md) is built, tested or deferred by the owner | Developer and owner | OPEN |
| 4.5 | Every check of [MANUAL-CHECKS.md](../test-plans/MANUAL-CHECKS.md) passed on the real server | Technician | OPEN |

## 5. People, data and law

| # | Item | Who | State |
|---|---|---|---|
| 5.1 | A pharmacist has tried dispensing, returns, controlled medicines and Arabic receipts, and has signed | Pharmacist | OPEN |
| 5.2 | Every *Blocking for go-live* row of [REGULATORY-CONSIDERATIONS-EGYPT.md](../REGULATORY-CONSIDERATIONS-EGYPT.md) (REG-01, 02, 04, 05, 06, 07, 08, 11) has a written answer of a professional or the regulator | Owner, with lawyer, tax adviser and pharmacist | OPEN |
| 5.3 | Settings follow those answers: tax, controlled medicines, retention | Owner | OPEN |
| 5.4 | Medicines and opening stock entered; a physical count agrees in at least 99.5% of the lines | Pharmacist | OPEN |
| 5.5 | Each person has an account of their own with the right role; there are two owners, so that one can help the other | Owner | OPEN |
| 5.6 | Cashiers, pharmacists, manager and owner are trained, also in writing sales on paper when the server is down | Owner | OPEN |
| 5.7 | The technician has done each section of the runbook once on the real server before the first day: stop, start, update, going back, restore | Technician | OPEN |
| 5.8 | Telephone number of the technician and of the developer hangs beside the server | Owner | OPEN |

## 6. Decision

| Decision | Name | Date |
|---|---|---|
| Every line above is done, the pharmacy may start | | |
