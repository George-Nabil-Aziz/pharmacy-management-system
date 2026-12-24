# How to resume the implementation

Open a new Claude Code conversation in this folder and write `continue`. The state of the work is kept in Claude's project memory. If that memory is not available (another computer or another account), paste this prompt:

```
Continue implementing the Pharmacy Management System in this folder until R1 (the MVP) is complete. Report to me in Egyptian Arabic; keep code and documents in English.

Sources of truth:
- docs/superpowers/plans/2026-11-10-implementation-execution-plan.md: tasks and the progress table
- docs/IMPLEMENTATION-CONVENTIONS.md: how code is written (binding)
- docs/roadmap/DEFERRED-SCOPE.md: what must not be built now
- docs/ASSUMPTIONS-AND-OPEN-DECISIONS.md section 2: decisions already taken
- the specification, stories and test cases of each task; docs/roadmap/SDD-GAPS.md; docs/test-plans/MANUAL-CHECKS.md

Find where you are: run `git fetch` and `git branch -a`. Unfinished work is on the branches work/*. The body of the last commit of each one says what is untested and what comes next. Trust git more than any note.

Rules:
- Several agents may work at the same time, each in its own git worktree and branch. Three or four are enough for one computer.
- Review what an agent delivers before merging it, most carefully stock, money, permissions and patient data.
- Merge into main only when every check of scripts/dev/test-all.ps1 passes, then push main. The repository is public: look for secrets before each push.
- Every acceptance criterion of an MVP story needs a test that names it, a deferral decided by me, or a written manual check. `node scripts/docs/story-coverage.mjs --missing` lists what is open.
- Keep the documents up to date with each merge. If the code contradicts a clear requirement, correct the code and not the document.
- Ask me only about scope, legal matters, publishing and who may do what.
```
