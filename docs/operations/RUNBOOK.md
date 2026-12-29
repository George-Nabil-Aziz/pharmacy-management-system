# Runbook of the pharmacy server

For the person who looks after the server. Each section says what you see, what to do, and when to stop and ask for help.

- **Where:** at the server, in Windows PowerShell opened with "Run as administrator".
- **The examples** use the folder `C:\Pharmacy` and the backup place `E:\PharmacyBackup`. Use the real ones; they are in `C:\Pharmacy\config\server.json`.
- **Before every command below**, type this once in the window:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
cd C:\Pharmacy\scripts
```

**Never do this:** delete or change rows in the database by hand, switch off triggers of the audit log, delete a backup to "make space", copy an old database over the running one, send `appsettings.Production.json` to anybody (it holds the passwords).

| What you see | Go to |
|---|---|
| Nobody can open the application | [Start](#start) |
| "The change was not saved because it could not be recorded in the audit log" | [Audit log cannot be written](#audit-log-cannot-be-written) |
| Pictures of prescriptions stay "Being checked" | [Malware scanner is down](#malware-scanner-is-down) |
| New notifications always need a minute to appear | [Notifications come late](#notifications-come-late) |
| The owner cannot sign in, or lost the telephone of two-step sign-in | [Forgotten owner password](#forgotten-owner-password) |
| "The audit log failed its check" | [Audit log failed its check](#audit-log-failed-its-check) |
| "Two-step sign-in does not work on this server at the moment" | [Lost key of two-step sign-in](#lost-key-of-two-step-sign-in) |
| `status.ps1` shows a problem | [Daily check](#daily-check) |
| A setting must change: mail server, malware scanner, a key | [Change a setting](#change-a-setting) |
| Data is lost or damaged | [Restore](#restore) |

## Daily check

```powershell
.\status.ps1
```

"Everything is in order" is the good answer. The task "Pharmacy check" runs the same check every hour and writes problems to `C:\Pharmacy\logs\server.log` and to the Windows event log (Application, source "Pharmacy"). **It sends no message to anybody**, so a person must look once a day. The owner sees a part of it in the application, on the page "State of the system": database, files, scanner, jobs and backups. A job that fails three times in a row also sends the owner a notification.

| Message | What to do |
|---|---|
| The service … does not run | [Start](#start) |
| The application does not answer | [Start](#start) |
| The newest backup is … minutes old, or there is no backup | [Backup fails](#backup-fails) |
| The disk … has only …% free space | Free space on that disk. Do not touch `C:\Pharmacy` or the backup place |
| The malware scanner does not answer | [Malware scanner is down](#malware-scanner-is-down) |
| The background job … failed | Look again after ten minutes. Still there: the owner can press "Run again" on the page "State of the system". It fails again: ask for help, with the text |
| The stock check found … difference(s) | Tell the manager and ask for help. Do not correct the stock before the reason is known |
| … e-mail(s) have waited for more than an hour | Check the internet connection and the mail settings |
| … error(s) in the log | Look again after an hour. More errors: ask for help, with the file and line named in the message |
| The audit log cannot be written | [Audit log cannot be written](#audit-log-cannot-be-written) |
| Settings were changed, but the application does not use them yet | [Change a setting](#change-a-setting). If nobody knows of a change, ask before you apply it: a changed key makes data unreadable |
| The audit log failed its last check | [Audit log failed its check](#audit-log-failed-its-check) |

## Start

After a restart of the computer everything starts by itself; the application needs up to three minutes. By hand, in this order:

```powershell
Get-Service postgresql*          # must be Running. If not: Start-Service with the name shown
Start-Service PharmacyApi
Start-Service PharmacyWeb
.\status.ps1
```

`PharmacyApi` stops again at once: the reason is in the newest `C:\Pharmacy\logs\api-….log`, or in the Windows event log (Application, source ".NET Runtime"). Typical reasons are a setting that is missing and a port that another program uses.

## Stop

Tell the staff first: a sale that is not completed is lost.

```powershell
Stop-Service PharmacyWeb
Stop-Service PharmacyApi
```

PostgreSQL may go on running. To restart the computer you need no preparation beyond this.

## Change a setting

The settings are in `C:\Pharmacy\config\appsettings.Production.json`. **Changing the file and restarting the service is not enough:** every version has its own copy of the settings and reads only that. Do it like this, and tell the staff first, because nobody can work for a moment:

```powershell
notepad C:\Pharmacy\config\appsettings.Production.json
.\apply-settings.ps1
```

"The application uses the changed settings" with the names of the settings is the good end. The values are never shown. Do not change the copies in the folder `releases`.

| Message | What to do |
|---|---|
| … cannot be read, or … is not a key | The file has a mistake. Nothing was changed. Correct it and run the script again |
| … changes. … cannot be read with this one | You put in another key. Right only when you put an **old** key back. Otherwise put the key from before back at once |
| The application does not start with them | It runs with the settings from before again. The refused file is `config\appsettings.Production.refused-<time>.json` |

Each time the settings from before are kept as `config\appsettings.Production.before-<time>.json`. These files hold passwords and keys as well: delete them when everything works, but not after a change of a key.

## Update

You need two files from the developer: `pharmacy-<version>.zip` and `pharmacy-<version>.zip.sha256`. Do it when the pharmacy is closed; the application is off for a few minutes.

```powershell
.\update.ps1 -Package D:\pharmacy-1.0.1.zip
```

The script checks the package, stops the application, makes a backup, changes the database, starts the new version and waits until it answers. "Version 1.0.1 runs" is the good end. Then sign in, search a medicine and open yesterday's last invoice.

**The new version has a fault:** go back to the version before.

```powershell
.\update.ps1 -BackTo 1.0.0
```

This changes only the program. The database keeps the changes of the new version, and everything entered since the update stays. Releases are written so that the version before works with the newer database, but no program checks this rule. Test a search, a sale and a return after going back. If they fail, use [Restore](#restore) with the backup that the update made. You then lose everything entered after the update.

## Update failed

"UPDATE FAILED" gives the reason, and the version before starts again by itself.

| Message | Meaning and next step |
|---|---|
| … its checksum is wrong, or .sha256 does not exist | The copy of the package is damaged or incomplete. Copy both files again. Nothing was changed |
| No update without a backup | [Backup fails](#backup-fails). The database was not changed |
| The migration … failed and left nothing; those before it are applied | A change of the database failed. That change left nothing, but earlier changes of the same update stay. Test a search, a sale and a return. Do not try the update again; send the message to the developer |
| Version … stopped again, or does not answer | The new version does not start. The database already has its changes. Test as above and send the newest `api-….log` to the developer |
| **NO VERSION RUNS** | Nobody can work. Try `.\update.ps1 -BackTo <version before>` once. If that fails, use [Restore](#restore) with the newest backup and `-GoLive` |

## Backup fails

Backups run every 10 minutes (the task "Pharmacy backup"). Start one by hand to see the reason:

```powershell
.\backup.ps1
```

| Message | What to do |
|---|---|
| The backup place … cannot be reached | Connect the backup disk again, with the same drive letter |
| No space left | Free space on the backup disk, or use a larger one. Do not delete folders in the backup place by hand; old ones are removed after the next good backup |
| password authentication failed | Somebody changed the password in PostgreSQL. Ask for help |
| psql.exe is not in … | PostgreSQL was updated and its folder has a new name. Correct `pgBin` in `C:\Pharmacy\config\server.json` |
| Another backup or restore is still running | Wait. If it stays for more than an hour, restart the computer when the pharmacy is closed |

A failed backup never removes an older one. Until backups work again, everything entered since the last one would be lost if the disk broke, so solve it the same day.

"The result of the backup could not be stored in the database" in `server.log` means that the backup is good, but the page "State of the system" does not show it. Just after an update this is normal once, because the backup is made before the database is changed. Otherwise look at the message behind it.

### Lost file

"… uploaded file(s) are missing or damaged" (exit code 2) means that the backup is complete, but an uploaded file (a picture of a prescription or a receipt of an expense) is no longer in the folder of the application. The message gives the name of the file. Copy it back from the backup: for the file `01ab…` from `E:\PharmacyBackup\files\01\` to the folder `01` in `Files.RootPath` (see `appsettings.Production.json`). Tell the manager, because somebody or something deleted it.

### Damaged copy

"… file(s) on the backup disk were damaged" means that the backup is complete, but the backup disk changed a picture that was copied before. The backup copies it again from the application; if the application lost it too, the message of "Lost file" comes as well. Each backup checks a part of the pictures, and all of them are checked after about 10 hours of work. If the message comes again, the disk is failing: replace it.

## Restore

Use it when data is lost or damaged, or when no version runs. It puts a backup into a **new** database and a **new** folder. It never overwrites the ones in use.

1. Decide with the owner. Everything entered after the backup will be missing in the application.
2. Find the backup. The name is its time: `E:\PharmacyBackup\pharmacy-20261224-231500` is from 24 December 2026, 23:15.
3. Restore it to look at it. The pharmacy goes on working meanwhile. Give names that do not exist yet.

```powershell
.\restore.ps1 -Backup E:\PharmacyBackup\pharmacy-20261224-231500 -Database pharmacy_try1 -FilesPath C:\Pharmacy\files_try1
```

4. The good end is "… tables and all totals equal". Any "RESTORE FAILED" means: do not use it, and try the backup before that one.
5. To work with it, run it again with other new names and `-GoLive`. The application stops for a moment and starts with the restored data.

```powershell
.\restore.ps1 -Backup E:\PharmacyBackup\pharmacy-20261224-231500 -Database pharmacy_20261224 -FilesPath C:\Pharmacy\files_20261224 -GoLive
```

6. Sign in, open the last invoice, one prescription with its picture and one expense with its receipt. Write down what must be entered again.

The old database and folder stay for examination. The settings from before are kept as `C:\Pharmacy\config\appsettings.Production.before-<time>.json`.

If a restore was tried after the update of a program version: go back to that version first (`update.ps1 -BackTo`), then restore.

### Restore drill, every month

1. Restore the newest backup to look at it, as in steps 2 to 4 above, best on another computer. Note the time when you start.
2. Look for the last invoice and one prescription in the restored database, or start the application with it. Note the time.
3. The owner records it on the page "State of the system", "Record a drill": time, backup used, where, minutes, and whether it worked. A failed drill is recorded too.
4. Delete the database and the folder of the drill. Never the ones in use: compare the names with `C:\Pharmacy\config\appsettings.Production.json` first.

The page warns when no good drill was recorded for 35 days.

### The server itself is lost

You need the backup disk, the last release package with its `.sha256` file, `caddy.exe`, and a new computer with PostgreSQL. Keep a copy of the package beside the backups.

1. Install as at the beginning, with `install.ps1`. The definition file may hold any name and a new owner password; the restore replaces them.
2. Restore the newest backup with `-GoLive` as above.
3. Before anybody signs in, enter the old settings again as in [Change a setting](#change-a-setting); they are not part of a backup, because they hold passwords:
   - the mail settings (`Email`), and `MalwareScanner:Host` when there is a scanner;
   - the old `Encryption:NationalIdKey`, when the pharmacy collects national IDs. Without it the numbers cannot be read any more;
   - the old `Auth:MfaKey`. Without it: [Lost key of two-step sign-in](#lost-key-of-two-step-sign-in).

   Run `.\apply-settings.ps1` once, after all of them.
4. Everybody signs in again.
5. Install the certificate of the web server on every computer again.

Until this was done once on a second computer, count it as not proved ([RESTORE-PROOF.md](RESTORE-PROOF.md)).

## The key for national IDs

`Encryption:NationalIdKey` in `C:\Pharmacy\config\appsettings.Production.json` encrypts the national IDs of patients. `install.ps1` creates it. It matters only while the setting "Record the national ID of patients" is or was on.

- **Before the setting is switched on:** copy the value on paper or into a password manager, away from the server and from the backup disk. Neither the database nor a backup contains it.
- **Never change it** while national IDs are stored: they become unreadable, and every try is answered with `PATIENTS.NATIONAL_ID_UNAVAILABLE`. Put the old key back as in [Change a setting](#change-a-setting), and they are readable again.
- **A server that was installed before 28 December 2026** has no key. Add it once; the script never replaces an existing one:

```powershell
.\add-keys.ps1
```

- **"The key … was not added"** means that the database already has national IDs or secrets of two-step sign-in, but the settings have no key: it was lost. Look for the old one (safe, password manager, `config\appsettings.Production.before-….json`) and put it back as in [Change a setting](#change-a-setting). Only when it is lost for good: `.\add-keys.ps1 -OldKeyIsLost` makes a new one. The old numbers stay unreadable and must be entered again.

## A patient was anonymized

The owner does this on the page of the patient, and it cannot be undone. Some things stay:

- What somebody typed about the patient in a prescription, in the reason of a cancelled sale or of a return, or in a note at the inspection of returned goods. The same reasons are in the audit log, which nobody can change. The staff should never write names there.

- Backups from before still contain the person until they are deleted (35 days).
- After a restore of such a backup the patient is there again. Keep a list of the codes of anonymized patients with their dates, without names, away from the server, and repeat the anonymization after a restore.

## Audit log cannot be written

Users see "The change was not saved because it could not be recorded in the audit log" (code `AUDIT.WRITE_FAILED`). This is intended: a change that cannot be recorded is refused and leaves nothing behind. Reading still works, except medical data, whose reading is recorded too.

1. Tell the staff to write sales on paper. Nothing was half saved, so they enter them later.
2. Run `.\status.ps1`. A full disk is the most frequent reason: free space, and try again.
3. Restart the database and the application: `Restart-Service` with the name shown by `Get-Service postgresql*`, then `Restart-Service PharmacyApi`.
4. Still refused: look for "The audit log cannot be written" in the newest `C:\Pharmacy\logs\api-….log`. The same line holds the reason that PostgreSQL gave. Ask for help with this line.

Never delete audit entries or remove the protection of the table to "make it work".

## Audit log failed its check

The program seals every entry of the audit log together with the one before it, and checks the seals every night. A failed check means that somebody changed the table outside the program, or that a restore or a disk damaged it. The owner sees the same under "Audit log", "Check of the audit log".

1. Reason `UnsealedBacklog`: nobody changed anything; the job that seals does not run. `Restart-Service PharmacyApi`, wait two minutes, and let the owner press "Check now".
2. Any other reason: **change nothing.** Write down the time, the reason and the number of the entry. Make a backup now (`.\backup.ps1`) and keep it together with the newest backup from before the failure; do not let them be deleted (copy both folders to another place).
3. Tell the owner who has administrator rights on the server and on PostgreSQL. Ask for help: the entry can be compared with the older backup.
4. The check fails again every night, because a changed entry cannot be repaired. New entries are sealed and protected all the same.

Every good check writes a line "The audit log of … is unchanged up to entry … with hash …" into `C:\Pharmacy\logs\api-….log`. These lines prove what the log looked like, also against somebody who can change the whole database. Copy the newest one to another place from time to time, or let the owner write down the seal from the page.

## Malware scanner is down

Only when a scanner is set up. New pictures of prescriptions stay "Being checked" and cannot be opened. After 10 minutes they become "Check failed". Prescriptions with controlled medicines cannot be verified meanwhile. Everything else works.

1. `Get-Service clamd`, then `Start-Service clamd`. It needs a minute or two to load.
2. It stops again: usually too little memory (it needs about 3 GB for itself), or signatures that are damaged. Run `freshclam` in its folder, then start it again.
3. Run `.\status.ps1`. The message about the scanner must be gone.
4. Ask the staff to add the pictures marked "Check failed" again. The application does not repeat them by itself.

Do not switch the scanner off in the settings to get around this: that is a decision of the owner.

## Notifications come late

New notifications appear at once over an open line between the page and the server. Without it the page asks every minute, so nothing is lost.

1. Load the page again. Try another computer: a program that filters web traffic on one computer can block the line.
2. All computers: look into `C:\Pharmacy\config\Caddyfile`. It must have the line `@api path /api/* /hubs/*`. A server that was installed before 29 December 2026 has only `handle /api/* {`: replace this line by the two lines `@api path /api/* /hubs/*` and `handle @api {`, then `Restart-Service PharmacyWeb`.

## Forgotten owner password

First choice: "Forgot password" on the sign-in page, when e-mail is set up. Another owner can also give a temporary password in the application. This is for when neither works. It is only for owners; the owner helps all others.

1. Be sure that the person in front of you is the owner. Whoever gets this password can see and change everything.
2. Run:

```powershell
.\reset-owner-password.ps1 -Email owner@pharmacy.example
```

3. The temporary password is shown once. Hand it over in person; do not send it and do not write it into a file.
4. The owner signs in and must choose a new password. All other sessions of the owner have ended, and two-step sign-in is off for this owner. Turn it on again under "My account".

The audit log records the reset as an action of the system, by the operator. "There is no active owner with this e-mail address": check the spelling. A deactivated owner is not changed.

## Two-step sign-in: the key

`C:\Pharmacy\config\appsettings.Production.json` holds `Auth:MfaKey`. It encrypts what the telephones of the users share with the server. It is not part of a backup. Copy its value once, on paper or into a password safe, away from the server.

A server that was installed before 28 December 2026 has no key; the log says "Two-step sign-in is OFF" at every start. Add one, once; the same script adds a missing key for national IDs:

```powershell
.\add-keys.ps1
```

The application restarts for a moment. The script never replaces an existing key.

### Lost key of two-step sign-in

After a restore on another server, or when somebody changed the setting, everybody with two-step sign-in is refused with "Two-step sign-in does not work on this server at the moment". Nobody is let in with the password alone; that is intended.

1. Do you have the old key? Put it into `Auth:MfaKey` as in [Change a setting](#change-a-setting). Everything works again.
2. No old key: be sure that there is a new one (`.\add-keys.ps1 -OldKeyIsLost`), then let the owner in with `.\reset-owner-password.ps1` ([Forgotten owner password](#forgotten-owner-password)).
3. The owner opens "Users", then every user with "Two-step sign-in: Yes", and presses "Remove two-step sign-in". Each of them signs in with the password and turns it on again.
