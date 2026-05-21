# AegisSync Progress Context

## Current state

AegisSync is post-Phase 8.1 of the staged implementation plan in `docs/AegisSync-ImplementationPlan.md`.
The local verified one-way sync engine, the file-based staged transfer protocol, job-level resume,
the HTTP control channel, the `AegisSync.Presentation` ViewModel layer, and the
`AegisSync.Presentation.Wpf` desktop client are all implemented end-to-end. The CLI control
surface and the console-runnable `AegisSync.Service` host both remain available. xUnit test
coverage spans Domain, Application, Infrastructure, Presentation, and Service.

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
- **Phase 6** — `AegisSync.Service` as a console-runnable host with role selection
  (`--role master/--role endpoint`), file-based submit queue, CLI `submit`, and CLI `status`.
  The service host is composition-only around Application workflows and Infrastructure adapters.
- **Phase 8.1** — Closed the GUI gap so the WPF can drive a job end-to-end without the CLI.
  New HTTP endpoints (ADR-017) on the master service: `POST /scan`, `POST /plan`,
  `POST /preflight`, `GET /profiles`, `GET /profiles/{name}`, `POST /profiles`. New CLI flags
  `--profiles-folder` and `--scratch-folder` for the master role. New wizard step ViewModels
  (`FolderPairsStepViewModel`, `PreflightStepViewModel`, `CompareStepViewModel`,
  `PlanReviewStepViewModel`); the New-Job wizard now runs scan/preflight/plan in-place and
  flows the produced plan path into Submit. `ProfileEditorViewModel` lets the user create /
  edit / save profiles from the GUI. Auto-refresh poll on Jobs + Job Details every 1.5s while
  non-terminal. Open-folder / Open-report buttons on Job Details + Reports rows
  (via `IFolderPicker` / `IFileOpener` abstractions with WPF concrete implementations).

- **Phase 8** — WPF control surface. Master service binds an optional loopback HTTP control
  channel (`Microsoft.NET.Sdk.Web` + Kestrel + minimal API) via `--http-port`. New endpoints:
  `/healthz`, `/jobs`, `/jobs/{runId}`, `/jobs/{runId}/events`, `/jobs/{runId}/report`,
  `/jobs/submit`, `/jobs/{runId}/cancel|pause|resume`. `IJobPauseController` provides in-process
  pause/cancel request state consulted by the executor between actions (ADR-016, soft pause);
  HTTP cancel does not mark the job terminal before execution has quiesced. `AegisSync.Presentation` (net10.0, no WPF) holds the
  ViewModels (CommunityToolkit.Mvvm); `AegisSync.Presentation.Wpf` (net10.0-windows) is the
  WinExe with nav rail, service status banner, Jobs / New job / Profiles / Reports pages. The original
  Phase 8 first cut submitted existing artifacts; Phase 8.1 now wires WPF-native one-pair scan/plan
  and profile editing, while durable multi-pair/per-file review remains Phase 8.5.
  `tests/AegisSync.Presentation.Tests` covers VM state and command outcomes;
  `AegisSync.Service.Tests` adds HTTP contract tests. Design notes:
  `.ai/context/phase8-ui-control-channel-design.md`, ADR-014, ADR-015, ADR-016.

- **Phase 7** — Job-level resume. `JobMetadata` carries an explicit `JobStatus`
  (Created/Running/Completed/Cancelled); `ResumableStagedExecutor` wraps `StagedTransferExecutor` and
  skips terminal actions / emits a "Resumed" event for mid-flight ones. `MasterJobReconciliationService`
  synthesizes events from endpoint `completed/`, `failed/`, and `abandoned/` artifacts;
  `MasterJobRecoveryService` drives recovery on master-host startup. On the endpoint side,
  `EndpointService` writes a per-claim `<runId>.<actionId>.endpoint-events.jsonl` log that moves
  with the marker through folders; `IEndpointOperationRegistry` is runtime truth for "this claim
  is being processed right now"; `EndpointRecoveryService` walks `incoming/`+`working/` on
  startup and transitions everything not freshly resumed to `abandoned/<runId>/<actionId>/`
  with a structured `AbandonReason`. Reports v3 add an Abandoned section. CLI gains
  `abandoned list` and `abandoned show`. Design notes: `.ai/context/phase7-resume-design.md`,
  ADR-013.

