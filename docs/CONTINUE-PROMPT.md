# How to resume the implementation

Updated 2026-12-29. Open a new Claude Code conversation in this folder and paste the prompt below. The first release and V1 are built, so the next word is one of these. Change the first line of the prompt when you want V2:

| Word | First line of the prompt | Part |
|---|---|---|
| `go-live` (next) | Prepare the go-live of … | Installation in the pharmacy, with docs/operations/GO-LIVE-CHECKLIST.md. Needs the real server and people |
| `V2` | Plan V2 of … | You choose stories from docs/MASTER-SDD.md section 0.2; nothing is chosen yet |

```
Prepare the go-live of the Pharmacy Management System in this folder. Report to me in simple Egyptian Arabic, short and without technical terms; keep code and documents in simple English.

State on 2026-12-29: the first release and V1.1 to V1.4 are built, tested and on main. The system is not installed in the pharmacy yet; that needs people and the real server. V2 is not chosen.
Being finished: US-10-10, US-10-11, US-10-12 and US-10-24 (notifications about operations, their rules, delivery at once, state of the server) on branch work/v1-notifications. If git shows that the branch is not merged into main, finish it first.

Read first:
- docs/MASTER-SDD.md section 0: what is built, what is left and why, what comes next
- docs/operations/GO-LIVE-CHECKLIST.md and docs/operations/RUNBOOK.md: what is open before the pharmacy may work with real data, and how to do it on the server
- docs/IMPLEMENTATION-CONVENTIONS.md: how code is written (binding), and docs/architecture/SYSTEM-ARCHITECTURE.md section 0
- docs/roadmap/DEFERRED-SCOPE.md: what must not be built now (one pharmacy, one branch, no Docker)
- docs/ASSUMPTIONS-AND-OPEN-DECISIONS.md section 2: decisions already taken
- docs/roadmap/OWNER-QUESTIONS-REVIEW.md section 2: small known limits
- for V2 also docs/roadmap/RELEASE-PLAN.md section 6 and docs/ADVANCED-FEATURES.md; then the specification, stories and test cases of what I choose

Find where you are: run git fetch, git status and git log. Trust git more than any note.

For go-live: only a person on the real server can close a line of the checklist. Prepare it, tell me who must do what, and never mark a line as done that nobody has done. Do not guess legal answers.

Rules:
- Write the task breakdown of a part before the code.
- Several agents may work at the same time, each in its own git worktree and branch, started from main. Three or four are enough for this computer. Give each its own PHARMACY_E2E_DATABASE, PHARMACY_E2E_API_PORT and PHARMACY_E2E_WEB_PORT, and its own folder for logs, so that no agent reads or overwrites the output of another.
- Run npm ci in web when web/package-lock.json changed, in each worktree. The checks do not install packages.
- Review what an agent delivers before merging it, most carefully stock, money, permissions and patient data.
- Merge into main only when every check of scripts/dev/test-all.ps1 and the journeys (npm run e2e in web) pass, then push main. The repository is public: look for secrets before each push.
- After each push look at "gh run list --branch main" until the run has passed. GitHub builds with a newer .NET SDK (10.0.405) than this computer (10.0.400). Its rules CA2026 and CA2027 failed twice although everything passed here.
- Every acceptance criterion of a built story needs a test that names it, a deferral with a written decision, or a manual check. "node scripts/docs/story-coverage.mjs --missing" lists what is open. Add a new story to the list BUILT in that script, otherwise it is not counted.
- With each part, update the specification, docs/MASTER-SDD.md section 0, the Arabic user guide with its pictures, and this file. If the code contradicts a clear requirement, correct the code and not the document.
- Take technical decisions yourself and write them in the decisions table. Ask me only about scope, legal matters and publishing.
- Do not download the PostgreSQL programs.
```
