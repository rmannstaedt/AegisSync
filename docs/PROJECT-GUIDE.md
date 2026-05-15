# AegisSync Project Guide

## Architecture Overview

AegisSync is a Windows-based .NET 10 verified file synchronization system using Clean/Layered Architecture, SOLID design principles, MVVM for the WPF UI, and service-based backend execution.

AegisSync is not merely a file copy utility. Its purpose is to create visible, reviewable, resumable, and verifiable synchronization jobs. The central workflow is:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Keep the design simple, explicit, and resistant to drift. Classes should have clear responsibilities, dependencies should point inward, long-running operations should live in services rather than the UI, and file-system mechanics should not become domain logic.

The primary deployment topology is:

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - master role

AEGIS
  AegisSync Service - endpoint role
```

The UI is the control surface. It does not perform long-running transfers itself. The FIREBIRD master service owns durable job execution, file transfer, state persistence, resume, and coordination. The AEGIS endpoint service owns endpoint-local verification, staged payload finalization, allowlist enforcement, and result writing.

## Documentation Map

- `README.md`: short repository overview, structure, setup, and build/test commands.
- `AGENTS.md`: concise entry point for coding agents.
- `docs/PROJECT_GUIDE.md`: human-facing project guide.
- `docs/AegisSync_Design.md`: product and design model.
- `docs/AegisSync_Requirements.md`: functional, GUI, CLI, service, safety, and non-functional requirements.
- `docs/AegisSync_ImplementationPlan.md`: staged implementation plan.
- `docs/AegisSync_SystemArchitecture.md`: runtime topology, services, communication paths, transfer lifecycle, and resumability.
- `.ai/context/*`: current architecture, decisions, progress, and handoff context for AI-assisted work.
- `.ai/standards/*`: project standards for architecture, coding, services, persistence, safety, and UI mechanics.
- `.ai/skills/*`: task-specific workflows for documentation, review, refactoring, architecture review, and handoff generation.
- `.ai/prompts/onboarding.md`: onboarding prompt for future AI-assisted sessions.

For the current architecture decision summary, see `.ai/context/architecture.md`.

## Projects

Suggested solution structure:

- `AegisSync.Domain`: domain entities, value objects, enums, and state models only.
- `AegisSync.Application`: use-case services, orchestration, abstractions, validation, plan generation, workflow coordination, and application DTOs.
- `AegisSync.Infrastructure`: file-system scanning/copying, hashing, JSON/JSONL persistence, report writing, service/job-folder implementations, OS abstractions, and external implementation details.
- `AegisSync.Service`: Windows service host for master and endpoint roles. It may also run as a console host during development.
- `AegisSync.Cli`: command-line access for development, diagnostics, automation, and isolated engine workflows.
- `AegisSync.Presentation`: WPF view models, commands, UI state, profile editing, plan review, progress display, and UI abstractions.
- `AegisSync`: WPF executable and composition root. It wires dependencies and owns `App.xaml`, `MainWindow.xaml`, and code-behind for view-specific behavior.
- `AegisSync.Tests`: automated tests using xUnit and supporting assertion/test libraries.

The exact project names may be adjusted, but the layer boundaries and ownership rules should remain stable.

## Dependency Direction

- Domain depends on nothing else in the solution.
- Application depends on Domain.
- Infrastructure depends on Application and Domain.
- Presentation depends on Application and Domain.
- Service host depends on Application, Infrastructure, and Domain because it is a composition/execution host.
- CLI depends on Application, Infrastructure, and Domain because it is a composition/execution host.
- The WPF executable may reference all layers because it is the composition root.

Preferred conceptual dependency flow:

```text
WPF UI / CLI / Service Host
        -> Infrastructure
        -> Application
        -> Domain
```

Application defines abstractions. Infrastructure implements abstractions. Composition roots wire them together.

## Runtime Roles

### AegisSync UI

The UI owns user interaction:

- Profile creation, editing, saving, and loading.
- Folder pair configuration.
- Compare initiation.
- Plan review and safe plan editing.
- Job approval.
- Pause, resume, cancel, and retry commands.
- Progress/status display.
- Report opening and history browsing.

The UI must not own long-running transfer, hashing, verification, finalization, durable job state, or resume behavior.

### FIREBIRD Master Service

The master service owns execution:

- Durable approved jobs.
- Job-level resume.
- File transfers initiated from FIREBIRD.
- Source hash calculation during transfer where practical.
- Remote endpoint coordination.
- Submission of ready markers and endpoint jobs.
- Reading endpoint result artifacts.
- Execution logs and report data aggregation.

The master service is the only component that should execute approved sync jobs. The UI controls and observes it.

### AEGIS Endpoint Service

The endpoint service owns local endpoint work:

- Path allowlist enforcement.
- Endpoint-local hashing.
- Staged payload verification.
- Receiver-side finalization into destination paths.
- Failed staged payload handling.
- Quarantine/final replacement where approved.
- Writing completed/failed result artifacts.

The endpoint service must not execute arbitrary commands or make independent sync-policy decisions.

## Core Concepts

### Sync Profile

A saved configuration containing one or more folder pairs and relevant settings.

### Folder Pair

A 1-to-1 mapping between a left-side root and a right-side root. The internal model should use `Left` and `Right` terminology even when the UI displays source/destination labels for one-way sync.

### Endpoint

A machine or local execution context responsible for accessing and optionally hashing one side of a folder pair.

### Manifest

A durable record of scanned file state. It should be written progressively, preferably as JSON Lines, so partial results survive interruptions.

### Sync Plan

A first-class artifact containing proposed file actions. AegisSync must generate and review a plan before executing file operations.

### Job

A durable execution instance based on an approved plan. Jobs may span hours or days and must be resumable at job level.

### Action

A per-file operation in a plan/job. Individual file transfers do not need partial resume in early versions; interrupted file transfers may be redone from the beginning.

### Ready Marker

A small JSON file written after a staged payload has been fully transferred and closed. Endpoint services process ready markers, not raw in-progress payload files.

### Report

A human-readable and machine-readable record of what was compared, planned, executed, verified, skipped, failed, and mismatched.

## Synchronization Modes

AegisSync supports these modes in the model:

- Verify only.
- One-way left to right.
- One-way right to left.
- Two-way.

Initial implementation should focus on:

- Verify only.
- One-way left to right.

Two-way sync is a later-stage feature and requires stored baseline state from a previous successful sync or initialization run.

## Compare and Verification Modes

### Compare Modes

Supported compare modes:

- Fast compare: relative path + file size + modified timestamp.
- Checksum compare: relative path + file size + content checksum.

Do not add a filesize-only compare mode.

### Verification Modes

Supported verification modes:

- Verify modified/new files only. This is the default.
- Deep verify all files.
- No verification, optional and non-default.

Post-sync verification should prove content success. Copy completion alone is not enough.

## Transfer and Staging Rules

- The FIREBIRD master service performs the actual transfer under UI-approved jobs.
- Payload files should be staged on the same destination volume as the final destination file.
- FIREBIRD should not require direct write access to final AEGIS backup folders when receiver-side finalization is available.
- Staged payloads must use AegisSync-specific names and suffixes, not final user filenames.
- Do not rely on `.part` as the only state indicator because real user files may have `.part` extensions.
- Prefer suffixes such as `.aegissync-part` and JSON ready markers.
- Endpoint services should process ready markers only after the payload copy has completed and the marker has been atomically written/renamed into place.
- Receiver-side finalization should occur only after destination-local hash verification succeeds.
- Same-volume moves/renames are cheap but can still fail. Record finalization failures explicitly.

## Job-Level Resumability

AegisSync jobs may run for hours or days. Services must persist enough state to resume safely.

Rules:

- Jobs are resumable.
- Individual interrupted file transfers may be redone from the beginning.
- Completed and verified actions should not be repeated unnecessarily.
- Copied but unverified staged payloads must be verified or abandoned according to clear rules.
- A ready marker is the declaration that a staged payload is complete and may be processed.
- A staged payload without a ready marker is not trusted.
- Completed/failed endpoint result files must survive service restarts.

## Coding Conventions

- Target .NET 10 unless a project-specific reason says otherwise.
- Use `net10.0` for non-Windows class libraries and console projects where possible.
- Use `net10.0-windows` for WPF and Windows-service-specific projects where required.
- Keep Domain persistence-agnostic. Do not add file-system, JSON, service, WPF, or OS dependencies to Domain entities.
- Keep Application independent from Infrastructure and Presentation.
- Put file-system, hashing, service, report, JSON/JSONL, and OS abstractions in Application when they are needed by use cases.
- Put concrete file-system, hashing, service-hosting, JSON/JSONL, and report implementations in Infrastructure or host projects.
- Put WPF-specific types and view behavior in Presentation or the WPF executable.
- Prefer small, bounded classes with one clear reason to change.
- Prefer composition over inheritance unless shared behavior is concrete and narrow.
- Keep interfaces narrow and use-case focused.
- Add abstractions only when they clarify ownership, isolate dependencies, or remove real duplication.
- Before adding or moving code, identify which layer owns the responsibility.
- Use streaming APIs for file hashing/copying. Do not load large files into memory.
- Use cancellation tokens in long-running scan, copy, hash, verification, and service operations.
- Keep comments selective and useful. Explain invariants, safety decisions, framework pitfalls, and non-obvious intent.

## Design Drift Checks

Before accepting a change, check:

- Does each changed class still have one clear reason to change?
- Did any dependency start pointing outward across the intended layer boundary?
- Did WPF code-behind gain transfer, hashing, verification, persistence, or sync-decision logic?
- Did the UI or Presentation layer gain long-running execution responsibility?
- Did Domain gain file-system, JSON, service, WPF, or OS concerns?
- Did Application gain concrete filesystem/UI/Windows-service implementation details?
- Did Infrastructure start making business/sync-policy decisions instead of implementing abstractions?
- Did the endpoint service gain arbitrary command execution capability?
- Did a new abstraction make the code simpler, or only more indirect?

## Important Invariants

- The UI is a control surface, not the long-running execution engine.
- The FIREBIRD master service owns approved job execution and durable job state.
- The AEGIS endpoint service verifies and finalizes staged payloads locally.
- Sync plans are first-class artifacts and must exist before execution.
- The authoritative side in one-way sync must not be modified.
- Deletion is never default behavior.
- Two-way sync requires baseline state.
- A staged payload without a ready marker is not trusted.
- A ready marker must not be written until the payload copy has completed and the source-side hash is known.
- Receiver-side finalization must not occur unless hash verification succeeds.
- Checksums prove success; copy completion alone does not.
- Fast compare is file size plus modified timestamp; filesize-only compare is not supported.
- Default verification is checksum verification of modified/new files.
- Deep verification hashes all files and is intentionally slower.
- Agent/endpoint jobs must be constrained by path allowlists.
- The endpoint service must not support arbitrary remote command execution.
- Logs, manifests, plans, job state, and reports should be inspectable.

## Subsystem Summaries

### Domain

Contains core models and value objects such as:

- `SyncProfile`
- `FolderPair`
- `EndpointDefinition`
- `RelativeFilePath`
- `FileSnapshot`
- `ManifestRecord`
- `SyncPlan`
- `SyncAction`
- `SyncJob`
- `SyncRun`
- `VerificationResult`
- `Conflict`
- `SyncMode`
- `CompareMode`
- `VerificationMode`
- `DeletePolicy`
- `ConflictPolicy`
- `ActionState`

Domain should express concepts and invariants, not implementation mechanics.

### Application

Contains use cases and orchestration:

- `PreflightService`
- `ScanService`
- `CompareService`
- `PlanBuilder`
- `PlanReviewService`
- `JobService`
- `PlanExecutor`
- `TransferCoordinator`
- `VerificationService`
- `ReportService`
- `BaselineService`, when two-way sync is implemented.

Application owns synchronization decisions and workflow rules. It defines interfaces for external concerns.

### Infrastructure

Contains concrete implementations:

- Physical file-system scanner.
- Streaming file copier.
- SHA-256/BLAKE3 hash services.
- JSON profile store.
- JSONL manifest store.
- Sync plan/job state stores.
- File-based endpoint job store.
- Ready marker writer/reader.
- HTML/Markdown/JSON report writers.
- Clock, filesystem, path, and OS abstractions.

Infrastructure should not decide sync policy. It implements the policies chosen by Application.

### Service Host

Contains Windows service hosting and development console hosting for service roles:

- Master role.
- Endpoint role.

The service host owns process lifetime and composition for service execution. The implementation should make it easy to run as a console process during development.

### Presentation

Contains MVVM view models and UI-facing models:

- Profile list/editor.
- Folder pair editor.
- Compare/plan review workflow.
- Action list filtering and safe action editing.
- Job status/progress display.
- Report history/open-report commands.

Presentation should not perform file transfer, hashing, endpoint finalization, or durable service execution.

### WPF Executable

Contains:

- `App.xaml.cs`: dependency injection, configuration, startup wiring.
- `MainWindow.xaml`: WPF view.
- `MainWindow.xaml.cs`: WPF-only view mechanics.
- Service client implementation for local UI-to-master-service communication, if kept in the executable.

Code-behind is acceptable for WPF-only mechanics. It should not contain synchronization logic.

### CLI

Contains command-line entry points for development, diagnostics, and automation:

- Scan/hash tree.
- Compare manifests.
- Generate plan.
- Execute plan in development mode.
- Run service host in console mode.
- Submit endpoint jobs.
- Inspect job state.

CLI should reuse Application and Infrastructure services. It should not duplicate workflow logic.

## Current User-Facing Workflow

The intended staged workflow is:

1. User selects or creates a sync profile.
2. User configures one or more folder pairs.
3. User runs preflight and compare.
4. AegisSync creates a proposed sync plan.
5. User reviews, filters, approves, skips, or adjusts actions.
6. User starts the approved job.
7. FIREBIRD master service executes the job and transfers payloads to staging.
8. Endpoint services verify and finalize staged payloads.
9. AegisSync reports success, skips, errors, failures, and checksum mismatches.
10. User can retry or generate a repair plan for failed/mismatched files.

## Build Commands

Build full solution:

```powershell
dotnet build AegisSync.slnx
```

If the solution uses `.sln` instead of `.slnx`:

```powershell
dotnet build AegisSync.sln
```

Build WPF executable:

```powershell
dotnet build AegisSync.csproj
```

Build service host:

```powershell
dotnet build AegisSync.Service\AegisSync.Service.csproj
```

Run all tests:

```powershell
dotnet test AegisSync.slnx
```

Run service in development console mode, example:

```powershell
dotnet run --project AegisSync.Service\AegisSync.Service.csproj -- --console --role master
```

Run endpoint service in development console mode, example:

```powershell
dotnet run --project AegisSync.Service\AegisSync.Service.csproj -- --console --role endpoint
```

Example CLI commands may eventually include:

```powershell
dotnet run --project AegisSync.Cli\AegisSync.Cli.csproj -- scan-tree --root "D:\VideoProjects" --out "manifest.jsonl"
dotnet run --project AegisSync.Cli\AegisSync.Cli.csproj -- compare --left "left.jsonl" --right "right.jsonl" --mode fast
dotnet run --project AegisSync.Cli\AegisSync.Cli.csproj -- plan --profile "profile.json" --out "plan.json"
```

Adjust commands if the final project layout differs.

## Naming Rules

- Project names use `AegisSync.LayerName`.
- Application abstractions use interface names such as `IFileSystemScanner`, `IHashService`, `IManifestStore`, `ISyncPlanStore`, `IEndpointJobClient`, and `IReportWriter`.
- WPF view models end in `ViewModel`.
- Application DTOs end in `Dto` or `Model` depending on role; be consistent within the codebase.
- Long-running service orchestration types should use explicit names such as `MasterJobRunner`, `EndpointJobProcessor`, or `TransferCoordinator`.
- Use `Left`/`Right` in the internal model. Use `Source`/`Destination` only where direction is explicit.
- Use `RunId`, `JobId`, and `ActionId` consistently.
- Keep profile IDs, folder pair IDs, action IDs, and artifact names stable because they connect manifests, plans, jobs, results, and reports.

## Dangerous Areas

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
- Do not modify generated build output.
- Be careful with cleanup of staging/failed/abandoned files. Cleanup must be conservative and reportable.
- Be careful changing artifact formats once real jobs have been produced.

## Dependency Explanations

- Hashing, JSON, filesystem, and service-hosting packages belong in Infrastructure or service/host projects, not Domain.
- WPF packages belong in Presentation and the WPF executable.
- Windows-service-specific hosting belongs in the service host project.
- Application may define abstractions for filesystem, hashing, time, logging, endpoint jobs, and reporting.
- Infrastructure implements those abstractions.
- Composition roots wire concrete implementations to Application use cases.

## Testing Strategy

Automated tests should focus first on non-UI logic.

Recommended test stack:

- xUnit.
- FluentAssertions.
- Temporary-directory integration tests for filesystem behavior.
- Optional WPF/UI automation later, after the engine is stable.

Important test areas:

- Path normalization.
- Folder pair validation.
- Manifest writing/reading.
- Fast compare behavior.
- Checksum compare behavior.
- Plan generation.
- Safe plan editing rules.
- Source-changed-during-read detection.
- Streaming hash calculation.
- Staged copy naming.
- Ready marker handling.
- Endpoint allowlist enforcement.
- Receiver-side verification/finalization.
- Failed payload handling.
- Job state persistence and resume.
- Report summary generation.
- Two-way baseline conflict detection, when implemented.

Large-file tests should be optional and not part of the default fast test suite.

Run all tests:

```powershell
dotnet test AegisSync.slnx
```

Known intentional early limits:

- Partial file transfer resume is not required initially; interrupted individual files may be redone from the beginning.
- Two-way sync is delayed until baseline state exists.
- Deletion is disabled or explicit only.
- Deep verification may be slow by design.
