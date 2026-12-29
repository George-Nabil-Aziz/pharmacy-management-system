# Manual Checks

**Date:** 2026-12-24 · **Related:** [RELEASE-PLAN.md](../roadmap/RELEASE-PLAN.md) §7 · [DEPLOYMENT-ARCHITECTURE.md](../architecture/DEPLOYMENT-ARCHITECTURE.md) §4 · [STORY-COVERAGE.md](../roadmap/STORY-COVERAGE.md)

What an automated test cannot prove. Do every check on the real server, with the version that goes live, and again after a change of the server, the web server or the mail server. Write date, name and result in the last table.

## MC-01 No flash of the wrong theme or language

Covers US-10-23, FR-10-050.

| Step | Expected |
|---|---|
| 1. Sign in, choose the dark theme and English, and sign out | Sign-in page in English and dark |
| 2. In the developer tools set the network to "Slow 4G", then reload the page five times | The page is dark and left-to-right from the first moment. No white flash, no Arabic text first |
| 3. Choose the light theme and Arabic, with the device set to dark, and repeat step 2 | Light and right-to-left from the first moment |
| 4. Choose "System" and switch the device between light and dark while the page is open | The page follows at once, without a reload |

## MC-02 Printed pages are always light

Covers US-10-23, FR-10-050.

| Step | Expected |
|---|---|
| 1. Choose the dark theme. Open a closed cash session and print the report on the receipt printer | Black text on white paper, 80 mm wide, one page as long as its content, cut once. Nothing of the menu or the buttons |
| 2. Print the same report on A4 | Black on white, all lines on the paper, margins of 15 mm |
| 3. Repeat both in Arabic and in English | Arabic runs from right to left; numbers and codes read correctly |
| 4. Repeat with a sales invoice when the POS screen exists | The same |

## MC-03 The application starts within 3 seconds

Covers NFR-G-09. Use a normal laptop of the pharmacy (4 cores, 8 GB) in the pharmacy network.

| Step | Expected |
|---|---|
| 1. Open a private window and the developer tools, "Network", with "Disable cache" on | — |
| 2. Open the address of the application. Read the time until the sign-in form can be used. Do it three times | Each time at most 3 seconds |
| 3. Sign in and read the time until the start page is there | At most 3 seconds |

## MC-04 Backup and restore

Covers NFR-G-05. The database and the folder `Files:RootPath` belong together: a prescription in the database points to its picture in the folder.

| Step | Expected |
|---|---|
| 1. Register a prescription with a picture and complete a sale. Note the invoice number | — |
| 2. Wait for the scheduled backup, or start it with `backup.ps1` | A new folder `pharmacy-<time>` is in the backup place, which is not on the disk of the server |
| 3. On another computer install the same version (`install.ps1`), then run `restore.ps1 -GoLive` with this backup ([RUNBOOK](../operations/RUNBOOK.md), "The server itself is lost") | "… tables and all totals equal" |
| 4. Sign in there | Works |
| 5. Open the invoice, the prescription and its picture. Compare the number of sales, medicines and patients with the server | Everything is there and equal |
| 6. Note the age of the newest data and the time from step 3 to step 5 | Within the limits of NFR-G-05 |

## MC-05 Web server, addresses and headers

Covers SECURITY-ARCHITECTURE §10.1, ADR-005 §4.4, US-10-01-AC3.

| Step | Expected |
|---|---|
| 1. Open the application by `http://` | It goes to `https://`, or does not answer |
| 2. In the developer tools look at the headers of the page and of a file under `/assets/` | The headers of DEPLOYMENT-ARCHITECTURE §4.1 |
| 3. Look at the headers of any `/api/` answer | `Content-Security-Policy: default-src 'none'…`, `Strict-Transport-Security`, `Cache-Control: no-store`; no `Server: Kestrel` |
| 4. Use every main page for a few minutes, open the picture and the PDF of a prescription, and print | No message about "Content Security Policy" in the console |
| 5. Sign in from two computers. As the Owner open the sign-in history of the user, and a new entry of the audit log | Each shows the address of the computer, not `127.0.0.1` and not that of the server |
| 6. Leave a page open for 20 minutes and go on working | No new sign-in is asked (the refresh passed the origin check) |

## MC-06 E-mails arrive

Covers US-01-06, US-01-11, US-01-03-AC2. Needs `Email:*` and `App:PublicUrl`, applied with `apply-settings.ps1` (RUNBOOK, "Change a setting").

| Step | Expected |
|---|---|
| 1. Invite a user with a real address at the usual provider of the staff | The e-mail arrives within 2 minutes, not in the spam folder, in the language of the user |
| 2. Open its link on another device | The page "choose a password" of the application opens over HTTPS. After saving, the user can sign in |
| 3. Open the same link again | "The link is not valid any more" |
| 4. Ask for a new password with "Forgot password" and use the link | As steps 1 to 3. A second e-mail says that the password was changed |
| 5. Stop the mail server (or give a wrong port), ask for a new password, wait 5 minutes and correct it | The application goes on working. The e-mail arrives after the correction |
| 6. Only when notifications by e-mail are wanted: turn on `EmailNotificationsEnabled`, choose "also by e-mail" for one kind, confirm the own address under "My account", and cause such a notification (US-10-15) | The e-mail arrives within 2 minutes, without names or amounts; its link opens the notifications |

MC-07 (a real ClamAV) is in [DEPLOYMENT-ARCHITECTURE](../architecture/DEPLOYMENT-ARCHITECTURE.md).

## MC-08 A real barcode scanner and a real receipt printer

Covers NFR-06 (point of sale), US-06-16. Needs the scanner and the 80 mm printer of the pharmacy.

| Step | Expected |
|---|---|
| 1. At the point of sale scan 20 boxes quickly, with the keyboard language Arabic and then English | Every box is in the cart once; no code appears in another field |
| 2. Scan while the payment window is open | "The scan was not accepted" |
| 3. Print a receipt of three lines with Arabic names | Everything is readable, nothing is cut off, the paper is cut after the footer |

## MC-09 A screen reader

Covers NFR for accessibility (WCAG 2.2 AA); `axe` and the keyboard are tested by a program. Needs NVDA with an Arabic voice.

| Step | Expected |
|---|---|
| 1. Sign in, open the medicines and search, with the screen off | The names of all fields and the number of results are spoken in Arabic |
| 2. Sell one medicine for cash | The total, the change and "the sale was recorded" are spoken |

## Results

| Check | Date | Version | Who | Result and remarks |
|---|---|---|---|---|
| MC-01 | | | | |
| MC-02 | | | | |
| MC-03 | | | | |
| MC-04 | | | | |
| MC-05 | | | | |
| MC-06 | | | | |
| MC-07 | | | | |
| MC-08 | | | | |
| MC-09 | | | | |
