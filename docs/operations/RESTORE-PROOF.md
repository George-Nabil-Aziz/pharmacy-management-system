# Proof of backup and restore

**NOT YET A PROOF OF THE RESTORE.** The real `psql`, `pg_dump` and `pg_restore` were not available on this computer, so stand-ins took their place (`scripts/server/tests/stand-in.mjs`). What this run proves is the logic of the scripts with the real application, a real PostgreSQL server and real rows. What it does not prove is that a dump made by `pg_dump` can be restored by `pg_restore`. Run it again with `-PgBin`; the command is in `scripts/server/tests/rehearse.ps1`.

This page is written by `scripts/server/tests/rehearse.ps1` from the output of the run; do not edit it. How to restore: [RUNBOOK.md](RUNBOOK.md).

- Date: 2026-12-25 02:54
- Computer: development computer, Microsoft Windows 11 Pro, 11th Gen Intel(R) Core(TM) i7-1165G7 @ 2.80GHz, 4 logical processors, 16 GB. Other programs were running.
- PostgreSQL server: 18.4
- psql, pg_dump, pg_restore: **stand-ins, not the real programs**

## Install and fill

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| install.ps1 -NoServices with the real release | 0 | 10 s | Provisioned organization 01a2aab1-4b29-7cee-b9be-5cbfb2835431, branch 01a2aab1-4b29-7ea8-bdb0-073cd630071b, owner 01a2aab1-4b31-79a5-8fde-20110ad3054e. The owner must change the temporary password at first sign-in.<br>start the application on port 5480 of this computer<br>2026-12-25 02:54:40 ok Version 1.0.0 installed. Address: https://pharmacy.test<br>Now delete <server>\definition.json : it contains the temporary password of the owner. |
| backup.ps1 while sales are being made | 0 | 3 s | 2026-12-25 02:54:48 ok Backup pharmacy-20261225-025446 complete: database 0.1 MB, 0 files, 2 seconds |
| Sales went on during the backup | yes | |  |
| Data entered through the API | yes | | 60 medicines with stock, 150 sales, 5 prescriptions with a picture |

## Restore

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| restore.ps1 of the backup made while selling | 0 | 7 s | Restoring the database into ops_rehearsal_busy ...<br>Copying 0 uploaded file(s) into <server>\files busy ...<br>  total stock on hand (base units): 28060<br>  total stock ledger (base units): 28060<br>  total stock value at cost: 21045.00<br>  total sales: 7548.00<br>  total payments: 7548.00<br>  total cash movements: 7748.00<br>  newest audit entry: 2026-12-25 00:54:46.452052+00<br>  migrations: 48, newest applied 2026-12-25 00:54:35.482982+00<br>  batches whose balance differs from the ledger: 0<br>2026-12-25 02:54:56 ok Restore of pharmacy-20261225-025446 into ops_rehearsal_busy and <server>\files busy: 78 tables and all totals equal, 0 files, 6 seconds. Age of the backup: 0 minutes |
| backup.ps1 with the application stopped | 0 | 2 s | 2026-12-25 02:54:58 ok Backup pharmacy-20261225-025457 complete: database 0.2 MB, 5 files, 1 seconds |
| restore.ps1 into a new database and folder | 0 | 6 s | Restoring the database into ops_rehearsal_quiet ...<br>Copying 5 uploaded file(s) into <server>\files quiet ...<br>  total stock on hand (base units): 25500<br>  total stock ledger (base units): 25500<br>  total stock value at cost: 19125.00<br>  total sales: 17185.00<br>  total payments: 17185.00<br>  total cash movements: 17385.00<br>  newest audit entry: 2026-12-25 00:54:49.587377+00<br>  migrations: 48, newest applied 2026-12-25 00:54:35.482982+00<br>  batches whose balance differs from the ledger: 0<br>2026-12-25 02:55:03 ok Restore of pharmacy-20261225-025457 into ops_rehearsal_quiet and <server>\files quiet: 78 tables and all totals equal, 5 files, 5 seconds. Age of the backup: 0 minutes |
| Every row of every table is equal (table below) | yes | |  |
| Every uploaded file is equal (SHA-256) | yes | | 5 files |

