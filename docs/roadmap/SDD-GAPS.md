# SDD Gaps

**Date:** 2026-12-24 · **Scope:** MVP requirements of the modules that are built: Identity, Organization, Platform, Catalog, suppliers, Patients, Prescriptions without dispensing, cash sessions, quote and POS search.

What the code still lacks against the documents. The requirement stays as written; the action is a suggestion, nothing here is deferred until the owner says so.

Not listed: items that are already deferred ([DEFERRED-SCOPE.md](DEFERRED-SCOPE.md), among them every check with a second organization, D-01 and D-03), and stories of modules that are still being built (inventory, goods receipts, sale, returns, dispensing, reports, POS screen). [STORY-COVERAGE.md](STORY-COVERAGE.md) shows every criterion that no test names.

## 1. Missing or different

| Id | What is missing | Suggested action |
|---|---|---|
| US-01-02-AC1 | The time of the last sign-in is not stored on the user (`LastLoginAt`); login history has it | build |
| US-01-02-AC3, FR-01-005 | `GET /auth/me` returns neither the organization name nor `mfaEnabled` | build |
| FR-01-012 | The list of blocked passwords has 19 entries instead of at least 10,000; the e-mail name is checked from 3 characters instead of 4; a weaker stored hash is not renewed at sign-in | build |
| US-01-03, ADR-005 §4.4 | `X-Requested-With` and `Origin` are not checked on refresh and logout; the web client does not send the header | build |
| US-01-03-AC2, SPEC-01 §17 | No security e-mail to the user when a refresh token is used twice | build |
| NFR-01-013 | Login attempts (180 days) and ended refresh tokens are never deleted | build |
| US-01-08-AC1, FR-01-019 | Permissions have Arabic and English names but no descriptions | build |
| FR-01-018, API-DESIGN §10 | No limit of 30 refreshes a minute per IP and no general limit of 300 requests a minute per user | build |
| US-02-08-AC5, AC6, FR-02-025 | `GET /branches/{id}/document-sequences` does not exist | build |
| US-06-11-AC1, FR-06-027 | The owner of a session is not notified when it is closed by force | build |
| US-06-11 (own session) | A forced close of the own session gives 422; the story says 400. One of the two must change | build |
| SPEC-06 §13 (OD-06-12) | No daily notice for sessions that are open for more than 24 hours | build |
| SPEC-10 §8.2 | `CASH_VARIANCE` is sent to accountants too, but the role lacks `sales.cash-sessions.manage`, so no accountant receives it | build |
| US-10-01-AC2 | A failed audit write rolls the change back, but the 500 answer has no code (`AUDIT.WRITE_FAILED`, `COMMON.INTERNAL_ERROR`) | build |
| US-10-01-AC3, FR-10-002 | Audit rows have no IP address, user agent, actor type or metadata; so FR-10-012 cannot filter by actor type | build |
| US-10-02-AC1, FR-10-006 | `GET /audit/event-types` gives neither the owner specification nor localized names; the web application translates the codes | build |
| US-10-02-AC3 | Nothing fails when a registered event has no test that writes it | build |
| US-10-21, FR-10-044 | The texts are loaded all at once, not per page | build |
| US-10-22, FR-10-049 | Server messages are English only; `Accept-Language` is ignored; an unknown code cannot fall back to a translated server message | build |
| US-08-05-AC2, AC3, FR-08-012 | No malware scanner; uploaded files are `NotScanned` and can be opened, also in production (OD-G-01) | defer by owner's decision |
| SECURITY §10.1 | HSTS, content security policy and the other browser headers are not set by the application; `index.html` has an inline script that a strict policy would block. Decide whether the web server sets them | build |
| SPEC-04 FR-04-026, SPEC-06 FR-06-037 | Deadlocks are not repeated by the server; the answer is 503 and the client repeats | build |
| US-02-01-AC5 | No `COMMON.TENANT_MISMATCH` security event. Composite foreign keys refuse a row that points to another organization, but nothing checks the row itself | defer by owner's decision |
| US-02-01-AC1 | Nobody checks that an organization id in a header or query is ignored | test |
| US-02-01-AC2 | Only some endpoints are tested without a token; test all of them, as the role matrix does | test |
| US-02-04-AC3 | A fault in the middle of provisioning is not tested (only refused input is) | test |
| US-02-08-AC4 | The change of year in the time zone of the branch is not tested | test |
| US-02-08-AC7 | Two branches with their own numbers are not tested | test |
| US-10-01-AC2 | A failing audit insert is not tested | test |
| US-10-01-AC8 | No test that no route or job changes audit rows | test |
| US-10-23, FR-10-051, NFR-G-08 | No automatic contrast and accessibility checks in light, dark, Arabic and English | test |
| US-10-23, FR-10-050 | No flash of the wrong theme at page load; printouts are always light | manual check |
| NFR-G-09 | Start of the web application within 3 seconds on a normal laptop | manual check |
| NFR-G-05 | Backup of the database and the `Files:RootPath` folder, and one restore on the real server | manual check |
| US-01-06, US-01-11 | E-mails arrive through the real mail server and their links open the web application | manual check |

