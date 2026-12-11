# Project Guidance: AegisSync Plan Runner

## Applicability

Apply this file only when the current repository is AegisSync, such as when `AegisSync.slnx`, `docs/AegisSync-Design.md`, or AegisSync-specific AGENTS guidance is present.

If the repository is not AegisSync, ignore this file and use the generic plan-runner workflow.

## Read Routing

When running AegisSync plans, consider:

- `AGENTS.md`
- `README.md`
- the selected plan under `.agents/implementation-plans/active/`
- `.agents/context/architecture.md`, `.agents/context/decisions.md`, `.agents/context/progress.md`, and `.agents/context/HANDOFF.md` when present
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`
- `.agents/standards/persistence-and-artifacts.md`
- `.agents/standards/service-and-job-design.md` for services, workers, schedulers, queues, jobs, endpoints, endpoint-work artifacts, staging, verification, finalization, retry, resume, shutdown, or progress
- `.agents/standards/ui-design-standards.md` and `.agents/standards/ui-mechanics.md` for WPF, commands, state, ViewModels, progress display, or UI behavior
- `docs/AegisSync-SafetyRequirements.md` and `docs/AegisSync-SystemArchitecture.md` when trust, authorization, endpoint communication, restricted paths, or runtime boundaries are involved
- relevant formal docs listed by the plan

## Plan Moves

When moving an AegisSync plan between `active/`, `completed/`, and `superseded/`, update `AegisSync.slnx` so the matching `<File Path="...">` entry appears under the proper Visual Studio solution folder.

Verify the old folder no longer contains the file, the new folder contains it, `AegisSync.slnx` reflects the move, and `git status --short --untracked-files=all` shows the intended path change.
