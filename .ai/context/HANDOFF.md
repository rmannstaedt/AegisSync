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

## Restart handoff — 2026-05-29

The current UI/design thread grew very long. The project owner asked to prepare handover to a new
thread and said "I think we have to start over." Treat that as a request to restart the discussion
cleanly, not as permission to discard work. Do not run `git reset`, `git checkout --`, or delete
working files unless the owner explicitly asks for that destructive cleanup.

### Immediate state

- The worktree is dirty and not committed.
- Most changed files are Phase 8.7 WPF plan-review UI and documentation work:
  - `.ai/context/HANDOFF.md`
  - `.ai/context/decisions.md`
  - `.ai/context/progress.md`
  - `docs/AegisSync-ImplementationPlan.md`
  - `docs/AegisSync-UIConcept.md`
  - `docs/AegisSync-UIDesignGuide-SyncFolderViews.md`
  - `docs/PROJECT-GUIDE.md`
  - `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
  - `src/AegisSync.Presentation.Wpf/Views/PlanReviewLargeView.xaml`
  - `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/SyncPlanReviewViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
  - `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
  - `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
- Latest `git diff --stat` before this handoff update showed 14 changed files, about 257 insertions
  and 519 deletions. Re-run `git status --short` and `git diff --stat` in the new thread.
- Latest verification before this handoff update passed:
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -p:OutDir=C:\Tmp\AegisSyncPresentationTests\ -p:UseSharedCompilation=false -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -p:UseSharedCompilation=false -nodeReuse:false` (2 WPF smoke tests skipped by design)
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -p:UseSharedCompilation=false -nodeReuse:false`

### Most recent fix

The owner found that pressing `Run` on a saved job opened an empty `Pairs` page, then pressing
`Next` flashed through step 1 into step 2. The latest code fix changes saved-job run startup so it
enters preparation directly instead of parking on the obsolete empty `Pairs` step:

- `NewJobWizardViewModel.StartRunFromProfileAsync(...)` now sets `CurrentStep = Preflight`,
  loads the saved job, and calls `StartPreparedRunAsync(saveDefinition: false, ...)` when the
  loaded job has valid folder pairs.
- `LoadJobDefinitionAsync(...)` similarly enters preparation directly for rerun-from-run cases.
- `NextAsync` from `Pairs` now saves a job definition only when `_currentJobDefinitionName` is
  empty, avoiding duplicate saves for loaded definitions.
- Tests in `NewJobWizardViewModelTests` cover saved-job run preparation, no duplicate profile save,
  back-to-jobs behavior, and previous-run rerun preparation.

This has passed automated tests, but the owner has not yet user-tested it in the running WPF app.

### Current UI/design direction

The owner and assistant iterated heavily on the Phase 8.7 plan-review UI. Current durable
decisions:

- The old serial folder-pair review is superseded. A run prepares all enabled folder pairs, then
  reviews one combined run-level plan.
- The preferred review mode is now `Folder tree` (formerly `Tree with filepath`). The older
  `Tree with files` option was removed.
- `Grouped by folder` remains as a collapsed/folder-summary style view, but it is very similar to
  a fully collapsed `Folder tree`; be open to simplifying or removing it if the owner chooses.
- The embedded plan review can detach into a larger window for laptop/small-screen usability.
- Folder/file rows use Windows/native file icons, explicit `<not present>` markers for missing
  files/folders, faint folder-colored header/context rows, selected-row details, human-friendly
  filters, and keyboard navigation:
  - Up/Down move selection; Down selects the topmost visible row when nothing is selected.
  - Home/End jump to first/last row, even if currently invisible.
  - Left collapses the selected folder.
  - Right expands the selected folder and descendants.
- The review has one final `Run` command after `Plan approved`; the old separate Submit page was
  removed from the primary flow.
- The owner values clarity over preserving the current implementation. If a simpler redesign is
  better, choose it, but keep MVVM and service-owned execution boundaries intact.

### Known risks / open questions

- The WPF plan-review layout has been user-tested interactively through many small iterations, but
  it may still contain layout regressions at small widths and tall/large trees. Re-test manually in
  the app before declaring Phase 8.7 polished.
- The user has signaled a possible "start over" on the current UI approach. First clarify whether
  that means:
  - restart the conversation and continue from the current working tree;
  - design a cleaner replacement for the current plan-review UI while keeping the working code; or
  - explicitly revert some or all Phase 8.7 UI changes. Do not infer permission to revert.
- The "Grouped by folder" view may be redundant with a fully collapsed `Folder tree`.
- Check docs for consistency if the view names or view modes change again.