| Suggested action | Rows |
|---|---|
| build | 21 |
| test | 8 |
| manual check | 4 |
| defer by owner's decision | 2 |

## 2. Test exists, id missing

These criteria are tested, but the comment of the test does not name them. Add the id (`// US-01-02-AC4`), then the coverage report counts them. 54 criteria:

| Criterion | Test |
|---|---|
| US-01-02-AC4 | AuthEndpointsTests.Me_requires_a_valid_access_token |
| US-01-05-AC5 | AuthEndpointsTests.Change_password_requires_authentication_and_returns_204 |
| US-01-08-AC5 | PermissionCatalogTests.Owner_holds_every_organization_permission |
| US-02-01-AC8 | TenantFilterTests.Every_tenant_owned_entity_has_a_query_filter (EF entities only; plain SQL has no such test) |
| US-02-04-AC4 | ProvisioningTests.A_second_organization_is_refused_by_default_and_nothing_is_created (a repeat is refused, there is no key) |
| US-02-08-AC1, AC2 | DocumentNumberTests.Number_format_is_branch_type_year_and_six_digit_sequence, Parallel_postings_with_rollbacks_produce_gapless_unique_numbers |
| US-02-10-AC3 | AuthorizationTests.A_user_of_one_branch_is_denied_on_every_route_of_another_branch |
| US-03-01-AC6, US-03-02-AC7, US-03-04-AC9, US-03-05-AC7, US-03-06-AC9, US-03-09-AC4, US-03-10-AC4, US-03-12-AC4 (permission part) | AuthorizationTests.Every_role_without_the_permission_is_denied_on_every_endpoint |
| US-03-12-AC2 | CatalogPriceTests.Prices_of_other_branches_are_neither_changed_nor_shown, CatalogListTests.Cost_fields_exist_only_for_users_who_may_see_costs |
| US-06-01-AC6, AC7, US-06-02-AC5, AC6, US-06-04-AC5, US-06-08-AC6, US-06-11-AC5 (permission and branch part) | AuthorizationTests.Every_role_without_the_permission_is_denied_on_every_endpoint, A_user_of_one_branch_is_denied_on_every_route_of_another_branch |
| US-06-07-AC1 | ManagerOverrideTests.A_manager_approves_without_getting_a_session |
| US-06-07-AC7 | ManagerOverrideTests.The_requester_needs_the_pos_permission_the_branch_and_valid_input |
| US-08-01-AC4 | SettingsTests.An_invalid_value_is_refused_and_nothing_is_stored (unknown key) |
| US-08-01-AC5 | SettingsTests.Everyone_reads_settings_but_only_the_right_roles_change_them |
| US-08-02-AC4, US-08-03-AC6, US-08-06-AC4, US-08-08-AC7, US-08-09-AC5, US-08-10-AC4 | AuthorizationTests.Every_role_without_the_permission_is_denied_on_every_endpoint, A_user_of_one_branch_is_denied_on_every_route_of_another_branch |
| US-10-01-AC1 | AuditAndEventsTests.Audit_row_is_committed_with_the_transaction_and_rolled_back_with_it |
| US-10-01-AC4 | AuditSearchTests.The_detail_shows_only_the_changed_fields |
| US-10-01-AC5 | PatientsTests.Update_needs_the_current_etag_and_is_audited_without_values |
| US-10-01-AC6 | AuditAndEventsTests.Audit_log_is_append_only |
| US-10-01-AC7 | ManagerOverrideTests.Every_refusal_looks_the_same_and_is_audited |
| US-10-02-AC2 | AuditSearchTests.Every_event_code_in_the_source_is_in_the_catalog |
| US-10-02-AC4 | AllergiesTests.Every_answer_with_medical_data_is_logged_once |
| US-10-02-AC5 | AllergiesTests.Without_a_log_entry_no_medical_data_is_returned_or_changed |
| US-10-02-AC7 | AuthorizationTests.Every_role_without_the_permission_is_denied_on_every_endpoint |
| US-10-04-AC8 | web: audit.test.tsx "filters, loads more, and shows an entry with its changes in the time zone of the branch" |
| US-10-13-AC1, AC2, AC3 | NotificationTests.The_list_has_pages_and_the_unread_count_is_split_by_branch, Status_changes_are_repeatable_and_limited_to_the_own_notifications, The_center_needs_the_permission; web: notifications.test.tsx (4 tests) |
| US-10-17-AC1, AC2, AC3 | SettingsTests.The_branch_value_wins_over_the_organization_value_and_can_be_removed, An_invalid_value_is_refused_and_nothing_is_stored, Everyone_reads_settings_but_only_the_right_roles_change_them |
| US-10-21-AC1, AC2 | web: locales.test.ts (3 tests), App.test.tsx "starts at the login page in Arabic RTL and switches to English LTR"; UserPreferencesTests.Unsupported_values_are_refused_and_nothing_changes |
| US-10-22-AC1 | web: format.test.ts (5 tests), catalog.test.tsx "shows first the name the organization chose" |
| US-10-23-AC1 | web: App.test.tsx "applies the dark class for the dark theme and removes it for light" |

