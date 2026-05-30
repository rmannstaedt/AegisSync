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

This section is the current restart point for a new AI-assisted thread. Treat the current worktree
as the source of truth; do not rely on older status snapshots from previous long conversations.

### Immediate state

- At the start of the Phase 9.1 refinement pass, `.ai/prompts/onboarding.md` was already modified;
  treat that file as user work unless the owner explicitly asks to change it.
- The current source includes the recent GUI, architecture-review, code-review, hardening, and
  Phase 9.1 live progress/ETA work.
- The next likely product task is **Phase 9.2 — destination-space preflight safety**, followed by
  Phase 9.3 bounded concurrent staged execution, not another broad GUI cleanup pass unless the
  owner asks for one.

### Recent completed work

- The WPF Run flow now prepares all enabled folder pairs, pauses at Step 1 so preparation output can
  be read, then moves to a single combined Step 2 plan-review page.
- Step 2 was simplified heavily: no main app chrome in the run pages, no approval checkbox, no saved
  review/draft flow, no detach button, folder tree is the review mode, and `Run` means the operator
  has approved the reviewed plan.
- Plan-review rows support multi-select approval changes: if selected action rows include the row
  whose Copy/Ignore button is clicked, the same decision applies to all selected action rows.
- Top action statistics and folder summaries update dynamically as rows are included or skipped.
- The Jobs page now focuses named job actions (`Run`, `Deep verify`) near the page title and
  definition actions (`Edit`, `Copy`, `Delete`) near the selected-job area. Delete confirms before
  removing the saved job definition.
- Saved reviews/drafts were removed. Starting a fresh run is the correct way to recalculate plans
  when files may have changed.
- Runtime details were expanded from the settings button so testers can inspect server IDs,
  endpoint jobs path, process/config paths, launch arguments, and related runtime setup details.
- The run-progress view now shows live per-file rows as one row per file/action, updating the row as
  state changes and tailing recent activity instead of staying at the top.
- User-facing event text is friendlier; for example `Endpoint finalized` is displayed as a plain
  copied-and-verified completion message.
- Cancel during startup recovery is treated as cancellation rather than an unhandled
  `OperationCanceledException`.

### Most recent code-review fixes

The complete solution code review found no Critical/High issues. The follow-up fixes are now in the
current tree:

- `src/AegisSync.Presentation.Wpf/Views/JobsView.xaml.cs`
  - Added a non-reentrant Jobs-page auto-refresh guard to prevent overlapping timer ticks from
    racing selection/details updates.
- `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
  - Skips event fetching when a selected run's status is not available yet, avoiding a normal
    not-yet-created/deleted run state turning into an event-log error.
- `src/AegisSync.Infrastructure/Jobs/JsonlActionEventLog.cs`
  - Tolerates a malformed trailing JSONL line as an in-flight/partial write, but throws a clear
    `InvalidDataException` for malformed middle lines with the line number and path.
- `tests/AegisSync.Presentation.Wpf.Tests/AegisSyncProcessHarness.cs`
  - Captures endpoint/master stdout/stderr tails and includes them in timeout diagnostics.
- `tests/AegisSync.Presentation.Wpf.Tests/WpfSmokeTests.cs`
  - Fixed submitted-run discovery so scratch folders are not mistaken for real claimed job folders.

### Latest verification

Commands actually run after the code-review fixes:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -p:UseSharedCompilation=false -nodeReuse:false; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
dotnet test AegisSync.slnx -nodeReuse:false
```

Results:

- Presentation tests: 109 passed.
- Infrastructure tests: 82 passed, 1 skipped.
- Full build: passed, 0 warnings/errors.
- Opt-in WPF smoke tests: 2 passed.
- Full default solution tests: 525 passed, 3 skipped.

### Phase 9.1 context

The owner asked for current MB/s, average speed for the last minute, and estimated time to
completion. After reviewing `docs/AegisSync-Performance-Evaluation-Design.md`, the design direction
is:

- keep progress/ETA calculation in Application/master-service code, not WPF;
- add throttled live byte sampling from copy/hash loops;
- keep high-frequency per-buffer samples out of append-only action-event logs;
- expose a UI-neutral progress snapshot through master status/control surfaces;
- display current MB/s, rolling one-minute MB/s, cautious ETA, and honest `estimating...` states;
- separate copy and endpoint verification work, including endpoint-side verification byte samples,
  while keeping thin-sample estimates visibly lower confidence.

`docs/AegisSync-Performance-Evaluation-Design.md` and `docs/AegisSync-ImplementationPlan.md` already
contain Phase 9.1 guidance and acceptance criteria.

### Known risks / open questions

- Phase 9.1 must not make WPF parse action-event message strings to infer byte progress.
- ETA must avoid false precision. Prefer `estimating...` or low-confidence text until enough
  samples exist.
- In-flight byte sampling should be throttled and compact; it should not write one JSONL event per
  buffer.
- Endpoint verification ETA should stay lower confidence until enough live hash samples or
  completed-action timings exist.
- The WPF layout has had substantial manual testing through screenshots and interactive feedback,
  but new progress/ETA widgets should still be checked at small and large window sizes.

### Recommended first step in the next thread

Start by reading this handoff and the required docs below, then run:

```powershell
git status --short
git diff --stat
```

For future progress/ETA maintenance, inspect the current run-status/event/progress paths:

- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
- `src/AegisSync.Application/Services/MasterJobRecoveryService.cs`
- `src/AegisSync.Infrastructure/Jobs/FileSystemJobStore.cs`
- `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
- `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
- WPF run details views under `src/AegisSync.Presentation.Wpf/Views/`

For Phase 9.2, start from the preflight and execution-ordering docs instead of changing progress
logic first.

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

Immediate next step: follow the restart handoff section above. If the owner wants to continue the
planned path, implement Phase 9.2 destination-space preflight safety, then Phase 9.3 bounded
concurrent staged execution.

After Phase 9.2/9.3, return to the planned hardening path: Phase 10 quarantine/rename-incoming
policies, then right-to-left, baseline/two-way, and operational hardening.

## Session completion checklist

When ending a session, update this file if any of these changed:

- architecture decisions;
- implementation progress;
- test status;
- known risks;
- next recommended task;
- documentation filenames or structure.
