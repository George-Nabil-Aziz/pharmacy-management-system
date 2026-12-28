# How to resume the implementation

Updated 2026-12-28. Open a new Claude Code conversation in this folder and paste the prompt below. Change its first line to the part you want:

| Word | Part |
|---|---|
| `V1.2` | Stocktakes; quarantine and recall of batches (recommended next) |
| `V1.3` | Custom roles, two-step sign-in, stronger audit |
| `V1.4` | Expenses, more reports, patient history and privacy tools, notification rules |
| `go-live` | Installation in the pharmacy, with docs/operations/GO-LIVE-CHECKLIST.md |

```
Build V1.2 of the Pharmacy Management System in this folder. Report to me in simple Egyptian Arabic, short and without technical terms; keep code and documents in simple English.

State on 2026-12-28: the first release and V1.1 (purchasing) are built, tested and on main. V1.2, V1.3 and V1.4 are not started. All branches work/* are merged. The system is not installed in the pharmacy yet; that needs people and the real server.

Read first:
- docs/MASTER-SDD.md section 0: what is built and what comes next
- docs/IMPLEMENTATION-CONVENTIONS.md: how code is written (binding), and docs/architecture/SYSTEM-ARCHITECTURE.md section 0
- docs/roadmap/RELEASE-PLAN.md section 5: the stories of each part; then their specification, stories and test cases
- docs/roadmap/DEFERRED-SCOPE.md: what must not be built now (one pharmacy, one branch, no Docker)
- docs/ASSUMPTIONS-AND-OPEN-DECISIONS.md section 2: decisions already taken
- docs/roadmap/OWNER-QUESTIONS-REVIEW.md section 2: small known limits

Find where you are: run git fetch, git status and git log. Trust git more than any note.

Rules:
- Write the task breakdown of the part before the code.
- Several agents may work at the same time, each in its own git worktree and branch, started from main. Three or four are enough for this computer. Give each its own PHARMACY_E2E_DATABASE, PHARMACY_E2E_API_PORT and PHARMACY_E2E_WEB_PORT.
- Review what an agent delivers before merging it, most carefully stock, money, permissions and patient data.
- Merge into main only when every check of scripts/dev/test-all.ps1 and the journeys (npm run e2e in web) pass, then push main and look at the result on GitHub. The repository is public: look for secrets before each push.
- Every acceptance criterion of a built story needs a test that names it, a deferral with a written decision, or a manual check. "node scripts/docs/story-coverage.mjs --missing" lists what is open.
- With each part, update the specification, docs/MASTER-SDD.md section 0, the Arabic user guide with its pictures, and this file. If the code contradicts a clear requirement, correct the code and not the document.
- Take technical decisions yourself and write them in the decisions table. Ask me only about scope, legal matters and publishing.
- Do not download the PostgreSQL programs.
```

## Notes for V1.2

- `quarantined_at` exists on batches and already blocks selling; the workflow that sets it is US-04-17. That story must also refuse a goods receipt into a quarantined batch (US-05-06-AC3, `PROCUREMENT.BATCH_QUARANTINED`).
- Stocktakes add their own movement types in a new migration; `reserved` stock of draft supplier returns exists since V1.1 and must be respected in a count.
- The role `PHARMACIST` has no `inventory.batches.quarantine` yet. Decide it with US-04-17 ([SDD-GAPS.md](roadmap/SDD-GAPS.md) §2).
- Transfers between branches (US-04-19 to US-04-22) are not part of V1.2: the pharmacy has one branch (D-17).
