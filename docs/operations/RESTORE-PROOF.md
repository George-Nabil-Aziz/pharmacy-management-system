# Proof of backup and restore

**NOT YET A PROOF OF THE RESTORE.** The real `psql`, `pg_dump` and `pg_restore` were not available on this computer, so stand-ins took their place (`scripts/server/tests/stand-in.mjs`). What this run proves is the logic of the scripts with the real application, a real PostgreSQL server and real rows. What it does not prove is that a dump made by `pg_dump` can be restored by `pg_restore`. Run it again with `-PgBin`; the command is in `scripts/server/tests/rehearse.ps1`.

This page is written by `scripts/server/tests/rehearse.ps1` from the output of the run; do not edit it. How to restore: [RUNBOOK.md](RUNBOOK.md).

- Date: 2026-12-29 11:09
- Computer: development computer, Microsoft Windows 11 Pro, 11th Gen Intel(R) Core(TM) i7-1165G7 @ 2.80GHz, 4 logical processors, 16 GB. Other programs were running.
- PostgreSQL server: 18.4
- psql, pg_dump, pg_restore: **stand-ins, not the real programs**

## Install and fill

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| install.ps1 -NoServices with the real release | 0 | 20 s | start the application on port 5480 of this computer<br>2026-12-29 11:09:26 ok Version 1.0.0 installed. Address: https://pharmacy.test<br>Keep a copy of Auth:MfaKey and Encryption:NationalIdKey from <server>\Pharmacy\config\appsettings.Production.json in a safe place: they are not part of a backup, and two-step sign-in and stored national IDs need them after a restore on another server.<br>Now delete <server>\definition.json : it contains the temporary password of the owner. |
| backup.ps1 while sales are being made | 0 | 6 s | 2026-12-29 11:09:40 ok Backup pharmacy-20261229-110935 complete: database 0.1 MB, 0 files, 4 seconds |
| Sales went on during the backup | yes | |  |
| Data entered through the API | yes | | 60 medicines with stock, 150 sales, 5 prescriptions with a picture, 1 expense with its receipt |

## Restore

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| restore.ps1 of the backup made while selling | 0 | 7 s | Restoring the database into ops_rehearsal_busy ...<br>Copying 0 uploaded file(s) into <server>\files busy ...<br>  total stock on hand (base units): 28000<br>  total stock ledger (base units): 28000<br>  total stock value at cost: 21000.00<br>  total sales: 7660.00<br>  total payments: 7660.00<br>  total cash movements: 7860.00<br>  newest audit entry: 2026-12-29 09:09:35.970886+00<br>  migrations: 77, newest applied 2026-12-29 09:09:15.432734+00<br>  batches whose balance differs from the ledger: 0<br>2026-12-29 11:09:47 ok Restore of pharmacy-20261229-110935 into ops_rehearsal_busy and <server>\files busy: 117 tables and all totals equal, 0 files, 6 seconds. Age of the backup: 0 minutes |
| backup.ps1 with the application stopped | 0 | 3 s | 2026-12-29 11:09:50 ok Backup pharmacy-20261229-110948 complete: database 0.2 MB, 6 files, 2 seconds |
| restore.ps1 into a new database and folder | 0 | 8 s | Restoring the database into ops_rehearsal_quiet ...<br>Copying 6 uploaded file(s) into <server>\files quiet ...<br>  total stock on hand (base units): 25500<br>  total stock ledger (base units): 25500<br>  total stock value at cost: 19125.00<br>  total sales: 17185.00<br>  total payments: 17185.00<br>  total cash movements: 17385.00<br>  newest audit entry: 2026-12-29 09:09:40.665996+00<br>  migrations: 77, newest applied 2026-12-29 09:09:15.432734+00<br>  batches whose balance differs from the ledger: 0<br>2026-12-29 11:09:58 ok Restore of pharmacy-20261229-110948 into ops_rehearsal_quiet and <server>\files quiet: 117 tables and all totals equal, 6 files, 7 seconds. Age of the backup: 0 minutes |
| Every row of every table is equal (table below), but the row about this backup itself | yes | |  |
| Every uploaded file is equal (SHA-256) | yes | | 6 files |