### Recommended first step in the next thread

Start by reading this section, then run:

```powershell
git status --short
git diff --stat
```

Then ask/confirm the intended meaning of "start over" before destructive cleanup. If continuing
from the current worktree, launch or manually exercise the WPF app and verify the saved-job `Run`
flow no longer displays the empty `Pairs` page.

## Implementation status

The engine/service/deep-verification path through Phase 9 of
`docs/AegisSync-ImplementationPlan.md` is implemented and unit-tested, with follow-up hardening from
the architecture/code review folded into the current workspace. Phase 8.7's combined
folder-structured sync-plan review workspace is implemented for the current product surface:
the Run flow prepares all enabled folder pairs first, then reviews one combined run-level plan.

- Solution skeleton; Domain primitives (`RelativeFilePath`, manifest records, plans, actions,
  jobs, endpoint domain types, reports); manifest scan/hash via `ScanService` and
  `StreamingSha256HashCalculator`; fast and checksum compare; one-way left-to-right plan
  generation; profile validation; preflight; durable job state (`FileSystemJobStore` +
  `JsonlActionEventLog` + `CurrentStateReplay`); local verified copy with Markdown + JSON
  reports (`LocalSyncExecutor`); single-file staged transfer with `MasterStagingService` +
  ready markers + `EndpointService` + current allowlist implementation + endpoint result artifacts; multi-file
  staged transfer with `StagedTransferExecutor` driving the full per-action state machine
  and `EndpointRunner` providing a drain loop.
- All exercised through `AegisSync.Cli` (`scan`, `inspect-file`, `compare`, `plan`,
  `profile new|show|validate`, `preflight`, `verify --mode deep-all`, `execute --mode local|staged`, `report`,
  `master stage-file`, `master read-result`, `endpoint process-once`, `endpoint run`,
  `submit`, `status`).
- `AegisSync.Service` is a console-runnable host with `--role master --console` and
  `--role endpoint --console`. The Phase 6 control handshake is file-based: `aegissync submit`
  writes `*.submit.json`, the master claims `*.processing.json`, executes the staged plan, and
  writes the same durable job/report artifacts as Phase 5.
- Phase 7 wires job-level resume: `JobMetadata` carries `JobStatus`; `ResumableStagedExecutor`
  wraps `StagedTransferExecutor` and replays the event log to skip terminal actions;
  `MasterJobRecoveryService` reconciles against endpoint `completed/`, `failed/`, and
  `abandoned/` artifacts on master-host startup. The endpoint writes a per-claim
  `<runId>.<actionId>.endpoint-events.jsonl` log next to its marker; `EndpointRecoveryService`
  classifies anything in `incoming/`+`working/` that does not match a freshly resumed in-process
  operation as `abandoned/<runId>/<actionId>/` with a structured `AbandonReason` — never deletes,
  never uses time-based heuristics. Reports v3 added an Abandoned section; current Reports v4
  also include per-action user approval.
- Phase 8.1 closes the GUI gap so the WPF wizard runs scan/compare/plan/preflight without the
  CLI: new master HTTP endpoints `POST /scan|/plan|/preflight` and `GET|POST /profiles[/name]`
  (ADR-017); per-step wizard ViewModels with step-gated Next; profile editor View;
  auto-refresh on Job Details; Open-folder + Open-report buttons. New master flags
  `--profiles-folder` and `--scratch-folder`.

- Phase 8 wires the WPF control surface: master service binds an optional loopback HTTP control
  channel (`--http-port`) with `GET /health|/jobs|/jobs/{id}|/jobs/{id}/events|/jobs/{id}/report`
  and `POST /jobs/submit|/jobs/{id}/cancel|pause|resume`. `IJobPauseController` provides
  in-process pause/cancel state honored by the executor between actions (soft pause; ADR-016).
  `JobStatus.Cancelled` is a new terminal status — recovery skips cancelled jobs. New
  `AegisSync.Presentation` (net10.0, CommunityToolkit.Mvvm) holds the ViewModels;
  `AegisSync.Presentation.Wpf` (net10.0-windows) is the WinExe client with nav rail, status
  banner, and Jobs / Drafts / Tasks / Reports pages. `AegisSync.Service.Tests` adds HTTP
  contract tests; new `tests/AegisSync.Presentation.Tests` covers ViewModel state and commands.
- User-facing CLI documentation: `docs/AegisSync-CliReference.md`. New: `abandoned list`,
  `abandoned show`, and the `--http-port` flag on the master service host.

