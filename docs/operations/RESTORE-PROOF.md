# Proof of backup and restore

**NOT YET A PROOF OF THE RESTORE.** The real `psql`, `pg_dump` and `pg_restore` were not available on this computer, so stand-ins took their place (`scripts/server/tests/stand-in.mjs`). What this run proves is the logic of the scripts with the real application, a real PostgreSQL server and real rows. What it does not prove is that a dump made by `pg_dump` can be restored by `pg_restore`. Run it again with `-PgBin`; the command is in `scripts/server/tests/rehearse.ps1`.

This page is written by `scripts/server/tests/rehearse.ps1` from the output of the run; do not edit it. How to restore: [RUNBOOK.md](RUNBOOK.md).

- Date: 2026-12-25 02:59
- Computer: development computer, Microsoft Windows 11 Pro, 11th Gen Intel(R) Core(TM) i7-1165G7 @ 2.80GHz, 4 logical processors, 16 GB. Other programs were running.
- PostgreSQL server: 18.4
- psql, pg_dump, pg_restore: **stand-ins, not the real programs**

## Install and fill

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| install.ps1 -NoServices with the real release | 0 | 22 s | Provisioned organization 01a2aab6-2efa-7030-84ce-6074cff3e7ec, branch 01a2aab6-2efa-7e08-b407-1b95eaa182cb, owner 01a2aab6-2f06-72cb-85ac-8182c4cc7ddc. The owner must change the temporary password at first sign-in.<br>start the application on port 5480 of this computer<br>2026-12-25 03:00:03 ok Version 1.0.0 installed. Address: https://pharmacy.test<br>Now delete <server>\definition.json : it contains the temporary password of the owner. |
| backup.ps1 while sales are being made | 0 | 5 s | 2026-12-25 03:00:14 ok Backup pharmacy-20261225-030011 complete: database 0.1 MB, 0 files, 4 seconds |
| Sales went on during the backup | yes | |  |
| Data entered through the API | yes | | 60 medicines with stock, 150 sales, 5 prescriptions with a picture |

## Restore

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| restore.ps1 of the backup made while selling | 0 | 7 s | Restoring the database into ops_rehearsal_busy ...<br>Copying 0 uploaded file(s) into <server>\files busy ...<br>  total stock on hand (base units): 27930<br>  total stock ledger (base units): 27930<br>  total stock value at cost: 20947.50<br>  total sales: 7804.00<br>  total payments: 7804.00<br>  total cash movements: 8004.00<br>  newest audit entry: 2026-12-25 01:00:11.531758+00<br>  migrations: 48, newest applied 2026-12-25 00:59:55.812439+00<br>  batches whose balance differs from the ledger: 0<br>2026-12-25 03:00:22 ok Restore of pharmacy-20261225-030011 into ops_rehearsal_busy and <server>\files busy: 78 tables and all totals equal, 0 files, 6 seconds. Age of the backup: 0 minutes |
| backup.ps1 with the application stopped | 0 | 2 s | 2026-12-25 03:00:25 ok Backup pharmacy-20261225-030023 complete: database 0.2 MB, 5 files, 2 seconds |
| restore.ps1 into a new database and folder | 0 | 7 s | Restoring the database into ops_rehearsal_quiet ...<br>Copying 5 uploaded file(s) into <server>\files quiet ...<br>  total stock on hand (base units): 25500<br>  total stock ledger (base units): 25500<br>  total stock value at cost: 19125.00<br>  total sales: 17185.00<br>  total payments: 17185.00<br>  total cash movements: 17385.00<br>  newest audit entry: 2026-12-25 01:00:15.92599+00<br>  migrations: 48, newest applied 2026-12-25 00:59:55.812439+00<br>  batches whose balance differs from the ledger: 0<br>2026-12-25 03:00:32 ok Restore of pharmacy-20261225-030023 into ops_rehearsal_quiet and <server>\files quiet: 78 tables and all totals equal, 5 files, 6 seconds. Age of the backup: 0 minutes |
| Every row of every table is equal (table below) | yes | |  |
| Every uploaded file is equal (SHA-256) | yes | | 5 files |