## What must be refused

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| Restore into an existing database | 1 | 1 s | 2026-12-29 11:10:00 ERROR RESTORE FAILED: The database ops_rehearsal exists already. This script only restores into a new one; give another name. |
| Restore into a folder with files | 1 | 1 s | 2026-12-29 11:10:00 ERROR RESTORE FAILED: <server>\Pharmacy\files is not empty. Give a new folder. |
| One changed bit in the dump | 1 | 1 s | 2026-12-29 11:10:01 ERROR RESTORE FAILED: <server>\bad\pharmacy-20261229-110948\database.dump is damaged: its checksum is not the one of the backup. Use another backup. |
| One uploaded file is missing in the backup | 1 | 1 s | 2026-12-29 11:10:02 ERROR RESTORE FAILED: The uploaded file 01a2c10ffd377effa14b33b9d91c7299 is missing in <server>\bad\files. That folder belongs to the backup. |
| Backup place cannot be reached | 1 | 1 s | 2026-12-29 11:10:02 ERROR BACKUP FAILED: The backup place <server>\Backup cannot be reached. Is the disk connected? |
| Nothing was created by the refused restores | yes | |  |

## Update, failure and way back

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| update.ps1 to the next release | 0 | 14 s | 2026-12-29 11:10:16 ok Backup pharmacy-20261229-111015 complete: database 0.2 MB, 6 files, 1 seconds<br>2026-12-29 11:10:25 ok Version 1.0.1 runs (before: 1.0.0) |
| update.ps1 -BackTo the version before | 0 | 10 s | 2026-12-29 11:10:35 ok Version 1.0.0 runs (before: 1.0.1). The database was not changed. |
| update.ps1 with a migration that fails (0005_PlatformNotificationRules.sql) | 1 | 16 s | 2026-12-29 11:10:41 ok Backup pharmacy-20261229-111040 complete: database 0.2 MB, 6 files, 2 seconds<br>2026-12-29 11:10:43 ERROR UPDATE FAILED: Pharmacy.Host.exe failed with code 1: The migration 0005_PlatformNotificationRules.sql failed and left nothing; those before it are applied. relation "notification_rules" already exists (42P07)<br>2026-12-29 11:10:51 ok Version 1.0.0 runs again. The database may already have some migrations of the new version. Check a sale and a search now; if something fails, restore the newest backup. |
| The version before runs and answers | yes | | version 1.0.0 |

## Go live with restored data

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| restore.ps1 -GoLive | 0 | 15 s | 2026-12-29 11:11:07 ok Version 1.0.0 runs with ops_rehearsal_live and <server>\Pharmacy\files live. What was entered after 2026-12-29T09:09:48.1391356Z is only in the old database. Old settings: <server>\Pharmacy\config\appsettings.Production.before-20261229-111058.json |
| The owner signs in and opens the picture of a prescription | yes | | its SHA-256 is the one of the upload |
| reset-owner-password.ps1 for somebody who is no owner | 1 | 2 s | NOT CHANGED: Pharmacy.Host.exe failed with code 1: There is no active owner with this e-mail address. |
| reset-owner-password.ps1 gives the owner a password that works and must be changed | yes | |  |
| status.ps1 (the disk of this computer is nearly full, so it reports that) | 1 | 1 s | 2026-12-29 11:11:12 ERROR The disk D:\ has only 3% free space. |

## Every table, original and restored

