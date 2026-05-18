# AegisSync Progress Context

## Current state

AegisSync is post-Phase 5 of the staged implementation plan in `docs/AegisSync-ImplementationPlan.md`.
The local verified one-way sync engine and the file-based staged transfer protocol (master role +
endpoint role) are implemented end-to-end in-process inside `AegisSync.Cli`, with xUnit test coverage
across Domain, Application, and Infrastructure.

The WPF UI does not yet exist. The service host (`AegisSync.Service`) does not yet exist as a
separate project. Job-level resume is not yet wired.

## Implementation status

Done (in `master`):

- **Phase 0** — Solution skeleton, `Directory.Build.props`, `AegisSync.slnx` layout, xUnit bootstrap.
- **Phase 1** — `RelativeFilePath`, manifest record types, `ScanService`, `JsonlManifestWriter`/`Reader`,
  `StreamingSha256HashCalculator`, CLI `scan` and `inspect-file`.
- **Phase 2** — `FastComparer`, `ChecksumComparer`, `OneWayLeftToRightPlanGenerator`, immutable
  versioned JSON plans, CLI `compare` and `plan`. Filesize-only mode is intentionally absent and
  tested as such (`BR-COMPARE-002`).
- **Phase 3** — `SyncProfile` model, `ProfileValidator`, `PreflightService`,
  `FileSystemJobStore`, `JsonlActionEventLog`, `CurrentStateReplay`, `LocalSyncExecutor`,
  Markdown + JSON report writers, and CLI `profile new|show|validate`, `preflight`,
  `execute` (local mode), and `report`.
- **Phase 4** — Ready marker schema (`ReadyMarker`, `JsonReadyMarkerWriter`/`Reader`),
  `PathAllowlist`, `StagedPayloadName`, `EndpointJobLayout`, `MasterStagingService`,
  `EndpointService`, endpoint result reader/writer, and CLI `master stage-file`,
  `master read-result`, `endpoint process-once`.
- **Phase 5** — `StagedTransferExecutor` drives whole plans through the staged path, the full
  per-action state machine is persisted to `action-events.jsonl`, `EndpointRunner` provides a
  drain loop, CLI gains `execute --mode staged` and `endpoint run`. Reports v2 include
  verification status and failed-payload locations.

Not yet implemented:

- **Phase 6** — `AegisSync.Service` as a console-runnable host with role selection
  (`--role master/--role endpoint`). Master and endpoint still run as subcommands of
  `AegisSync.Cli`.
- **Phase 7** — Job-level resume across master/endpoint restart on top of the existing
  durable event log.
- **Phase 8** — `AegisSync.Presentation` (ViewModels) and `AegisSync.Presentation.Wpf`
  (WPF executable and composition root) plus the UI↔master control channel.
- **Phases 9+** — Deep verification, quarantine/rename-incoming policies, right-to-left,
  two-way baseline + execution, and operational hardening.

## Solution layout (actual)

```text
src/
  AegisSync.Domain/            net10.0
  AegisSync.Application/       net10.0
  AegisSync.Infrastructure/    net10.0
  AegisSync.Cli/               net10.0   (control surface for Phases 1–5)

tests/
  AegisSync.Domain.Tests/         xUnit
  AegisSync.Application.Tests/    xUnit
  AegisSync.Infrastructure.Tests/ xUnit
```

`AegisSync.Service`, `AegisSync.Presentation`, and `AegisSync.Presentation.Wpf` are not yet
created. They are introduced in Phases 6 and 8 respectively.

## CLI surface today

User-facing CLI reference: `docs/AegisSync-CliReference.md`. Commands as of post-Phase 5:

- `scan`, `inspect-file`
- `compare`, `plan`
- `profile new|show|validate`, `preflight`
- `execute` (`--mode local` default, `--mode staged` for the staged path), `report`
- `master stage-file`, `master read-result`
- `endpoint process-once`, `endpoint run`

## Documentation structure

Root files: `README.md`, `AGENTS.md`, `CLAUDE.md`.

Main docs under `docs/`:

- `PROJECT-GUIDE.md`
- `AegisSync-Design.md`
- `AegisSync-Requirements.md`
- `AegisSync-ImplementationPlan.md`
- `AegisSync-SystemArchitecture.md`
- `AegisSync-CliReference.md` (user-facing CLI reference, post-Phase 5)
- `Claude-Code-Operating-Reference.md`

Numbered rule catalogs under `docs/`:

- `AegisSync-NumberedRules-Index.md`
- `AegisSync-BusinessRules.md`
- `AegisSync-SafetyRequirements.md`
- `AegisSync-QualityRequirements.md`
- `AegisSync-UIBehaviour.md`

AI support: `.ai/context/*`, `.ai/standards/*`, `.ai/skills/*`, `.ai/prompts/onboarding.md`.

## Recommended next focus

Phase 6 — extract the master and endpoint roles from `AegisSync.Cli` subcommands into an
`AegisSync.Service` console-runnable host with role selection, matching the FIREBIRD/AEGIS
topology while still running on a single machine for smoke testing. The Application services
are already host-agnostic (the CLI subcommands prove this); Phase 6 is primarily composition
plus a small control handshake.

Phase 7 then wires job-level resume across master/endpoint restart on top of the durable
event log written by Phase 3 / Phase 5.

## Known priority

Keep one narrow phase correct, buildable, and tested before moving on. The staged implementation
plan and its eight-section structure (purpose / engineering work / user-testable deliverable /
manual test procedure / what this proves / what is still simulated / automated tests / exit
criteria) remains the steering document.

## Build/test commands

```powershell
dotnet build AegisSync.slnx
dotnet test  AegisSync.slnx
```

If the .NET 10 SDK is unavailable, report that clearly. Do not retarget or downgrade to make a
local build pass.