## What must be refused

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| Restore into an existing database | 1 | 2 s | 2026-12-25 03:00:34 ERROR RESTORE FAILED: The database ops_rehearsal exists already. This script only restores into a new one; give another name. |
| Restore into a folder with files | 1 | 1 s | 2026-12-25 03:00:35 ERROR RESTORE FAILED: <server>\Pharmacy\files is not empty. Give a new folder. |
| One changed bit in the dump | 1 | 1 s | 2026-12-25 03:00:36 ERROR RESTORE FAILED: <server>\bad\pharmacy-20261225-030023\database.dump is damaged: its checksum is not the one of the backup. Use another backup. |
| One uploaded file is missing in the backup | 1 | 1 s | 2026-12-25 03:00:36 ERROR RESTORE FAILED: The uploaded file 01a2aab67b5e7185bb59b33a5b5c4b3c is missing in <server>\bad\files. That folder belongs to the backup. |
| Backup place cannot be reached | 1 | 1 s | 2026-12-25 03:00:37 ERROR BACKUP FAILED: The backup place <server>\Backup cannot be reached. Is the disk connected? |
| Nothing was created by the refused restores | yes | |  |

## Update, failure and way back

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| update.ps1 to the next release | 0 | 25 s | 2026-12-25 03:00:53 ok Backup pharmacy-20261225-030050 complete: database 0.2 MB, 5 files, 3 seconds<br>2026-12-25 03:01:05 ok Version 1.0.1 runs (before: 1.0.0) |
| update.ps1 -BackTo the version before | 0 | 12 s | 2026-12-25 03:01:20 ok Version 1.0.0 runs (before: 1.0.1). The database was not changed. |
| update.ps1 with a migration that fails (0003_PlatformNotifications.sql) | 1 | 27 s | 2026-12-25 03:01:37 ok Backup pharmacy-20261225-030132 complete: database 0.2 MB, 5 files, 5 seconds<br>2026-12-25 03:01:41 ERROR UPDATE FAILED: Pharmacy.Host.exe failed with code 1: The migration 0003_PlatformNotifications.sql failed and left nothing; those before it are applied. relation "notifications" already exists (42P07)<br>2026-12-25 03:01:48 ok Version 1.0.0 runs again. The database may already have some migrations of the new version. Check a sale and a search now; if something fails, restore the newest backup. |
| The version before runs and answers | yes | | version 1.0.0 |

## Go live with restored data

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| restore.ps1 -GoLive | 0 | 13 s | 2026-12-25 03:02:01 ok Version 1.0.0 runs with ops_rehearsal_live and <server>\Pharmacy\files live. What was entered after 2026-12-25T01:00:23.4900666Z is only in the old database. Old settings: <server>\Pharmacy\config\appsettings.Production.before-20261225-030155.json |
| The owner signs in and opens the picture of a prescription | yes | | its SHA-256 is the one of the upload |
| reset-owner-password.ps1 for somebody who is no owner | 1 | 2 s | NOT CHANGED: Pharmacy.Host.exe failed with code 1: There is no active owner with this e-mail address. |
| reset-owner-password.ps1 gives the owner a password that works and must be changed | yes | |  |
| status.ps1 (the disk of this computer is nearly full, so it reports that) | 1 | 1 s | 2026-12-25 03:02:08 ERROR The disk D:\ has only 5% free space. |

## Every table, original and restored

