# Project Guidance: AegisSync Plan Runner

## Applicability

Apply this file only when the current repository is AegisSync, such as when `AegisSync.slnx`, `docs/AegisSync-Design.md`, or AegisSync-specific AGENTS guidance is present.

If the repository is not AegisSync, ignore this file and use the generic plan-runner workflow.

## Read Routing

When running AegisSync plans, consider:

- `AGENTS.md`
- `README.md`
- the selected plan under `.ai/implementation-plans/active/`
- `.ai/context/architecture.md`, `.ai/context/decisions.md`, `.ai/context/progress.md`, and `.ai/context/HANDOFF.md` when present
- `.ai/standards/architecture-principles.md`
- `.ai/standards/coding-standards.md`
- `.ai/standards/persistence-and-artifacts.md`
- `.ai/standards/service-and-job-design.md` for services, workers, schedulers, queues, jobs, endpoints, endpoint-work artifacts, staging, verification, finalization, retry, resume, shutdown, or progress
- `.ai/standards/ui-design-standards.md` and `.ai/standards/ui-mechanics.md` for WPF, commands, state, ViewModels, progress display, or UI behavior
- `docs/AegisSync-SafetyRequirements.md` and `docs/AegisSync-SystemArchitecture.md` when trust, authorization, endpoint communication, restricted paths, or runtime boundaries are involved
- relevant formal docs listed by the plan

## Plan Moves

When moving an AegisSync plan between `active/`, `completed/`, and `superseded/`, update `AegisSync.slnx` so the matching `<File Path="...">` entry appears under the proper Visual Studio solution folder.

Verify the old folder no longer contains the file, the new folder contains it, `AegisSync.slnx` reflects the move, and `git status --short --untracked-files=all` shows the intended path change.
