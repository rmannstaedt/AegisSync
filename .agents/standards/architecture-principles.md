# AegisSync Architecture Principles

Use this file when making or reviewing changes that affect structure, layer boundaries, ownership, dependencies, or maintainability.

## Core architecture

AegisSync uses Clean/Layered Architecture, SOLID design principles, MVVM for WPF, and service-based backend execution.

Allowed dependency direction:

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

## Layer ownership

### Domain

Contains core domain concepts and invariants only. Domain must not depend on WPF, file-system APIs, JSON persistence, Windows services,
SMB, HTTP, named pipes, or OS details.

### Application

Owns workflows, validation, plan generation, sync policy, orchestration, verification coordination, report models,
and abstractions for external concerns.

### Infrastructure

Implements concrete filesystem, hashing, JSON/JSONL persistence, ready marker, endpoint job folder, report, and OS concerns.
Infrastructure must not decide sync policy.

### Presentation

Contains WPF ViewModels, commands, UI state, profile/folder-pair editing, plan review, filtering, progress, and reports.
Presentation depends on Application abstractions rather than concrete Infrastructure.

### Executable hosts

CLI, service host, and WPF executable are composition/execution hosts. They may reference Application, Infrastructure,
and Domain to wire the application.

## Runtime topology

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - master role

AEGIS
  AegisSync Service - endpoint role
```

The UI controls and observes.
The FIREBIRD master service executes approved jobs.
The AEGIS endpoint service verifies and finalizes local staged payloads.

## Design drift checks

Before accepting a change, check:

- Did Domain gain infrastructure, OS, WPF, transport, JSON, or filesystem concerns?
- Did Application gain concrete Infrastructure or UI implementation details?
- Did Infrastructure start making sync-policy decisions?
- Did Presentation or WPF code-behind gain transfer, hashing, verification, finalization, persistence, or durable job execution logic?
- Did a ViewModel start depending directly on concrete Infrastructure?
- Did endpoint code gain arbitrary command execution, bypass trusted-master authorization, or bypass optional restricted-path policy when enabled?
- Did master-side planning/submission bypass suspicious-batch safety gates?
- Did the change preserve the staged workflow and checksum proof model?
- Did any new abstraction make the code clearer, or only more indirect?

## Stable invariants

- Plans before actions.
- UI controls; services execute.
- Copy completion alone is not proof.
- Destination-local verification before finalization.
- No silent destructive operations.
- Two-way sync requires baseline state.
- Endpoint services accept work only from trusted/paired masters and do not execute arbitrary commands.
- Optional restricted-path policy is available for deployments that need local root scoping.
- Suspicious mass-change plans are blocked or escalated before execution.