## What must be refused

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| Restore into an existing database | 1 | 1 s | 2026-12-25 02:55:05 ERROR RESTORE FAILED: The database ops_rehearsal exists already. This script only restores into a new one; give another name. |
| Restore into a folder with files | 1 | 1 s | 2026-12-25 02:55:06 ERROR RESTORE FAILED: <server>\Pharmacy\files is not empty. Give a new folder. |
| One changed bit in the dump | 1 | 1 s | 2026-12-25 02:55:07 ERROR RESTORE FAILED: <server>\bad\pharmacy-20261225-025457\database.dump is damaged: its checksum is not the one of the backup. Use another backup. |
| One uploaded file is missing in the backup | 1 | 1 s | 2026-12-25 02:55:07 ERROR RESTORE FAILED: The uploaded file 01a2aab1810f7f028bd7a6799f0edc94 is missing in <server>\bad\files. That folder belongs to the backup. |
| Backup place cannot be reached | 1 | 1 s | 2026-12-25 02:55:08 ERROR BACKUP FAILED: The backup place <server>\Backup cannot be reached. Is the disk connected? |
| Nothing was created by the refused restores | yes | |  |

## Update, failure and way back

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| update.ps1 to the next release | 0 | 22 s | 2026-12-25 02:55:21 ok Backup pharmacy-20261225-025520 complete: database 0.2 MB, 5 files, 1 seconds<br>2026-12-25 02:55:35 ok Version 1.0.1 runs (before: 1.0.0) |
| update.ps1 -BackTo the version before | 0 | 15 s | 2026-12-25 02:55:50 ok Version 1.0.0 runs (before: 1.0.1). The database was not changed. |
| update.ps1 with a migration that fails (0003_PlatformNotifications.sql) | 1 | 33 s | 2026-12-25 02:56:01 ok Backup pharmacy-20261225-025559 complete: database 0.2 MB, 5 files, 2 seconds<br>2026-12-25 02:56:17 ERROR UPDATE FAILED: Pharmacy.Host.exe failed with code -532462766: Unhandled exception. Npgsql.PostgresException (0x80004005): 42P07: relation "notifications" already exists    at Npgsql.Internal.NpgsqlConnector.ReadMessageLong(Boolean async, DataRowLoadingMode dataRowLoadingMode, Boolean readingNotifications, Boolean isReadingPrependedMessage)    at System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder`1.StateMachineBox`1.System.Threading.Tasks.Sources.IValueTaskSource<TResult>.GetResult(Int16 token)    at Npgsql.NpgsqlDataReader.NextResult(Boolean async, Boolean isConsuming, CancellationToken cancellationToken)    at Npgsql.NpgsqlDataReader.NextResult(Boolean async, Boolean isConsuming, CancellationToken cancellationToken)    at Npgsql.NpgsqlCommand.ExecuteReader(Boolean async, CommandBehavior behavior, CancellationToken cancellationToken)    at Npgsql.NpgsqlCommand.ExecuteReader(Boolean async, CommandBehavior behavior, CancellationToken cancellationToken)    at Npgsql.NpgsqlCommand.ExecuteNonQuery(Boolean async, CancellationToken cancellationToken)    at Pharmacy.BuildingBlocks.Infrastructure.Database.SqlMigrator.ApplyLockedAsync(NpgsqlConnection connection, IEnumerable`1 scripts, CancellationToken cancellationToken) in D:\AzmSquad\9017-B\ops\src\BuildingBlocks\Pharmacy.BuildingBlocks.Infrastructure\Database\SqlMigrator.cs:line 79    at Pharmacy.BuildingBlocks.Infrastructure.Database.SqlMigrator.ApplyLockedAsync(NpgsqlConnection connection, IEnumerable`1 scripts, CancellationToken cancellationToken) in D:\AzmSquad\9017-B\ops\src\BuildingBlocks\Pharmacy.BuildingBlocks.Infrastructure\Database\SqlMigrator.cs:line 79    at Pharmacy.BuildingBlocks.Infrastructure.Database.SqlMigrator.ApplyLockedAsync(NpgsqlConnection connection, IEnumerable`1 scripts, CancellationToken cancellationToken) in D:\AzmSquad\9017-B\ops\src\BuildingBlocks\Pharmacy.BuildingBlocks.Infrastructure\Database\SqlMigrator.cs:line 88    at Pharmacy.BuildingBlocks.Infrastructure.Database.SqlMigrator.ApplyLockedAsync(NpgsqlConnection connection, IEnumerable`1 scripts, CancellationToken cancellationToken) in D:\AzmSquad\9017-B\ops\src\BuildingBlocks\Pharmacy.BuildingBlocks.Infrastructure\Database\SqlMigrator.cs:line 88    at Pharmacy.BuildingBlocks.Infrastructure.Database.SqlMigrator.ApplyAsync(String connectionString, IEnumerable`1 scripts, CancellationToken cancellationToken) in D:\AzmSquad\9017-B\ops\src\BuildingBlocks\Pharmacy.BuildingBlocks.Infrastructure\Database\SqlMigrator.cs:line 48    at Pharmacy.BuildingBlocks.Infrastructure.Database.SqlMigrator.ApplyAsync(String connectionString, IEnumerable`1 scripts, CancellationToken cancellationToken) in D:\AzmSquad\9017-B\ops\src\BuildingBlocks\Pharmacy.BuildingBlocks.Infrastructure\Database\SqlMigrator.cs:line 54    at Pharmacy.BuildingBlocks.Infrastructure.Database.SqlMigrator.ApplyAsync(String connectionString, IEnumerable`1 scripts, CancellationToken cancellationToken) in D:\AzmSquad\9017-B\ops\src\BuildingBlocks\Pharmacy.BuildingBlocks.Infrastructure\Database\SqlMigrator.cs:line 54    at Pharmacy.Host.Modules.MigrateAsync(String connectionString) in D:\AzmSquad\9017-B\ops\src\Host\Pharmacy.Host\Modules.cs:line 40    at Program.<Main>$(String[] args) in D:\AzmSquad\9017-B\ops\src\Host\Pharmacy.Host\Program.cs:line 78    at Program.<Main>(String[] args)   Exception data:     Severity: ERROR     SqlState: 42P07     MessageText: relation "notifications" already exists     File: heap.c     Line: 1193     Routine: heap_create_with_catalog<br>2026-12-25 02:56:24 ok Version 1.0.0 runs again. The database may already have some migrations of the new version. Check a sale and a search now; if something fails, restore the newest backup. |
| The version before runs and answers | yes | | version 1.0.0 |

## Go live with restored data

| Step | Exit code | Time | Last lines of the output |
|---|---|---|---|
| restore.ps1 -GoLive | 0 | 11 s | 2026-12-25 02:56:35 ok Version 1.0.0 runs with ops_rehearsal_live and <server>\Pharmacy\files live. What was entered after 2026-12-25T00:54:57.0479773Z is only in the old database. Old settings: <server>\Pharmacy\config\appsettings.Production.before-20261225-025629.json |
| The owner signs in and opens the picture of a prescription | yes | | its SHA-256 is the one of the upload |
| reset-owner-password gives a password that works once | yes | | the owner must change it |
| status.ps1 (the disk of this computer is nearly full, so it reports that) | 1 | 1 s | 2026-12-25 02:56:38 ERROR The disk D:\ has only 6% free space. \| The disk D:\ has only 6% free space. |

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
