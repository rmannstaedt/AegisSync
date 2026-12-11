# Project Guidance: AegisSync Code Review

## Applicability

Apply this file only when the current repository is AegisSync, such as when `AegisSync.slnx`, `docs/AegisSync-Design.md`, or AegisSync-specific AGENTS guidance is present.

If the repository is not AegisSync, ignore this file and use the generic code-review workflow.

## Read Routing

For code reviews, start with:

- `AGENTS.md`
- `README.md`
- relevant project docs under `docs/`
- `.agents/standards/coding-standards.md`
- `.agents/standards/architecture-principles.md` when ownership or boundaries matter
- `.agents/standards/persistence-and-artifacts.md` when durable files, JSON/JSONL, reports, manifests, or artifacts are involved
- `.agents/standards/service-and-job-design.md` when services, workers, queues, schedulers, jobs, endpoints, retry, resume, shutdown, staging, or progress are involved
- `.agents/standards/ui-design-standards.md` and `.agents/standards/ui-mechanics.md` when UI, WPF, commands, binding, selection, accessibility, or ViewModels are involved
- `docs/AegisSync-SafetyRequirements.md` and `docs/AegisSync-SystemArchitecture.md` when trust, paths, IPC, endpoint authorization, restricted paths, external processes, installers, or privacy are involved

## AegisSync Review Priorities

Prioritize false success, data loss, unsafe destructive actions, trust-boundary failures, checksum-proof weakening, incomplete-payload processing, finalization-before-verification, stale durable state, endpoint replay/recovery drift, and UI state that misrepresents backend/service state.

Check that plans, manifests, per-action outcomes, logs, and reports agree about what happened. Trace each affected safety rule to the code that enforces it.

After meaningful code changes, the normal repo-level build check is `dotnet build AegisSync.slnx -nodeReuse:false`, with relevant tests added or run according to the changed area.