| Table | Rows, original | Rows, restored | Content |
|---|---|---|---|
| catalog.active_ingredients | 0 | 0 | equal |
| catalog.branch_medicine_prices | 0 | 0 | equal |
| catalog.dosage_forms | 19 | 19 | equal |
| catalog.import_jobs | 0 | 0 | equal |
| catalog.import_rows | 0 | 0 | equal |
| catalog.manufacturers | 0 | 0 | equal |
| catalog.medicine_alternatives | 0 | 0 | equal |
| catalog.medicine_barcodes | 0 | 0 | equal |
| catalog.medicine_categories | 1 | 1 | equal |
| catalog.medicine_code_counters | 1 | 1 | equal |
| catalog.medicine_ingredients | 0 | 0 | equal |
| catalog.medicine_price_history | 60 | 60 | equal |
| catalog.medicine_prices | 60 | 60 | equal |
| catalog.medicines | 60 | 60 | equal |
| catalog.tax_categories | 1 | 1 | equal |
| finance.daily_branch_summaries | 0 | 0 | equal |
| finance.daily_summary_differences | 0 | 0 | equal |
| finance.daily_summary_progress | 1 | 1 | equal |
| finance.daily_summary_rebuilds | 0 | 0 | equal |
| finance.expense_attachments | 1 | 1 | equal |
| finance.expense_categories | 1 | 1 | equal |
| finance.expenses | 1 | 1 | equal |
| identity.login_attempts | 2 | 2 | equal |
| identity.login_locks | 1 | 1 | equal |
| identity.manager_overrides | 0 | 0 | equal |
| identity.mfa_challenges | 0 | 0 | equal |
| identity.mfa_recovery_codes | 0 | 0 | equal |
| identity.password_history | 1 | 1 | equal |
| identity.refresh_tokens | 2 | 2 | equal |
| identity.role_permissions | 0 | 0 | equal |
| identity.roles | 6 | 6 | equal |
| identity.sessions | 2 | 2 | equal |
| identity.user_branches | 0 | 0 | equal |
| identity.user_mfa_factors | 0 | 0 | equal |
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
| inventory.stock_reservations | 0 | 0 | equal |
| inventory.stocktake_lines | 0 | 0 | equal |
| inventory.stocktake_scopes | 0 | 0 | equal |
| inventory.stocktakes | 0 | 0 | equal |
| inventory.valuation_snapshots | 0 | 0 | equal |
| org.branch_settings | 0 | 0 | equal |
| org.branches | 1 | 1 | equal |
| org.document_sequences | 3 | 3 | equal |
| org.organization_settings | 0 | 0 | equal |
| org.organizations | 1 | 1 | equal |
| patients.allergy_alert_acknowledgements | 0 | 0 | equal |
| patients.patient_access_logs | 5 | 5 | equal |
| patients.patient_allergies | 0 | 0 | equal |
| patients.patient_conditions | 0 | 0 | equal |
| patients.patient_consents | 0 | 0 | equal |
| patients.patient_counters | 1 | 1 | equal |
| patients.patient_notes | 0 | 0 | equal |
| patients.patients | 1 | 1 | equal |
| platform.api_action_logs | 229 | 229 | equal |
| platform.api_action_logs_2026_12 | 229 | 229 | equal |
| platform.api_action_logs_2027_01 | 0 | 0 | equal |
| platform.audit_chain_heads | 1 | 1 | equal |
| platform.audit_chain_verifications | 1 | 1 | equal |
| platform.audit_logs | 239 | 239 | equal |
| platform.backup_runs | 1 | 1 | equal |
| platform.emails | 1 | 1 | equal |
| platform.file_exports | 0 | 0 | equal |
| platform.idempotency_records | 158 | 158 | equal |
| platform.job_failures | 0 | 0 | equal |
| platform.job_runs | 18 | 18 | equal |
| platform.notification_dedup | 0 | 0 | equal |
| platform.notification_recipients | 0 | 0 | equal |
| platform.notification_rules | 0 | 0 | equal |
| platform.notifications | 0 | 0 | equal |
| platform.restore_drills | 0 | 0 | equal |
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
| procurement.purchase_order_lines | 0 | 0 | equal |
| procurement.purchase_orders | 0 | 0 | equal |
| procurement.supplier_contacts | 0 | 0 | equal |
| procurement.supplier_counters | 0 | 0 | equal |
| procurement.supplier_invoice_lines | 0 | 0 | equal |
| procurement.supplier_invoices | 0 | 0 | equal |
| procurement.supplier_ledger_entries | 0 | 0 | equal |
| procurement.supplier_payment_allocations | 0 | 0 | equal |
| procurement.supplier_payments | 0 | 0 | equal |
| procurement.supplier_return_lines | 0 | 0 | equal |
| procurement.supplier_returns | 0 | 0 | equal |
| procurement.suppliers | 0 | 0 | equal |
| public.schema_migrations | 77 | 77 | equal |
| sales.cash_movements | 151 | 151 | equal |
| sales.cash_sessions | 1 | 1 | equal |
| sales.payments | 150 | 150 | equal |
| sales.refunds | 0 | 0 | equal |
| sales.refused_cash_counts | 0 | 0 | equal |
| sales.sale_line_allocations | 300 | 300 | equal |
| sales.sale_lines | 300 | 300 | equal |
| sales.sale_print_records | 0 | 0 | equal |
| sales.sales | 150 | 150 | equal |
| sales.sales_return_lines | 0 | 0 | equal |
| sales.sales_return_print_records | 0 | 0 | equal |
| sales.sales_returns | 0 | 0 | equal |
| (constraints) | 2006 | 2006 | equal |
| (indexes) | 394 | 394 | equal |
| (triggers) | 54 | 54 | equal |
