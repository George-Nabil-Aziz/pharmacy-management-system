# Prompt to resume the implementation

The project is paused after part of Phase 1. To resume, paste the prompt below into a new Claude Code session opened in this folder. Paste the same prompt again each time a session stops: it finds its place from `git log`.

```
Continue implementing the Pharmacy Management System in d:\AzmSquad\9015 Pharmacy until the R1 MVP is complete. The project was paused; I am resuming it now. Work autonomously; ask me only when a decision is truly mine (scope, publishing, legal). Report progress to me in Egyptian Arabic; keep code and docs in English.

Source of truth (read the relevant parts before each phase):
- docs/superpowers/plans/2026-11-10-implementation-execution-plan.md — task list T-1.x … T-9.x, order, dependencies, done-when
- docs/roadmap/DEFERRED-SCOPE.md + ADR-011 — one pharmacy, one branch, no Docker. Never build deferred items (RLS, multi-org, Hangfire, MinIO, SignalR, outbox, MFA, transfers…)
- docs/roadmap/DEFINITION-OF-DONE.md, the SPEC and story files of each task, docs/test-cases/TC-EPIC-*.md

Find where you are:
1. Run `git log --oneline -15` and `git status`. Commit messages name the tasks/stories already done. Do not trust any task ID written in this prompt; trust git.
2. The next task is the first one in the execution plan that is not done. Phase 1 so far: T-1.1, T-1.2, T-1.3, US-01-05 and the permission catalog part of T-1.5 are done; the authorization enforcement part of T-1.5 (US-01-10, US-02-10) is not.
3. The README status line says "paused". Change it to "in progress" in the first commit.

For each task, in plan order:
- Read its stories' acceptance criteria and test cases.
- TDD: failing test first (xUnit / Vitest), then code, then refactor.
- Dev DB: run `npm run start` in tools/db-local (embedded PostgreSQL, port 5434), or let scripts/dev/test-all.ps1 start it; do not start it twice. Run scripts/dev/test-all.ps1. The whole build (warnings are errors) and every test must be green.
- One local commit per task, conventional message with task and story IDs, e.g. `feat(catalog): barcodes and lookup (T-2.3, US-03-06)`. Do not push unless I ask.
- At the end of each phase: update the README status line, add a progress note to the execution plan, and give me a short summary.

Rules:
- At most ONE subagent at a time.
- Respect module boundaries (architecture tests), a permission policy on every endpoint, ar/en strings with nothing hard-coded, and RTL.
- If a task is blocked by something external, record it in docs/ASSUMPTIONS-AND-OPEN-DECISIONS.md and move to the next independent task.
- Before you stop (context or usage limit): commit only what is green and end with "Next task: T-x.y".

Stop when T-9.7 is done or only items blocked on me remain; then list them.
```
