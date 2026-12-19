# Project Guidance: AegisSync Plan Runner

## Applicability

Apply this companion when the repository has `AegisSync.slnx` at its root or contains `docs/AegisSync-Design.md`.

## Automated engineering acceptance

Follow [the mandatory acceptance rules](../../../standards/automated-review.md). Run preflight before each stage. The implementing agent owns corrections and verification. Only unresolved material design decisions go to the owner.

### Choose the verification scope before running the gate

1. Inspect the proposed paths and active stage. For a commit, check `git diff --cached --name-status` against the intended fix. Check [test selection](../../../../tools/architecture/Verification.ps1) and [review triggers](../../../../tools/architecture/Invoke-Gate.ps1) separately. Preflight alone does not establish which tests will run.
2. Exercise the changed behavior and its readers first. Build the solution once for the current configuration. Use `--no-build` only for the same configuration while inputs and compiled outputs are unchanged. Repeat interactive WPF checks when the exercised UI, dependencies relevant to the scenario or required acceptance evidence change. Keep the desktop free for that run.
3. Use a single acceptance entry point per proposal. For an authorized stage commit, the hook performs acceptance. Otherwise use the prescribed working-tree check. Verify the actual selection and review scope in the evidence directory. Keep corrections, unrelated tooling changes and the final plan move in their owning proposals.
4. If final review rejects a fix, restore the active plan location and solution references, reopen the owning stage and record the regression there. Keep the closure move out of the index. Preserve other edits and the original rejection. After independent acceptance, prepare the closure proposal again and verify the exact final tree.

For the [18 December remediation workflow](../../../standards/automated-review.md#whole-solution-remediation), the completed-plan path itself requests whole-solution review. Focused Service selection applies to one active stage from 2 through 13 with a valid regression list. The seven other suites still run. A shared Service host change requires full tests first. The gate can reuse that coverage only on verified same-stage retries with the same parent and unchanged host. Compare `selection.json` with `discovered.txt` and `required.txt`. Check `review-scope.txt` separately. Report selected and discovered counts, the reason for full coverage and the source of any reused host evidence. Match the new `accepted.txt` to the actual Git parent and tree before advancing.

Let the gate classify test changes. Ordinary test additions still run deterministic checks and may qualify to skip independent review. Edits to existing tests need a focused check for lost coverage. Changes to shared infrastructure or enforcement require the applicable broader review.

For other plans, check the installed rules before promising focused acceptance. Use targeted development checks even when the gate requires full coverage. Preserve mandatory fallbacks, final review and CI. Never relabel a stage, edit evidence or bypass the hook to obtain a smaller run.

## Read Routing

When running AegisSync plans, consider:

- `README.md`
- the selected plan
- `.agents/context/architecture.md`, `.agents/context/decisions.md`, `.agents/context/progress.md`, and `.agents/context/HANDOFF.md` when present
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`
- `.agents/standards/persistence-and-artifacts.md`
- `.agents/standards/service-and-job-design.md` for services, workers, schedulers, queues, jobs, endpoints, endpoint-work artifacts, staging, verification, finalization, retry, resume, shutdown, or progress
- `.agents/standards/ui-design-standards.md` and `.agents/standards/ui-mechanics.md` for WPF, commands, state, ViewModels, progress display, or UI behavior
- `docs/AegisSync-SafetyRequirements.md` and `docs/AegisSync-SystemArchitecture.md` when trust, authorization, endpoint communication, restricted paths, or runtime boundaries are involved
- relevant formal docs listed by the plan

## Plan Location and Moves

Find active plans under `.agents/implementation-plans/active/`. File completed plans under
`.agents/implementation-plans/completed/` and replaced plans under `.agents/implementation-plans/superseded/`.

When moving an AegisSync plan between `active/`, `completed/`, and `superseded/`, update `AegisSync.slnx` so the matching `<File Path="...">` entry appears under the proper Visual Studio solution folder.

Verify the old folder no longer contains the file, the new folder contains it, `AegisSync.slnx` reflects the move, and `git status --short --untracked-files=all` shows the intended path change.
