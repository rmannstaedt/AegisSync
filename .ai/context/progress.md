# AegisSync Progress Context

## Current state

AegisSync's engine/service/deep-verification work is implemented through Phase 9 of the staged
implementation plan in `docs/AegisSync-ImplementationPlan.md`. Phase 8.7's combined
folder-structured sync-plan review workspace is implemented for the current product surface,
replacing the serial folder-pair review UX while preserving the internal per-plan artifacts.
Additional architecture/code-review hardening is applied around execution IDs, wizard tasks, and
job-detail refresh behaviour.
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
  `/health`, `/jobs`, `/jobs/{runId}`, `/jobs/{runId}/events`, `/jobs/{runId}/report`,
  `/jobs/submit`, `/jobs/{runId}/cancel|pause|resume`. `IJobPauseController` provides in-process
  pause/cancel request state consulted by the executor between actions (ADR-016, soft pause);
  HTTP cancel does not mark the job terminal before execution has quiesced. `AegisSync.Presentation` (net10.0, no WPF) holds the
  ViewModels (CommunityToolkit.Mvvm); `AegisSync.Presentation.Wpf` (net10.0-windows) is the
  WinExe with nav rail, service status banner, Jobs / Drafts / Tasks / Reports pages. The original
  Phase 8 first cut submitted existing artifacts; Phase 8.1 wires WPF-native scan/plan and profile
  editing; Phase 8.5 adds durable wizard tasks, multi-pair serial review, per-file approval, and
  grouped multi-pair submission.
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
  with a structured `AbandonReason`. Reports v3 added an Abandoned section; current Reports v4
  also include per-action user approval. CLI gains `abandoned list` and `abandoned show`.
  Design notes: `.ai/context/phase7-resume-design.md`,
  ADR-013.

Implemented through Phase 8.5:

- Durable wizard scan/preflight/plan tasks with in-session WPF status/cancel, startup cleanup of unfinished job definitions, and job-details inspection of retained preparation records.
- Serial multi-pair wizard review, required named jobs backed by saved definitions, rerun-from-previous-job loading, per-file `Process`/`Ignore`
  approval persistence in plan artifacts, executor skip behavior for ignored actions, and Reports v4
  approval fields.
- Grouped multi-pair submission: the master writes one group artifact under `_groups/`, one child
  submit file per reviewed folder pair, and the Jobs page shows the parent group with child run
  progress streams.
- The serial review is now implementation history. Phase 8.7 keeps the internal per-folder-pair
  plan artifacts and grouped submission, but replaces the user review flow with one combined
  run-level folder-structured review.

Implemented through Phase 8.6 and follow-up hardening:

- Service-host and staged CLI ready markers use HMAC-SHA256 pairing-key signatures, endpoint
  restricted-path policy is optional, the UI health banner surfaces pairing status, and
  submit/service paths block suspicious overwrite/new-extension waves before execution.
- Fresh execution run IDs are minted by `execute`, file-based `submit`, HTTP submit, and grouped
  submissions. A plan's `runIdCandidate` remains plan identity/provenance; reusing an existing run
  ID is reserved for recovery/resume paths.
- Wizard task records reject unsafe task IDs before filesystem access, including cancel/delete
  operations, and persisted task IDs must match their folder records.
- Wizard scan/plan/preflight background work is tied to the master-service lifetime and drained on
  shutdown through `WizardTaskHostedService`.
- The WPF Jobs page cancels/version-checks detail loads so fast selection changes cannot apply
  stale job or group details to the current row.

Implemented from Phase 9:

- `DeepVerificationService` hashes all files in enabled profile folder pairs without modifying
  either side, classifies matched/mismatched/missing-side/unstable/error entries, and produces a
  deep verification report model.
- CLI `verify --profile <profile.json> --mode deep-all [--out <folder>]` writes
  `deep-verification.md` and `deep-verification.json`. Exit code `2` means the audit completed
  with verification problems.
- WPF can queue deep verification from the Job definitions page. The master service runs it as a durable
  `DeepVerification` wizard task, writes the same Markdown/JSON reports, and exposes report paths
  on the Tasks view.
- Representative large-sample performance-posture coverage exists behind
  `AEGISSYNC_RUN_PERF_TESTS=1` so the default test suite remains quick.

Implemented from Phase 8.7:

- WPF Run prepares all enabled folder pairs before review and presents one combined run-level
  plan-review workspace.
- The review model preserves plan path, folder-pair identity, action IDs, roots, and approvals so
  user choices map back to the correct child plan artifact.
- The review surface supports Grouped by Folder and Folder tree modes, plus a detached large review window, path/type/reason/decision filters,
  human-friendly filter labels with clearable text search, per-file include/skip choices,
  deactivated skipped rows, native file icons, explicit `<not present>` markers for missing files
  and folders, explanatory hover text, keyboard navigation, selected-row decision details, approval
  summary text, draft save, and a single final `Run` command.
- Focused Presentation tests cover combined all-pair preparation, row projections, folder-summary
  aggregates, selection/details behavior, filtering, approval gating, and correct per-plan approval
  persistence.

Not yet implemented:

- **Advanced plan-review polish** — click-to-drill folder-summary rows, column customization,
  pinned/richer hover cards, and richer action categories as later phases introduce quarantine,
  right-to-left, and two-way conflict choices.
- **Phase 9.2 destination-space preflight safety** — hard per-volume peak-space accounting and
  free-space gates before execution.
- **Phase 9.3 bounded concurrent staged execution** — overlap master copy work with endpoint
  verification/finalization while keeping pause/cancel/resume and ETA coherent.
- **Remaining hardening phases** — quarantine/rename-incoming policies, right-to-left,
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

User-facing CLI reference: `docs/AegisSync-CliReference.md`. Current commands:

- `scan`, `inspect-file`
- `compare`, `plan`
- `profile new|show|validate`, `preflight`
- `verify` (`--mode deep-all`)
- `execute` (`--mode local` default, `--mode staged` for the staged path), `report`
- `master stage-file`, `master read-result`
- `endpoint process-once`, `endpoint run`
- `submit`, `status`
- `abandoned list`, `abandoned show`

Service host:

- `AegisSync.Service --role master --console`
- `AegisSync.Service --role endpoint --console`

## Documentation structure

Root files: `README.md`, `AGENTS.md`.

Main docs under `docs/`:

- `PROJECT-GUIDE.md`
- `AegisSync-Design.md`
- `AegisSync-Requirements.md`
- `AegisSync-ImplementationPlan.md`
- `AegisSync-SystemArchitecture.md`
- `AegisSync-CliReference.md` (user-facing CLI/service reference, post-Phase 9)

Numbered rule catalogs under `docs/`:

- `AegisSync-NumberedRules-Index.md`
- `AegisSync-BusinessRules.md`
- `AegisSync-SafetyRequirements.md`
- `AegisSync-QualityRequirements.md`
- `AegisSync-UIBehaviour.md`

AI support: `.ai/context/*`, `.ai/standards/*`, `.ai/skills/*`, `.ai/prompts/onboarding.md`.

## Recommended next focus

Phase 8.7's core combined folder-structured plan-review workspace and Phase 9.1 live execution
progress/ETA are implemented for the current product surface. Next, implement Phase 9.2
destination-space preflight safety, then Phase 9.3 bounded concurrent staged execution. After that,
resume the remaining hardening path: Phase 10 quarantine/rename-incoming policies, then
right-to-left, baseline/two-way, and operational hardening. Delete-wave safety checks remain tied
to future explicit delete actions.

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
