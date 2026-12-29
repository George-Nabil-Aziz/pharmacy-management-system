# Implementation Conventions

How code in this repository is written. The specifications say what to build; this page says how. When a specification describes a heavier mechanism that is deferred ([DEFERRED-SCOPE.md](roadmap/DEFERRED-SCOPE.md)), this page wins.

## Module layout

Each module in `src/Modules/<Name>` has three projects:

- **Domain:** pure rules and calculations. No database, no ASP.NET Core.
- **Contracts:** the only project other modules may reference. Interfaces and records that use only .NET base types. A method that must join the caller's transaction takes a `System.Data.Common.DbTransaction`; the implementation wraps it with `DbSession.Join`.
- **Infrastructure:** services, SQL, migrations and endpoints. `<Name>Module.cs` registers services and maps endpoints. The host already calls it.

Allowed references are in SYSTEM-ARCHITECTURE §4.2. A module never reads another module's tables, except that foreign keys may point to an earlier module.

## Database

- Plain parameterized SQL through `Db` and `DbSession`. No new Entity Framework contexts.
- One business operation is one `db.TransactAsync(...)`. Returning a failure rolls back. Queries use `db.OpenAsync(...)`.
- Every query on business data filters on `organization_id`, taken from the `Actor` and never from the request.
- Migrations are `Migrations/NNNN_<Module><What>.sql`. The file name must be unique in the whole solution. Never change a committed migration.
- Every business table has `organization_id uuid NOT NULL`, a `UNIQUE (organization_id, id)` key, and composite foreign keys that include `organization_id`. Branch data has `branch_id` with a foreign key to `org.branches (organization_id, id)`. No row-level security (D-02).
- Uniqueness is guaranteed by a database constraint. The service turns the violation into the documented 409, so two simultaneous requests also get a clean answer.
- Money is `numeric` and `decimal`. Ids are `Guid.CreateVersion7()`. The time comes from `TimeProvider`.

## API

- Every endpoint calls `RequirePermission("...")`, `RequireSignedIn()` or `AllowAnonymous()`; otherwise it is denied to everyone. Branch routes start with `/api/v1/branches/{branchId}`, and the branch check is automatic.
- `http.Actor()` is the signed-in user. Answer with `http.Reply(...)`, `http.ReplyCreated(...)` or `http.Problem(...)`.
- Lists use `Paging` and `Page<T>`. Mutable records return `xmin` as the ETag, and updates require `If-Match` (428 when missing, 412 when stale).
- Authorization errors always use the SPEC-01 codes (`IDENTITY.PERMISSION_DENIED`, `IDENTITY.BRANCH_ACCESS_DENIED`, `ORG.BRANCH_NOT_FOUND`). `COMMON.FORBIDDEN` is not used.
- Messages: the title of a problem is the text of its code in `web/src/locales/*/errors.json`. The English message of an `Error` is shown only when the code has no text.
- Validation is plain code that collects every field error and returns `Errors.Validation(...)`.
- Sensitive operations call `s.AuditAsync(...)` in the same transaction, with the event code from SPEC-10 §8.3. Pass the values before and after; only the changed fields are stored, and the writer adds address, browser and actor type. A new event needs a test that asserts it was written; another test fails without one.

## Tests

- Test first. Integration tests use `IClassFixture<TestPharmacy>` and call the real API as a user with a role. The authorization matrix covers every new endpoint automatically.
- A comment on each test names the acceptance criterion or scenario it covers (`// US-03-06-AC1, TS-03-021`).
- Concurrency rules are tested with parallel requests, not by reading the code.
- Each test class gets its own database, copied from a template that is migrated once per set of migration scripts. A test never depends on data of another class.
- `node scripts/docs/story-coverage.mjs` shows which criteria are named by a test; `--missing` lists the MVP criteria without one.

## Repeated requests and other shared pieces

- Money, stock and numbered documents use `Idempotency-Key`: read it with the shared helper and run the operation with `db.TransactOnceAsync(...)`. The record is part of the same transaction (API-DESIGN §9).
- E-mails are rows in `platform.emails`, written in the transaction; the job sends them. Never send from a request.
- Notifications are published as `NotificationRequested` through `IDomainEventPublisher`, in the transaction. Give an `EventKey` when the event happens once, or a `DedupKey` for a state that can come again. Open pages are told by themselves after the commit.
- Anything outside the database that must follow a commit goes through `s.AfterCommit(...)`, never directly after a statement.
- A file that may be large is a background export: register an `IFileExportKind` and call `FileExports.RequestAsync` in the transaction of your own endpoint. Write it row by row with `DbSession.StreamAsync` and `CsvLines`. State, list, download, expiry, retry and notification are shared (`/api/v1/exports`, page `/exports`).
- Repeating work is an `IBackgroundJob` with an interval. It must be safe to run twice.

## Web application

- Folders and shared pieces are described in SYSTEM-ARCHITECTURE §0.5. Look in `ui/` and `lib/` before writing a new component or hook.
- Texts are only in `locales/ar` and `locales/en`, with the same keys. Every error code and list value of the server has a text; a test checks it.
- A component names every file of texts it uses in `useTranslation`, also those it reads with a prefix (`t('catalog:…')`): only named files are loaded. `common` and `errors` are always there.
- No `<style>` elements and no scripts inside the page: the content security policy refuses them.
- Use logical spacing (`ms-`, `pe-`, `text-start`), never left or right.
- Show the server's decision: totals, status and permissions come from the API. Hidden buttons are a convenience, not a control.

## Style

- Simple code: no layer, option or abstraction without a present use. Comments explain why, not what.
- Warnings are errors, and analyzers stay on.
