# Project Guidance: AegisSync Plan Runner

## Applicability

Apply this companion when the repository has `AegisSync.slnx` at its root or contains `docs/AegisSync-Design.md`.

## Automated engineering acceptance

Preflight every implementation stage. Run the acceptance command after the stage, resolve blockers and repeat after fixes. Record the current scope and disposition before advancing.
Follow [the mandatory acceptance rules](../../../standards/automated-review.md). The implementing agent owns
corrections and re-verification. Only unresolved material design decisions go to the owner.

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