The two `AuthorizationTests` methods call every endpoint, so a new endpoint is covered without a new test.

## 3. Role grants to decide

The specifications name these grants, but the matrix in the code ([SPEC-01](../specs/SPEC-01-IDENTITY-ACCESS.md) §5.3) does not have them (OD-01-10). Grant, or remove from the specification. `OWNER` has every permission.

| Role | Named by a specification, not granted |
|---|---|
| `PHARMACIST` | `patients.allergy-alerts.acknowledge` (without it only the Owner can acknowledge an allergy alert, so sales with an alert stop), `sales.returns.inspect`, `catalog.reference-data.manage`, `prescriptions.prescribers.manage`, `prescriptions.controlled-register.read`, `prescriptions.interactions.override`, `inventory.batches.override-fefo`, `inventory.batches.quarantine`, `inventory.write-offs.create`, `inventory.stock.read-other-branches`, `procurement.suppliers.read`, `procurement.receipts.read`, `procurement.receipts.create`, `procurement.receipts.post`, `reports.inventory.read` |
| `CASHIER` | `patients.profiles.manage` |
| `INVENTORY` | `procurement.supplier-returns.read`, `inventory.reorder-settings.manage`, `inventory.stock.read-other-branches`, `catalog.costs.read` |
| `ACCOUNTANT` | `procurement.receipts.read`, `procurement.supplier-invoices.read`, `procurement.supplier-returns.read`, `procurement.supplier-ledger.read`, `procurement.supplier-ledger.manage`, `sales.sales.read-cost`, `catalog.costs.read`, `catalog.medicines.export`, `reports.organization.read`, `finance.expenses.approve`, `inventory.batches.read` |
| `MANAGER` | `catalog.medicines.import`, `catalog.costs.read`, `prescriptions.prescriptions.create`, `prescriptions.prescriptions.cancel`, `prescriptions.prescribers.manage`, `prescriptions.controlled-register.read`, `finance.expenses.approve`, `org.branches.update`, `notifications.customer.manage` |

The matrix also gives some roles more than the specifications name: `MANAGER` has every inventory, procurement and sales permission (for example opening balances and supplier payments) and `patients.medical.read`; `OWNER` can verify prescriptions and dispense controlled medicines.

## 4. Decisions between documents

| Subject | State |
|---|---|
| Money in JSON | The API uses exact numbers (API-DESIGN §3). SPEC-09 §8 and §10 ask for strings. Decide before reports are built |
| Forced close of the own session | US-06-11 says 400, the API answers 422 |
