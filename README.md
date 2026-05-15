# AegisSync

AegisSync is a Windows-based verified file synchronization system for controlled synchronization between local and networked machines.

Its purpose is not merely to copy files. AegisSync creates visible, reviewable, resumable, and verifiable synchronization jobs so that copied files can be trusted after transfer.

The initial real-world target is synchronization between **FIREBIRD** and **AEGIS**, especially for large multi-terabyte file sets where ordinary network-based content verification is too slow or unreliable.

## Core Idea

AegisSync uses a staged workflow:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

The most important design rule is:

> Copy completion alone is not proof of success. AegisSync verifies copied or modified files with checksums.

For networked folder pairs, endpoint services calculate checksums locally where possible so that large destination files do not need to be read back across the network simply for verification.

## Runtime Topology

The intended deployment has three main components:

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - master role

AEGIS
  AegisSync Service - endpoint role
```

### AegisSync UI

The UI is the control surface. It is responsible for:

- managing profiles and folder pairs
- starting compare runs
- reviewing and editing sync plans
- approving jobs
- showing status and progress
- opening reports

The UI does **not** perform long-running file transfers itself.

### FIREBIRD Master Service

The FIREBIRD-side service owns execution:

- durable approved jobs
- job-level resume
- file transfer
- source-side hash calculation during transfer where practical
- coordination with endpoint services
- execution logs and status

The master service is the component that performs approved sync jobs.

### AEGIS Endpoint Service

The AEGIS-side service owns endpoint-local work:

- path allowlist enforcement
- local checksum calculation
- staged payload verification
- receiver-side finalization into destination paths
- failed payload handling
- result artifact writing

The endpoint service must not execute arbitrary remote commands and must not make independent sync-policy decisions.

## Key Safety Principles

- Sync plans are generated and reviewed before execution.
- The authoritative side is not modified in one-way sync.
- Deletion is never default behavior.
- Fast compare means file size plus modified timestamp.
- There is no filesize-only compare mode.
- Default verification is checksum verification of modified and new files.
- Deep verification can checksum all files when needed.
- Staged payloads are not trusted until a ready marker exists.
- Receiver-side finalization requires successful destination-local checksum verification.
- Jobs are resumable.
- Interrupted individual file transfers may be redone from the beginning.
- Two-way sync requires stored baseline state and is not an initial feature.

## Suggested Solution Structure

```text
AegisSync.slnx

src/
  AegisSync.Domain/
  AegisSync.Application/
  AegisSync.Infrastructure/
  AegisSync.Service/
  AegisSync.Cli/
  AegisSync.Presentation/
  AegisSync/

tests/
  AegisSync.Tests/

docs/
  PROJECT_GUIDE.md
  AegisSync_Design.md
  AegisSync_Requirements.md
  AegisSync_ImplementationPlan.md
  AegisSync_SystemArchitecture.md

.ai/
  context/
  standards/
  skills/
  prompts/
```

The exact project layout may evolve, but the dependency direction should remain stable.

## Project Responsibilities

### `AegisSync.Domain`

Pure domain model:

- sync profiles
- folder pairs
- endpoints
- manifests
- sync plans
- sync actions
- job/action state
- enums and value objects

Domain must not depend on WPF, file-system APIs, JSON persistence, Windows services, SMB, or infrastructure details.

### `AegisSync.Application`

Application workflows and abstractions:

- preflight
- compare
- plan generation
- plan review rules
- execution coordination
- verification coordination
- report model creation
- service interfaces

Application owns sync-policy decisions.

### `AegisSync.Infrastructure`

Concrete implementation details:

- file-system scanning
- streaming copy
- hashing
- JSON and JSON Lines persistence
- job folders
- report writing
- operating-system abstractions

Infrastructure implements Application abstractions. It should not own sync policy.

### `AegisSync.Service`

Windows service host for master and endpoint roles.

During development, the service should also be runnable as a console process.

### `AegisSync.Cli`

Command-line tool for development, diagnostics, automation, and isolated engine workflows.

Expected eventual commands include:

```powershell
AegisSync scan-tree
AegisSync compare
AegisSync plan
AegisSync execute-plan
AegisSync verify
AegisSync service --role master
AegisSync service --role endpoint
```

### `AegisSync.Presentation`

WPF/MVVM presentation layer:

- view models
- commands
- profile editing models
- folder-pair editing models
- plan review view models
- progress/status view models

### `AegisSync`

WPF executable and composition root.

It wires dependencies and owns WPF application startup.

## Build

Target framework:

```text
.NET 10
```

Build the full solution:

```powershell
dotnet build AegisSync.slnx
```

Run tests:

```powershell
dotnet test AegisSync.slnx
```

If an app or service process locks output files during development, stop the process or build to a temporary output directory:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\
```

## Initial Development Milestones

### Milestone 1 — Core Engine

- scan two local folders
- create manifests
- compare by file size plus modified timestamp
- generate a one-way left-to-right plan
- execute missing/changed file copies safely
- verify copied files with checksums
- produce a report

### Milestone 2 — Service-Based Execution

- introduce FIREBIRD master service
- persist approved jobs
- support job-level resume
- execute copies from the service rather than the UI

### Milestone 3 — Endpoint Verification

- introduce AEGIS endpoint service
- use staged payloads
- write ready markers after completed transfers
- hash staged payloads locally on AEGIS
- finalize verified payloads into destination paths
- report mismatches and failures

### Milestone 4 — WPF Control Surface

- manage profiles
- edit folder pairs
- run compare
- review plans
- approve jobs
- monitor service execution
- open reports

### Milestone 5 — Deep Verification and Hardening

- deep checksum verification of all files
- structured failed payload handling
- conservative cleanup
- cancellation and pause/resume polish
- report history

Two-way synchronization should come later, after baseline state and conflict handling are designed and tested.

## Documentation

Important documents:

- `docs/PROJECT_GUIDE.md` — human-facing project guide and architecture rules.
- `docs/AegisSync_Design.md` — design model and workflow.
- `docs/AegisSync_Requirements.md` — functional and non-functional requirements.
- `docs/AegisSync_ImplementationPlan.md` — staged implementation plan.
- `docs/AegisSync_SystemArchitecture.md` — runtime topology, services, transfer lifecycle, and resumability.
- `AGENTS.md` — required entry point for coding agents.

## Development Philosophy

AegisSync should be calm, explicit, and auditable.

Prefer:

- small classes with clear responsibilities
- streaming file operations
- inspectable JSON/JSONL/Markdown/HTML artifacts
- conservative safety defaults
- explicit state transitions
- durable logs and reports
- simple service boundaries

Avoid:

- hidden sync decisions
- broad remote execution
- loading large files into memory
- UI-owned backend work
- silent deletion
- premature two-way sync
- abstractions that add ceremony without clarifying ownership