Not yet implemented:

- **Phase 8.5 remaining** — The durable wizard-task foundation is in place for scan/preflight/plan:
  the master exposes `POST /wizard/tasks/scan|plan|preflight`, `GET /wizard/tasks[/id]`, and
  `POST /wizard/tasks/{id}/cancel`; task records persist under the wizard scratch `Tasks/` folder;
  the HTTP client polls these tasks; and the WPF compare step shows task progress and can cancel
  the active scan/plan task. Still remaining: full WPF reconnect UI for listed tasks, real-time
  per-folder-pair progress, serial multi-pair plan review, copy-job/profile workflow for creating a
  new job with a different folder-pair set, and persisted per-file action approval (`Process`/`Ignore`
  for directional work; `Ignore`/`Left-to-right`/`Right-to-left` for two-way/sync work).
- **Phases 9+** — Deep verification, quarantine/rename-incoming policies, right-to-left,
  two-way baseline + execution, and operational hardening.

Deferred from Phase 7:

- Master-side stale staged payload reaper / `IMasterOperationRegistry`. In the FIREBIRD→AEGIS
  direction there is no FIREBIRD-side staging volume — every staging artifact lives on AEGIS
  and is reaped by the endpoint's recovery. Master-side reaping will land alongside Phase 11
  (AEGIS→FIREBIRD direction). The `AbandonReason` enum already carries the master-side codes.

## Solution layout (actual)

```text
src/
  AegisSync.Domain/                  net10.0
  AegisSync.Application/             net10.0
  AegisSync.Infrastructure/          net10.0
  AegisSync.Cli/                     net10.0          (CLI control surface)
  AegisSync.Service/                 net10.0 (Web)    (master + endpoint host)
  AegisSync.Presentation/            net10.0          (ViewModels, no WPF dep)
  AegisSync.Presentation.Wpf/        net10.0-windows  (WinExe WPF client)

tests/
  AegisSync.Domain.Tests/             xUnit
  AegisSync.Application.Tests/        xUnit
  AegisSync.Infrastructure.Tests/     xUnit
  AegisSync.Presentation.Tests/       xUnit
  AegisSync.Service.Tests/            xUnit (incl. HTTP contract)
```

## CLI surface today

User-facing CLI reference: `docs/AegisSync-CliReference.md`. Commands as of post-Phase 6:

- `scan`, `inspect-file`
- `compare`, `plan`
- `profile new|show|validate`, `preflight`
- `execute` (`--mode local` default, `--mode staged` for the staged path), `report`
- `master stage-file`, `master read-result`
- `endpoint process-once`, `endpoint run`
- `submit`, `status`
- `abandoned list`, `abandoned show`

Service host:

- `AegisSync.Service --role master --console`
- `AegisSync.Service --role endpoint --console`

## Documentation structure

Root files: `README.md`, `AGENTS.md`, `CLAUDE.md`.

Main docs under `docs/`:

- `PROJECT-GUIDE.md`
- `AegisSync-Design.md`
- `AegisSync-Requirements.md`
- `AegisSync-ImplementationPlan.md`
- `AegisSync-SystemArchitecture.md`
- `AegisSync-CliReference.md` (user-facing CLI/service reference, post-Phase 6)
- `Claude-Code-Operating-Reference.md`

Numbered rule catalogs under `docs/`:

- `AegisSync-NumberedRules-Index.md`
- `AegisSync-BusinessRules.md`
- `AegisSync-SafetyRequirements.md`
- `AegisSync-QualityRequirements.md`
- `AegisSync-UIBehaviour.md`

AI support: `.ai/context/*`, `.ai/standards/*`, `.ai/skills/*`, `.ai/prompts/onboarding.md`.

## Recommended next focus

Phase 9 — deep verification (destination-side checksum verification of all files, not just
modified + new), with plan/executor/report awareness.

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
