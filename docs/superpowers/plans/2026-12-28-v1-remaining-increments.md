# V1.2 to V1.4: Task Breakdown

Written 2026-12-28, when the owner asked for all remaining V1 stories. 35 stories in five parts. Parts A to D run at the same time, each in its own worktree and branch from `work/v1-rest`; part E starts when one of them is merged.

| Part | Branch | Stories, in this order | Owns |
|---|---|---|---|
| A Stock | `work/v1-stock` | US-04-17, US-04-23, US-04-24, US-04-25 | Module Inventory |
| B Security | `work/v1-security` | US-01-09, US-01-18, US-01-19, US-10-06, US-10-03, US-10-05 | Modules Identity, audit in Platform and BuildingBlocks |
| C Finance | `work/v1-finance` | shared exports (below), US-09-19, US-09-14, US-09-15, US-09-02, US-09-04, US-09-06, US-09-09, US-09-11, US-09-12, US-09-17, US-09-20, US-09-21 | Module Finance; read contracts and expense payouts in Sales |
| D Patients and catalog | `work/v1-patients` | US-07-08, US-07-09, US-07-13, US-07-10, US-07-11, US-03-13, US-03-16, US-07-17, US-07-16 | Modules Patients, Catalog |
| E Notifications and operations | `work/v1-notifications` | US-10-10, US-10-11, US-10-12, US-10-24 | Notifications in Platform |

## Shared pieces and design decisions

- **Exports (part C builds this first, alone in its commits).** One table of background exports in BuildingBlocks (`platform.file_exports`: organization, requester, kind, parameters, status, file, row count, expiry), one job, and a contract by which a module registers a kind of export. US-09-19, US-10-05, US-03-16 and US-07-16 use it. The file is streamed by an authorized endpoint to its requester only, instead of a pre-signed link (D-06). The permission is checked again when the file is made and when it is downloaded. B and D do their export stories last and merge this piece when it is ready.
- **Daily summary (US-09-02)** works without an outbox (D-13). It may never differ from the reports: it is calculated by the same SQL. Changed days are found from the documents, recalculated by a job, and checked at night.
- **One branch (D-17):** criteria about several branches are built where the code is the same (scope of the user), not as extra screens.
- **Second organization (D-01, D-03):** as in the first release: every query names `organization_id`; criteria that need a second organization are tested where the test kit can create one, otherwise deferred with a row in DEFERRED-SCOPE §5.
- **Two-step sign-in** follows RFC 6238 with the framework's HMAC. The secret is stored encrypted, a used code is refused, recovery codes are stored as hashes.
- **Custom roles** never give a permission that their author does not hold. System roles stay in code.
- **Role grants** follow the matrix of the specification. A grant that the specification leaves open is given to the smaller group and listed in the hand-over.
- **Migrations** of BuildingBlocks: C takes 0006, B takes 0007 and 0008, E takes 0009. Every other module belongs to one part; C and E ask before they add a migration to a module of another part.

## Done means

[DEFINITION-OF-DONE.md](../../roadmap/DEFINITION-OF-DONE.md) and [IMPLEMENTATION-CONVENTIONS.md](../../IMPLEMENTATION-CONVENTIONS.md); every criterion named by a test or deferred with a reason; screens in both languages; a browser journey for each part; specification, decisions table, database and API design and the Arabic user guide updated. The pictures of the guide, STORY-COVERAGE, MASTER-SDD §0 and RELEASE-PLAN are updated once, at the end.
