# Project Guidance: AegisSync Refactor Planning

## Applicability

Apply this companion when the repository has `AegisSync.slnx` at its root or contains `docs/AegisSync-Design.md`.

## Automated engineering acceptance

Characterize existing behavior. Name responsibility transfers, their consumers, the before and after evidence and rollback point.
Follow [the mandatory acceptance rules](../../../standards/automated-review.md). The implementing agent owns
corrections and re-verification. Only unresolved material design decisions go to the owner.

## Read Routing

For AegisSync refactor planning, consider:

- `README.md`
- `docs/PROJECT-GUIDE.md`
- relevant architecture, design, requirements, business-rule, safety-rule, quality-rule, UI, CLI, and implementation-plan documents under `docs/`
- relevant numbered rule catalogs under `docs/`
- `.agents/context/architecture.md`, `.agents/context/decisions.md`, `.agents/context/progress.md`, and `.agents/context/HANDOFF.md` when present
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`
- `.agents/standards/persistence-and-artifacts.md` for artifacts or durable files
- `.agents/standards/service-and-job-design.md` for services, workers, jobs, schedulers, endpoints, endpoint-work artifacts, staging, verification, finalization, retry, resume, or background processing
- `.agents/standards/ui-design-standards.md` and `.agents/standards/ui-mechanics.md` for Presentation, WPF, commands, state, ViewModels, or UI behavior
- `docs/AegisSync-SafetyRequirements.md` and `docs/AegisSync-SystemArchitecture.md` when trust, endpoint communication, restricted paths, runtime topology, or boundaries are involved

## Plan Location And Bookkeeping

Create or update active refactor plans under `.agents/implementation-plans/active/` using
`.agents/implementation-plans/template.md`. The sibling `completed/` and `superseded/` folders are the archive locations.

When creating or moving implementation plans in AegisSync, update `AegisSync.slnx` so Visual Studio shows the plan in the proper `.agents/implementation-plans/active/`, `completed/`, or `superseded/` solution folder. Verify the matching `<File Path="...">` entry and use `git status --short --untracked-files=all` to confirm the plan path is intentional.
