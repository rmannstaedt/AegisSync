# AegisSync Project Guide

## Purpose

AegisSync is a Windows-based .NET 10 verified file synchronization system. It uses Clean/Layered Architecture, SOLID design principles,
MVVM for WPF, and service-based backend execution.

AegisSync is not merely a file copy utility. It creates visible, reviewable, resumable, and verifiable synchronization jobs.
The central workflow is:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Keep the design simple, explicit, and resistant to drift. Classes should have clear responsibilities, dependencies should point inward,
long-running operations should live in services rather than the UI, and file-system mechanics should not become domain logic.

## Documentation map

- `README.md`: short repository overview, structure, setup, and build/test commands.
- `AGENTS.md`: concise entry point for coding agents.
- `CLAUDE.md`: Claude Code entry point.
- `docs/Claude-Code-Operating-Reference.md`: extended Claude Code operating reference.
- `docs/PROJECT-GUIDE.md`: human-facing architecture and workflow guide.
- `docs/AegisSync-Design.md`: product and design model.
- `docs/AegisSync-Requirements.md`: functional, GUI, CLI, service, data, safety, and non-functional requirements.
- `docs/AegisSync-ImplementationPlan.md`: staged implementation plan.
- `docs/AegisSync-SystemArchitecture.md`: runtime topology, services, communication paths, transfer lifecycle, and resumability.
- `docs/AegisSync-CliReference.md`: user-facing reference for the current `aegissync` CLI commands, artifacts, and file formats.
- `docs/AegisSync-NumberedRules-Index.md`: index of numbered rule catalogs.
- `docs/AegisSync-BusinessRules.md`: stable product and workflow rules.
- `docs/AegisSync-SafetyRequirements.md`: safety requirements.
- `docs/AegisSync-QualityRequirements.md`: quality requirements.
- `docs/AegisSync-UIBehaviour.md`: stable UI behaviour rules.
- `.ai/context/*`: current architecture, decisions, progress, and handoff context for AI-assisted work.
- `.ai/standards/*`: project standards for architecture, coding, services, persistence, safety, and UI mechanics.
- `.ai/skills/*`: task-specific workflows for documentation, review, refactoring, architecture review, and handoff generation.

## Runtime topology

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - master role

AEGIS
  AegisSync Service - endpoint role