| Table | Rows, original | Rows, restored | Content |
|---|---|---|---|
| catalog.active_ingredients | 0 | 0 | equal |
| catalog.branch_medicine_prices | 0 | 0 | equal |
| catalog.dosage_forms | 19 | 19 | equal |
| catalog.manufacturers | 0 | 0 | equal |
| catalog.medicine_barcodes | 0 | 0 | equal |
| catalog.medicine_categories | 1 | 1 | equal |
| catalog.medicine_code_counters | 1 | 1 | equal |
| catalog.medicine_ingredients | 0 | 0 | equal |
| catalog.medicine_price_history | 60 | 60 | equal |
| catalog.medicine_prices | 60 | 60 | equal |
| catalog.medicines | 60 | 60 | equal |
| catalog.tax_categories | 1 | 1 | equal |
| identity.login_attempts | 2 | 2 | equal |
| identity.login_locks | 1 | 1 | equal |
| identity.manager_overrides | 0 | 0 | equal |
| identity.password_history | 1 | 1 | equal |
| identity.refresh_tokens | 2 | 2 | equal |
| identity.roles | 6 | 6 | equal |
| identity.sessions | 2 | 2 | equal |
| identity.user_branches | 0 | 0 | equal |
| identity.user_roles | 1 | 1 | equal |
| identity.user_tokens | 0 | 0 | equal |
| identity.users | 1 | 1 | equal |
| inventory.batch_balances | 60 | 60 | equal |
| inventory.batches | 60 | 60 | equal |
| inventory.expiry_notices | 0 | 0 | equal |
| inventory.low_stock | 0 | 0 | equal |
| inventory.opening_balance_locks | 0 | 0 | equal |
| inventory.reconciliation_findings | 0 | 0 | equal |
| inventory.reconciliation_runs | 0 | 0 | equal |
| inventory.reorder_settings | 0 | 0 | equal |
| inventory.stock_document_lines | 60 | 60 | equal |
| inventory.stock_documents | 1 | 1 | equal |
| inventory.stock_movements | 360 | 360 | equal |
| inventory.valuation_snapshots | 0 | 0 | equal |
| org.branch_settings | 0 | 0 | equal |
| org.branches | 1 | 1 | equal |
| org.document_sequences | 3 | 3 | equal |
| org.organization_settings | 0 | 0 | equal |
| org.organizations | 1 | 1 | equal |
| patients.allergy_alert_acknowledgements | 0 | 0 | equal |
| patients.patient_access_logs | 5 | 5 | equal |
| patients.patient_allergies | 0 | 0 | equal |
| patients.patient_consents | 0 | 0 | equal |
| patients.patient_counters | 1 | 1 | equal |
| patients.patients | 1 | 1 | equal |
| platform.audit_logs | 235 | 235 | equal |
| platform.emails | 1 | 1 | equal |
| platform.idempotency_records | 157 | 157 | equal |
| platform.job_runs | 10 | 10 | equal |
| platform.notification_dedup | 0 | 0 | equal |
| platform.notification_recipients | 0 | 0 | equal |
| platform.notifications | 0 | 0 | equal |
| platform.user_preferences | 0 | 0 | equal |
| prescriptions.controlled_medicine_register_entries | 0 | 0 | equal |
| prescriptions.dispensing_records | 0 | 0 | equal |
| prescriptions.prescribers | 5 | 5 | equal |
| prescriptions.prescription_attachments | 5 | 5 | equal |
| prescriptions.prescription_items | 0 | 0 | equal |
| prescriptions.prescription_status_history | 5 | 5 | equal |
| prescriptions.prescriptions | 5 | 5 | equal |
| procurement.goods_receipt_lines | 0 | 0 | equal |
| procurement.goods_receipts | 0 | 0 | equal |
| procurement.supplier_contacts | 0 | 0 | equal |
| procurement.supplier_counters | 0 | 0 | equal |
| procurement.suppliers | 0 | 0 | equal |
| public.schema_migrations | 48 | 48 | equal |
| sales.cash_movements | 151 | 151 | equal |
| sales.cash_sessions | 1 | 1 | equal |
| sales.payments | 150 | 150 | equal |
| sales.refunds | 0 | 0 | equal |
| sales.sale_line_allocations | 300 | 300 | equal |
| sales.sale_lines | 300 | 300 | equal |
| sales.sale_print_records | 0 | 0 | equal |
| sales.sales | 150 | 150 | equal |
| sales.sales_return_lines | 0 | 0 | equal |
| sales.sales_return_print_records | 0 | 0 | equal |
| sales.sales_returns | 0 | 0 | equal |
| (constraints) | 1348 | 1348 | equal |
| (indexes) | 255 | 255 | equal |
| (triggers) | 42 | 42 | equal |
