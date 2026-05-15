# AGENTS.md

Read this file before making changes.

This repository uses AI-support files under `.ai/` to preserve architecture, standards, workflow skills, and current project context.

Do not edit files before reading the relevant context.

## Read First

Always read:

* `README.md`
* `.ai/context/architecture.md`
* `.ai/context/decisions.md`
* `.ai/context/progress.md`
* `.ai/context/HANDOFF.md`
* `.ai/standards/architecture-principles.md`
* `.ai/standards/coding-standards.md`
* `docs/PROJECT_GUIDE.md`
* `docs/AegisSync_Design.md`
* `docs/AegisSync_Requirements.md`
* `docs/AegisSync_ImplementationPlan.md`
* `docs/AegisSync_SystemArchitecture.md`

If the task touches WPF profile editing, folder-pair editing, plan-review grids, filtering, action approval/skipping, progress display, or report viewing, also read:

* `.ai/standards/ui-mechanics.md`

If the task touches services, jobs, endpoint communication, staging, ready markers, verification, finalization, or resumability, also read:

* `.ai/standards/service-and-job-design.md`

If a referenced `.ai/standards/*` file does not exist yet, use the corresponding project documentation under `docs/` and consider whether the missing standard should be created as part of documentation work.

## Skills

Use the skill files in `.ai/skills/` when the task matches:

* `.ai/skills/documentation-refresh.md` — update project documentation and context files.
* `.ai/skills/architecture-review.md` — assess architecture, layering, ownership, runtime topology, or design drift.
* `.ai/skills/code-review.md` — review changed code for bugs, regressions, edge cases, safety issues, and verification gaps.
* `.ai/skills/refactor-planning.md` — evaluate and plan a refactor before editing.
* `.ai/skills/handoff-generation.md` — prepare continuation context for a later session.

## Guardrails

* Preserve Clean/Layered Architecture, MVVM for the WPF UI, and SOLID design principles as hard requirements.
* Preserve the service topology: UI control surface, FIREBIRD master service, endpoint service on AEGIS.
* Preserve existing user-visible behavior unless the user explicitly asks to change it.
* Prefer simple, small classes with one clear reason to change.
* Keep responsibilities explicit; do not let convenience code blur layer boundaries.
* Do not add abstractions for ceremony. Add them only when they clarify ownership, isolate dependencies, or remove real duplication.
* Prefer composition over inheritance.
* Keep comments selective and useful; explain non-obvious intent, framework pitfalls, safety invariants, and boundaries rather than obvious code.
* Prefer inspectable artifacts: JSON, JSON Lines, Markdown, and HTML.
* Use streaming file operations. Never load large file contents into memory.
* Use cancellation tokens for long-running scan, hash, copy, verification, finalization, and service operations.

## Layer Rules

* Domain depends on nothing.
* Application depends only on Domain.
* Infrastructure and Presentation may depend on Application and Domain.
* CLI, service host, and WPF executable are composition/execution hosts and may reference Application, Infrastructure, and Domain.
* Do not put file-system, JSON, WPF, Windows-service, SMB, or OS dependencies in Domain.
* Do not put concrete Infrastructure implementation details in Application.
* Do not move WPF/UI types into Domain or Application.
* Do not put sync-policy decisions in Infrastructure.
* Do not put transfer, hashing, verification, finalization, persistence, or sync-decision logic in `MainWindow.xaml.cs`.
* Keep WPF code-behind limited to WPF-only view mechanics.
* Keep endpoint services narrowly scoped. They verify, finalize, enforce allowlists, and write results; they do not decide sync policy independently.

## Critical Runtime Invariants

* The UI controls and observes jobs; it does not perform long-running transfers.
* The FIREBIRD master service owns approved job execution and durable job state.
* The AEGIS endpoint service verifies staged payloads locally and finalizes them into destination paths.
* The endpoint service must not support arbitrary remote command execution.
* Endpoint jobs must be constrained by configured path allowlists.
* Sync plans are first-class artifacts and must be generated/reviewed before execution.
* Stage order is preflight, compare, plan review, sync execution, endpoint verification, report.
* Copy completion alone is not proof of success; checksum verification is required for proof.
* Default verification is checksum verification of modified/new files.
* Deep verification hashes all files and is intentionally slower.
* Fast compare means file size plus modified timestamp. Do not add filesize-only compare.
* A staged payload without a ready marker is not trusted.
* A ready marker must not be written until the payload copy is complete and closed.
* Receiver-side finalization must not occur unless destination-local hash verification succeeds.
* Staging for large payloads should be on the same volume as the final destination.
* Do not rely solely on `.part` suffixes because real files may use `.part` extensions.
* In one-way sync, the authoritative side must not be modified.
* Deletion is never default behavior.
* Two-way sync requires stored baseline state.
* Interrupted jobs may resume; interrupted individual file transfers may be redone from the beginning.

## Workflow

* Inspect current files before editing.
* Keep changes scoped.
* Prefer existing patterns over new abstractions.
* Before adding or moving code, identify which layer owns the responsibility.
* Before editing service/job logic, identify whether the responsibility belongs to the master service, endpoint service, Application workflow, or Infrastructure implementation.
* After changing code, check for design drift: dependency direction, class responsibility, MVVM boundaries, service boundaries, and sync-policy ownership.
* Use `rg` for searching.
* Do not modify generated build output.
* Do not change C# source code during documentation-only tasks unless explicitly asked.
* Run `dotnet build AegisSync.slnx` after meaningful code changes.
* Run relevant tests after meaningful code changes.
* Documentation-only changes do not require a build unless source files or project files were changed.

If the app or service is running and locks output DLLs, either stop the relevant process or build to a temporary output directory, for example:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\
```

## Service and Job Safety Checklist

Before accepting changes that touch transfer, staging, endpoint jobs, verification, finalization, or resume behavior, check:

* Are ready markers written only after payload copy completion?
* Can the endpoint accidentally process an incomplete payload?
* Are paths checked against allowlists before local endpoint operations?
* Is finalization blocked when checksum verification fails?
* Are failed payloads moved or recorded in a structured failed area?
* Can a service restart recover current job/action state?
* Are completed/failed result artifacts durable and inspectable?
* Is cleanup conservative and reportable?
* Are cancellation and interruption states explicit?
* Are per-file errors recorded without unnecessarily aborting the whole job?

## Output Expectations

When completing work, summarize:

* what changed
* why it changed
* verification performed or skipped
* risks or follow-up work, if any
