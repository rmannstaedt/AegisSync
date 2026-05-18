# AegisSync Handoff

## Purpose

Use this file to continue work in a later AI-assisted session. Keep it current when substantial design, implementation, or documentation changes occur.

## Project summary

AegisSync is a Windows-based verified file synchronization system for controlled synchronization between local and networked machines.
Its initial target is FIREBIRD-to-AEGIS synchronization of large multi-terabyte file sets with endpoint-local verification.

Core workflow:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Runtime topology:

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - master role

AEGIS
  AegisSync Service - endpoint role
```

## Implementation status

Phases 0–5 of `docs/AegisSync-ImplementationPlan.md` are implemented and unit-tested:

- Solution skeleton; Domain primitives (`RelativeFilePath`, manifest records, plans, actions,
  jobs, endpoint domain types, reports); manifest scan/hash via `ScanService` and
  `StreamingSha256HashCalculator`; fast and checksum compare; one-way left-to-right plan
  generation; profile validation; preflight; durable job state (`FileSystemJobStore` +
  `JsonlActionEventLog` + `CurrentStateReplay`); local verified copy with Markdown + JSON
  reports (`LocalSyncExecutor`); single-file staged transfer with `MasterStagingService` +
  ready markers + `EndpointService` + allowlists + endpoint result artifacts; multi-file
  staged transfer with `StagedTransferExecutor` driving the full per-action state machine
  and `EndpointRunner` providing a drain loop.
- All exercised through `AegisSync.Cli` (`scan`, `inspect-file`, `compare`, `plan`,
  `profile new|show|validate`, `preflight`, `execute --mode local|staged`, `report`,
  `master stage-file`, `master read-result`, `endpoint process-once`, `endpoint run`).
- User-facing CLI documentation: `docs/AegisSync-CliReference.md`.

Not yet implemented:

- **Phase 6** — `AegisSync.Service` console host. Master and endpoint still run as
  subcommands of `AegisSync.Cli`.
- **Phase 7** — Job-level resume across master/endpoint host restart.
- **Phase 8** — `AegisSync.Presentation` ViewModels and `AegisSync.Presentation.Wpf` WPF
  executable plus the UI↔master control channel.
- **Hardening phases** — Deep verification, quarantine/rename-incoming, right-to-left,
  two-way baseline + execution, operational hardening.

## Must-read files

- `README.md`
- `AGENTS.md`
- `CLAUDE.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-CliReference.md`
- numbered rule catalogs under `docs/`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`

## Critical invariants

- Copy completion alone is not proof of success.
- Sync plans are generated and reviewed before execution.
- UI controls and observes; services execute long-running work.
- Modified/new files are checksum-verified by default.
- Endpoint services verify staged payloads locally before finalization.
- Ready markers are written only after payload copy is complete and closed.
- Endpoint jobs are constrained by allowlists.
- Endpoint services do not execute arbitrary remote commands.
- Deletion is never default.
- Two-way sync requires baseline state.

## Current recommended next step

Phase 6 — extract the master and endpoint roles from `AegisSync.Cli` subcommands into an
`AegisSync.Service` console host with role selection (`--role master/--role endpoint`),
matching the FIREBIRD/AEGIS topology while still running on a single machine for smoke
testing. The Application services are already host-agnostic, so Phase 6 is primarily a
composition change plus a small control-handshake decision.

Phase 7 then layers job-level resume across master/endpoint restart on top of the durable
event log written by Phase 3 / Phase 5.

## Session completion checklist

When ending a session, update this file if any of these changed:

- architecture decisions;
- implementation progress;
- test status;
- known risks;
- next recommended task;
- documentation filenames or structure.
