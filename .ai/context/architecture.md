# AegisSync Architecture Context

AegisSync is a Windows-based .NET 10 verified file synchronization system. It uses Clean/Layered Architecture, SOLID design principles,
MVVM for WPF, and service-based backend execution.

## Core workflow

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Sync plans are first-class artifacts. Do not collapse compare and execution into one hidden operation.

## Runtime topology

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - orchestrator role
  AegisSync Service - endpoint role for FIREBIRD-local roots

AEGIS
  AegisSync Service - endpoint role
```

- UI controls and observes jobs.
- Orchestrator service owns durable approved job execution, sync policy, safety gates, durable
  wizard/run preparation tasks, endpoint manifest import, resume/recovery, progress aggregation,
  reports, logs, and status.
- Endpoint services own local file stats, enumeration, hashing, endpoint-local verification/finalization,
  trusted-orchestrator/master compatibility authorization for ready markers, signed endpoint-work
  authorization, optional restricted-path enforcement, failed payload handling, and endpoint result
  artifacts for their assigned roots.
- `master` remains a compatibility alias in the current service host, CLI namespace, HTTP class names,
  and ready-marker authorization fields. New architecture work should prefer Orchestrator terminology.

## Layers

Allowed dependency direction:

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

## Project responsibilities

- `AegisSync.Domain`: sync profiles, folder pairs, endpoints, relative paths, manifests, plans, actions, jobs, states,
  verification results, conflicts, enums, and value objects.
- `AegisSync.Application`: workflows, validation, plan generation, sync policy, destination-space
  scheduling, staged execution scheduling, orchestration, report model creation, and abstractions
  for external concerns.
- `AegisSync.Infrastructure`: filesystem scanning/copying, hashing, JSON/JSONL persistence, ready markers, endpoint job folders,
  report writing, OS abstractions.
- `AegisSync.Service`: orchestrator and endpoint service host, preferably also runnable as a console process. `master` is a compatibility alias.
- `AegisSync.Cli`: diagnostics, automation, isolated engine workflows.
- `AegisSync.Presentation`: WPF ViewModels, commands, profile/folder-pair editing state, plan review, filtering, progress,
  reports. Targets `net10.0` with no WPF dependency. Plan-review helpers under `ViewModels/PlanReview/` are
  Presentation-owned projection/formatting helpers; they preserve MVVM bindings and display Application/orchestrator facts
  without owning sync policy or safety decisions.
- `AegisSync.Presentation.Wpf`: WPF executable and composition root. Targets `net10.0-windows`.
- `AegisSync.Domain.Tests`, `AegisSync.Application.Tests`, `AegisSync.Infrastructure.Tests`: xUnit test projects,
  one per implemented production layer. Service- and presentation-layer test projects are added when those layers exist (Phases 7 and 8).

## Safety invariants

- Copy completion alone is not proof of success.
- Default verification checksums modified/new files.
- Fast compare is relative path + size + timestamp.
- No filesize-only compare mode.
- Deletion is never default, and destructive operations must be explicit planned actions.
- Suspicious mass-change plans are blocked or escalated before execution, including scheduled jobs.
- New executions mint fresh run IDs; existing run IDs are reserved for recovery/resume of durable jobs.
- Invalid safety-affecting artifact values fail closed, including plan approvals and profile enum
  values.
- Case-only name conflicts are represented as ignored report actions in the plan review, not as
  comparer crashes or silent path merges.
- Job lifecycle has explicit terminal `Completed`, `Failed`, and `Cancelled` states. Automatic
  safety/action failures produce `Failed`; user-chosen ignored actions do not.
- File-based submit failures become either failed job artifacts or durable `failed-submissions`
  records; they should not remain indefinitely in the active submit queue.
- Wizard task IDs must be filesystem-safe before task-record lookup, cancellation, cleanup, or deletion.
- One-way sync does not modify the authoritative side.
- Two-way sync requires baseline state.
- Compatibility staged payloads are not trusted without ready markers.
- Ready markers are written only after compatibility payload copy is complete and closed.
- Primary endpoint-symmetric work is authorized by signed endpoint-work requests and terminal
  endpoint-work result artifacts, not by ready markers.
- Receiver-side finalization requires destination-local checksum match.
- Destination-space safety is proved in Application before execution creates runnable copy work.
  Unknown action sizes, unreadable destination free space, insufficient projected space, or
  reorder-required safety block execution.
- Endpoint jobs require trusted-orchestrator/master compatibility authorization for ready markers
  and signed endpoint-work authorization for endpoint-work requests. Optional restricted-path policy
  may further constrain local roots when enabled.
- Endpoint services do not execute arbitrary remote commands.
- Live progress/ETA belongs to Application/orchestrator code. WPF displays the UI-neutral snapshot
  and must not infer throughput or ETA by parsing event messages or inspecting files.

## Current topology implementation notes

- `AegisSync.Service --role orchestrator` is the preferred durable role. `--role master` remains a compatibility alias.
- `AegisSync.Presentation.Wpf --orchestrator-url` is preferred. `--master-url` remains a compatibility alias.
- The CLI exposes `aegissync orchestrator stage-file/read-result`; `aegissync master ...` remains compatible.
- Run-level preparation uses endpoint preparation contracts and validates returned folder pair IDs,
  root paths, file counts, and byte counts before manifest import. Missing allowed right-side roots
  can produce explicit empty manifests.
- Endpoint-symmetric execution is the primary service-host submit path when both `firebird` and
  `aegis` endpoint job roots are configured. Compatibility ready-marker staged execution remains
  available when only the singular `--endpoint-jobs` root is configured and for older staged CLI
  flows.

## Current source of truth

Use repository docs as the baseline source of truth:

- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ResumeRecoveryDesign.md`
- `docs/AegisSync-CliReference.md`
- numbered rule catalogs under `docs/AegisSync-*Rules*.md`, `docs/AegisSync-SafetyRequirements.md`,
  `docs/AegisSync-QualityRequirements.md`, and `docs/AegisSync-UIBehaviour.md`
- `docs/AegisSync-UIConcept.md` for the current WPF product-shape and plan-review concept