Implemented through Phase 8.5:

- Durable wizard scan/preflight/plan tasks with in-session WPF status/cancel, startup cleanup of unfinished job definitions, and job-details inspection of retained preparation records.
- Serial multi-pair wizard review, required named jobs backed by saved definitions, rerun-from-previous-job loading, per-file `Process`/`Ignore`
  approval persistence in plan artifacts, executor skip behavior for ignored actions, and Reports v4
  approval fields.
- Grouped multi-pair submission: the master writes one group artifact under `_groups/`, one child
  submit file per reviewed folder pair, and the Jobs page shows the parent group with child run
  progress streams.
- The serial review is now implementation history. Phase 8.7 keeps the internal child
  plan/group submission model but presents one combined run-level folder-structured plan review to
  the user, with Grouped by Folder and Folder tree
  modes; a detached large review window; explicit missing-file/folder markers; explanatory hover
  text; keyboard navigation; selected-row decision details; approval/run-summary text; draft save;
  and one final `Run` command.

Implemented through Phase 8.6 and follow-up hardening:

- Service-host and staged CLI ready markers are signed with HMAC-SHA256 pairing keys; endpoint
  restricted-path policy is optional; pairing status is visible in the UI health banner; and
  submit/service paths block suspicious overwrite/new-extension waves before execution.
- Fresh execution run IDs are minted by CLI execute, file-based submit, HTTP submit, and grouped
  submissions. A plan's `runIdCandidate` is not reused for a new execution; existing run IDs are
  recovery/resume-only.
- Wizard task filesystem access rejects unsafe task IDs and verifies persisted IDs match their
  folders. Running wizard scan/plan/preflight tasks are cancelled and drained through the
  master-service lifetime.
- The WPF Jobs page applies detail loads only when the originally selected job/group is still
  current, preventing stale details after fast selection changes.

Implemented from Phase 9:

- Deep verification is available through `aegissync verify --profile <profile.json> --mode
  deep-all [--out <folder>]` and from the WPF Job definitions page. It hashes all files in enabled
  folder pairs, reports matched/mismatched/missing-side/unstable/error entries, writes
  `deep-verification.md` and `deep-verification.json`, and returns CLI exit code `2` when
  verification problems are found.
- WPF deep verification is master-service owned: the UI queues a durable `DeepVerification`
  wizard task, and the Tasks view exposes progress, problem counts, and report paths.
- Large-sample performance-posture coverage exists behind `AEGISSYNC_RUN_PERF_TESTS=1`.

Not yet implemented:

- **Advanced plan-review polish** — click-to-drill folder-summary rows, column customization,
  pinned/richer hover cards, and richer action categories as later phases introduce quarantine,
  right-to-left, and two-way conflict choices.
- **Hardening phases** — quarantine/rename-incoming, right-to-left, two-way baseline + execution,
  operational hardening.
- **Master-side stale-payload reaper** — deferred to Phase 11 (AEGIS→FIREBIRD direction).
  In the current FIREBIRD→AEGIS direction the endpoint owns every staging volume and reaps
  all stale-payload cases.

## Must-read files

- `README.md`
- `AGENTS.md`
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
- Durable wizard preparation work is master-owned, filesystem-path safe, cancellable, and drained
  on master-service shutdown.
- Modified/new files are checksum-verified by default.
- Endpoint services verify staged payloads locally before finalization.
- Ready markers are written only after payload copy is complete and closed.
- Endpoint work is authorized by trusted-pair ready-marker signatures in the service-host topology.
  Mandatory destination allowlists have been replaced by optional restricted-path policy because
  AEGIS may receive backups across many drives.
- Destructive operations are valid when explicitly planned and accepted, but suspicious mass
  overwrite/delete/extension-change plans must be blocked or escalated before execution.
- Endpoint services do not execute arbitrary remote commands.
- Deletion is never default and must never be silent.
- Two-way sync requires baseline state.

## Current recommended next step

Immediate next step: follow the restart handoff section above. Clarify whether "start over" means
conversation restart, UI redesign, or an explicit revert request; then manually verify the saved-job
`Run` flow in WPF before continuing UI work.

After the Phase 8.7 UI direction is accepted or intentionally reset, return to the planned
hardening path: Phase 10 quarantine/rename-incoming policies, then right-to-left, baseline/two-way,
and operational hardening.

## Session completion checklist

When ending a session, update this file if any of these changed:

- architecture decisions;
- implementation progress;
- test status;
- known risks;
- next recommended task;
- documentation filenames or structure.