```

- **UI**: control surface for profiles, folder pairs, compare runs, plan review, job approval, progress, and reports.
- **FIREBIRD master service**: durable approved jobs, file transfer, source hash during transfer where practical, coordination, resume, logs, and status.
- **AEGIS endpoint service**: allowlist enforcement, local hashing, staged payload verification, receiver-side finalization, failed payload handling, and endpoint results.

The UI controls and observes jobs. It must not perform long-running transfer, hashing, verification, endpoint finalization, durable job execution, or resume logic.

## Projects

Suggested projects:

- `AegisSync.Domain`: domain entities, value objects, enums, and state models only.
- `AegisSync.Application`: use-case services, orchestration, abstractions, validation, plan generation, workflow coordination, and application DTOs.
- `AegisSync.Infrastructure`: file-system scanning/copying, hashing, JSON/JSONL persistence, report writing, service/job-folder implementations, OS abstractions, and external implementation details.
- `AegisSync.Service`: Windows service host for master and endpoint roles; also runnable as a console host during development.
- `AegisSync.Cli`: command-line access for development, diagnostics, automation, and isolated engine workflows.
- `AegisSync.Presentation`: WPF view models, commands, UI state, profile editing, plan review, progress display, and UI abstractions. Targets `net10.0` with no WPF dependency.
- `AegisSync.Presentation.Wpf`: WPF executable and composition root. Targets `net10.0-windows`.
- `AegisSync.Domain.Tests`, `AegisSync.Application.Tests`, `AegisSync.Infrastructure.Tests`: xUnit test projects, one per implemented production layer. Additional service- and presentation-layer test projects are added as those layers come online.

The exact project names may change, but the layer boundaries and ownership rules should remain stable.

## Dependency direction

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

Application defines abstractions. Infrastructure implements them. Composition roots wire concrete implementations.
Presentation view models should depend on Application services and abstractions, not directly on concrete Infrastructure implementations.

## Core concepts

- **Sync Profile**: saved configuration containing one or more folder pairs and related settings.
- **Folder Pair**: 1-to-1 mapping between a left-side root and a right-side root. The internal model uses `Left` and `Right`; UI labels may show source/destination for one-way workflows.
- **Endpoint**: machine or local execution context responsible for accessing and optionally hashing one side of a folder pair.
- **Manifest**: durable file-state record, preferably written progressively as JSON Lines.
- **Sync Plan**: first-class artifact containing proposed file actions; it must be reviewed before execution.
- **Job**: durable execution instance based on an approved plan; jobs may span hours or days and must be resumable at job level.
- **Action**: per-file operation in a plan/job. Individual file transfers do not need partial resume initially.
- **Ready Marker**: small JSON file written after a staged payload has been fully transferred and closed.
- **Report**: human-readable and machine-readable record of what was compared, planned, executed, verified, skipped, failed, and mismatched.

## Synchronization modes

The model should support:

- Verify only.
- One-way left to right.
- One-way right to left.
- Two-way.

Initial implementation should focus on verify-only and one-way left-to-right.
Two-way sync is a later feature and requires stored baseline state from a previous successful sync or initialization run.

## Compare and verification modes

Compare modes:

- Fast compare: relative path + file size + modified timestamp.
- Checksum compare: relative path + file size + content checksum.

There is no filesize-only compare mode.

Verification modes:

- Verify modified/new files only; this is the default.
- Deep verify all files.
- No verification, optional and non-default.

Copy completion alone is not proof of success.

## Transfer and staging rules

- The FIREBIRD master service performs approved transfers.
- Payloads should be staged on the same destination volume as the final destination file.
- FIREBIRD should not require direct write access to final AEGIS backup folders when receiver-side finalization is available.
- Staged payloads use AegisSync-specific names and suffixes, not final user filenames.
- Do not rely on `.part` as the only state indicator; prefer `.aegissync-part` and JSON ready markers.
- Endpoint services process ready markers only after payload copy has completed and the marker has been atomically written/renamed into place.
- Receiver-side finalization occurs only after destination-local hash verification succeeds.
- Same-volume moves/renames are cheap but can still fail; record finalization failures explicitly.

## Job-level resumability

Services must persist enough state to resume safely:

- Jobs are resumable.
- Interrupted individual file transfers may be redone from the beginning.
- Completed and verified actions should not be repeated unnecessarily.
- Copied but unverified staged payloads must be verified or abandoned according to clear rules.
- A staged payload without a ready marker is not trusted.
- Completed/failed endpoint result files must survive service restarts.

## Coding conventions

- Target .NET 10 unless a project-specific reason says otherwise.
- Use `net10.0` for non-Windows libraries and console projects where possible.
- Use `net10.0-windows` for WPF and Windows-specific projects where required.
- Keep nullable enabled.
- Keep Domain persistence-agnostic and free of OS, filesystem, service, JSON, or WPF dependencies.
- Keep Application independent from concrete Infrastructure and Presentation.
- Put Application-owned abstractions around filesystem, hashing, time, logging, endpoint jobs, and reporting when use cases need them.
- Put concrete filesystem, hashing, JSON/JSONL, report, and service-hosting implementations in Infrastructure or host projects.
- Prefer small, bounded classes with one clear reason to change.
- Prefer composition over inheritance.
- Add abstractions only when they clarify ownership, isolate dependencies, or remove real duplication.
- Use streaming APIs for file hashing/copying; never load large files into memory.
- Use cancellation tokens in long-running scan, copy, hash, verification, finalization, and service operations.
- Keep comments selective and useful.

## Design drift checks

Before accepting a change, check:

- Does each changed class still have one clear reason to change?
- Did any dependency start pointing outward across the intended boundary?
- Did WPF code-behind gain transfer, hashing, verification, persistence, or sync-decision logic?
- Did the UI or Presentation layer gain long-running execution responsibility?
- Did Domain gain file-system, JSON, service, WPF, OS, SMB, or transport concerns?
- Did Application gain concrete filesystem/UI/Windows-service implementation details?
- Did Infrastructure start making business/sync-policy decisions?
- Did the endpoint service gain arbitrary command execution capability?
- Did a new abstraction simplify the code, or only make it more indirect?

## Build commands

```powershell
dotnet build AegisSync.slnx
dotnet test AegisSync.slnx
```

If the final project layout differs, adjust commands accordingly.

## Testing strategy

Automated tests should focus first on non-UI logic:

- Path normalization.
- Folder pair validation.
- Manifest writing/reading.
- Fast compare and checksum compare.
- Plan generation and safe plan editing.
- Source-changed-during-read detection.
- Streaming hash calculation.
- Staged copy naming.
- Ready marker handling.
- Endpoint allowlist enforcement.
- Receiver-side verification/finalization.
- Failed payload handling.
- Job state persistence and resume.
- Report summary generation.
- Two-way baseline conflict detection when implemented.

Use temporary-directory integration tests for filesystem behavior. Keep large-file tests optional and outside the default fast test suite.

## Dangerous areas

- Do not let the WPF UI perform long-running transfers or hashing.
- Do not put sync-policy decisions in Infrastructure.
- Do not put file-system implementation details in Domain.
- Do not allow endpoint services to execute arbitrary commands.
- Do not bypass path allowlists on endpoint jobs.
- Do not delete files by default.
- Do not treat copy completion as verification success.
- Do not process staged payloads without ready markers.
- Do not rely solely on `.part` as a state suffix.
- Do not stage large payloads on a different volume from the final destination unless explicitly intended.
- Do not update two-way baseline state for files that were not successfully verified.
- Be careful changing artifact formats once real jobs have been produced.
