# V2.1: Task Breakdown

Written 2026-12-29. The owner asked to continue all the work and to be asked nothing, so the stories were chosen here: of the 25 "more features" of [MASTER-SDD](../../MASTER-SDD.md) section 0.2, the 18 that need no legal answer, no licensed data, no outside provider and no second pharmacy or branch.

| Part | Branch | Stories, in this order | Owns |
|---|---|---|---|
| A Purchasing and labels | `work/v2-purchasing` | shared label printing (below), US-03-17, US-03-18, US-05-22, US-05-24, US-05-23 | Modules Procurement, Catalog |
| B Prescriptions and POS | `work/v2-prescriptions` | US-08-17, US-08-19, US-08-16, US-06-15, US-06-30, US-08-18 | Modules Prescriptions, Sales; allocation in Inventory |
| C Patients | `work/v2-patients` | US-07-14, US-07-15, US-07-12 | Module Patients |
| D Finance and platform | `work/v2-platform` | US-09-16, US-09-22, US-10-07, US-10-15, R-6 | Modules Finance, Platform; BuildingBlocks |

## Not chosen

| Stories | What is missing |
|---|---|
| US-06-28, US-06-29 loyalty points | The model (OD-06-08), and answers about tax and incentives on medicines (REG-06, REG-08) |
| US-08-20, US-08-21 text recognition | A provider and the privacy review (REG-04, REG-10) |
| US-08-22 drug interactions | A licensed source (REG-09). No medical data is invented |
| US-10-16 reminders to customers | A message provider and the privacy answer (REG-04) |
| US-10-14 platform announcements | Platform administrators (D-01) |

## Design decisions

- **What a legal answer may change is off by default:** `AllowGenericSubstitution` and `AllowPrescriptionRefills` are OFF (REG-08). US-06-30 only stores data; nothing is sent to anybody (REG-07).
- **Labels are printed by the browser, not made as PDF on the server.** Arabic needs text shaping, so a PDF library would be a large new dependency, and receipts are printed by the browser already. The server returns the data of the labels after all checks (limits, permission, access log); a print page has the exact size in mm, and "Save as PDF" gives a file. The criteria that name `application/pdf` are amended with this reason. Part A builds the shared pieces first, alone in its commits: the label sheet and the barcode drawing (EAN-13, Code 128) as SVG. Part B uses them for US-08-18, its last story.
- **A merge of patients never changes a sale or a prescription.** Other modules are asked for the documents of a set of patient ids (the patient and everybody merged into them). Part C adds this to the read contracts of Sales and Prescriptions and tells part B.
- **Allergy alerts at verification** use the check that exists in Patients. An unavailable check is shown and audited and does not block, as the story says.
- **Role grants** follow the matrix of the specification; what it leaves open goes to the smaller group and into the hand-over.
- **One branch, one organization:** as in V1 ([V1 plan](2026-12-28-v1-remaining-increments.md)). A criterion that needs a second organization is tested where the test kit can create one, otherwise deferred with a row in DEFERRED-SCOPE section 5.
- **Migrations:** each module belongs to one part, which takes its next numbers. Who needs one in a module of another part asks its owner. File names are unique in the whole solution.

## Done means

[DEFINITION-OF-DONE.md](../../roadmap/DEFINITION-OF-DONE.md) and [IMPLEMENTATION-CONVENTIONS.md](../../IMPLEMENTATION-CONVENTIONS.md); every criterion named by a test or deferred with a reason; screens in both languages; a browser journey for each part; specification, decisions table, database and API design and the text of the Arabic user guide updated. The pictures of the guide, STORY-COVERAGE, MASTER-SDD section 0 and RELEASE-PLAN are updated once, at the end.
