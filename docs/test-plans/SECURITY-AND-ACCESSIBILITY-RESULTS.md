# Security and Accessibility: what is tested, and the results

**State:** 2026-12-25, branch `work/ops` · **Plans:** [SECURITY-TEST-PLAN.md](SECURITY-TEST-PLAN.md), T-9.1 and T-9.3 of the [execution plan](../superpowers/plans/2026-11-10-implementation-execution-plan.md)

Everything ran against our own code on localhost, on one Windows development computer. Nothing here replaces the external penetration test (S9), which is still to be done (D-16, risk R-26).

## 1. Security suites

| Suite | Tests | Result |
|---|---|---|
| S1 Authorization | `AuthorizationTests` (every endpoint with every role without the permission, every branch route from another branch), `HostileRequestTests.A_role_with_the_permission_is_let_in_…` (the other half), `TenancyTests` (every endpoint without a token), `InventoryCorrectionTests` (separation of duties) | pass |
| S2 Other pharmacy | Deferred (D-03). `OtherOrganizationTests` nevertheless calls every route with the ids of a second pharmacy | pass |
| S3 Sign-in and sessions | SEC-A-01, 03, 04, 05, 07 to 11: `LockoutTests`, `AuthServiceTests`, `AuthEndpointsTests`, `SessionTests`, `SignInSecurityTests`, `PasswordResetTests`, `ManagerOverrideTests`. SEC-A-02 (difference of the medians under 50 ms, 40 attempts each instead of 1,000) and SEC-A-06 (forged tokens): `HostileRequestTests` | pass |
| S4 Input and files | SEC-I-01, 02, 03, 08, 09: `HostileRequestTests` sends about 50 hostile requests to every list and 17 hostile bodies to every other endpoint. SEC-I-06: `PrescriptionAttachmentsTests`, `FileStorageTests`, `AttachmentScanTests`. SEC-I-07: `CsvTests`, `SalesReportTests`. SEC-I-05: React escapes every text and nothing uses `dangerouslySetInnerHTML`; the end-to-end tests run with the content security policy. SEC-I-10: the general limit in `SignInSecurityTests`, the patient search in `PatientsTests` | pass; the fault it found in the prescriptions is corrected |
| S5 Sensitive data | SEC-D-01: `HostileRequestTests.The_log_has_no_secrets_…` reads a real log file. SEC-D-02 to 04: `PatientsTests`, `AllergiesTests`. SEC-D-05: `HostileRequestTests`, `UnhandledExceptionTests`. SEC-D-07: `InventoryBatchTests`, `InventoryStockTests`, `SalesReportTests` | pass |
| S6 Audit | SEC-L-01: `AuditTrailTests.Every_event_that_is_written_has_a_test`. SEC-L-02, 03: `AuditAndEventsTests`. SEC-L-04: `AuditChainTests` (2026-12-28). SEC-L-05 is V1 (US-10-07) | pass |
| S7 Static analysis | `node scripts/security/scan.mjs`: vulnerable NuGet and npm packages, secrets in tracked files. The .NET analyzers run with every build as errors | 0 vulnerabilities, 0 secrets |
| S8 Dynamic analysis | Headers: `SecurityHeadersTests`; policy in the page: every end-to-end test fails on a violation; hostile requests as in S4 | pass |

**Not done, and who has to:**

| Open | Who |
|---|---|
| OWASP ZAP baseline and authenticated scan (S8): the program is not on this computer | the technician, on the real server before go-live |
| TLS versions, certificate and headers of the web server | the technician, on the real server |
| CodeQL or Semgrep (S7): needs a hosted runner or an installation | the owner decides |
| External penetration test (S9) | an external expert; deferred by D-16 |
| Scan by a real ClamAV | the technician, see [MANUAL-CHECKS](MANUAL-CHECKS.md) |

## 2. Accessibility (WCAG 2.2 AA)

`web/tests/e2e/accessibility.e2e.ts` opens every page of the application with real records, in Arabic and English, in Chromium:

- `axe` with the real layout and colours, in the light and the dark theme on a desktop, and in the light theme on a phone;
- the Tab key through each page: every stop shows the focus, is on the screen, and the focus leaves the page again;
- one heading of level 1 on each page; the first link skips the menu; a dialog keeps the focus, closes with Esc and gives the focus back.

**Result:** pass. Corrected: tables wider than the screen could not be scrolled with the keyboard, and the button for a branch price had a spoken name without its visible text. A fault in the point of sale that the test found is corrected on `main`.

**Not covered by a program:** the reading order and the texts in a real screen reader (NVDA with Arabic), and a real barcode scanner. A person has to check both before go-live.
