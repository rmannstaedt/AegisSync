# AegisSync Handoff

## Purpose

Use this file to continue work in a later AI-assisted session. Keep it current when substantial
design, implementation, documentation, or safety context changes occur.

## Project Summary

AegisSync is a Windows-based verified file synchronization system for controlled synchronization
between local and networked machines. Its initial target is FIREBIRD-to-AEGIS synchronization of
large multi-terabyte file sets with endpoint-local verification.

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

## Restart Handoff — 2026-06-03

Treat the current worktree and repository docs as the source of truth. The latest completed
implementation cycles moved the setup-data reset ownership plan, the staged execution scheduling
boundaries plan, and the plan-review Presentation decomposition plan to
`.ai/implementation-plans/completed/`. The plan-review Presentation decomposition was completed on
2026-06-02 and is currently in user testing. Run `git status --short` at the start of the next
session and preserve any user test changes.

Current implementation state:

- Implemented through Phase 9.2 hard destination-space safety for the current copy-plan surface.
- The WPF visible shell is now centered on the Jobs hub; the old left navigation rail is no longer
  the primary UI model.
- Jobs load quickly with an initial loading state, then populate run/details/task context in staged
  background refreshes.
- Run details show live per-file rows, copy/verify bytes, current and last-minute throughput,
  cautious sequential ETA, and paused ETA markers.
- Run details can be detached into windows pinned to the selected run snapshot.
- Embedded and detached Run details surfaces expose both `Run details` and `Review plan`. `Run
  details` opens live or retained execution detail; `Review plan` opens the retained submitted plan
  so the user can inspect which files/folders were selected. Technical artifact commands are now
  grouped behind a `More` menu as `Open artifact folder(s)`, `Open report` / `Open report folder`,
  and `Preparation tasks`.
- In the focused named-job run shell, closing the main window from Stage 1/Prepare, Stage 2/Plan
  review, Stage 3/Run details, or a retained submitted-run view navigates back to Jobs instead of
  exiting the UI. Closing from Jobs still closes the app normally.
- Deep verification is master-service owned, available from CLI and WPF, and writes Markdown/JSON
  reports.
- Reports include clear summaries plus per-action detail including expected/actual hashes. Cancelled
  jobs can still produce reports for actions that reached durable states.

Recent safety/code-review hardening now in the tree:

- Staged execution proves the reviewed plan checksum before copy/finalization and fails the job on
  source drift or plan checksum mismatch.
- Invalid plan action `approval` values and invalid profile enum values fail closed.
- `JobStatus.Failed` is a first-class terminal state for automatic safety/action failures.
- Case-only path conflicts become ignored `Report` actions with `ActionReason.NameConflict`.
- Preflight checks destination volume free space through the nearest existing parent/root when the
  configured destination folder does not exist.
- Destination-space proof is a hard Application-owned gate before CLI `execute` or master submit
  processing creates runnable copy work. It models staging peaks, the configured post-step buffer
  (1 MB by default), ignored/non-copy actions, shrinking overwrites, and nearest-existing-parent probing. Missing
  source sizes, unreadable free space, insufficient projected space, or safety that requires
  currently unsupported action reordering blocks the run.
- Failed file-based submissions become normal failed job artifacts when safe/readable, or
  `failed-submissions/<timestamp-safe-id>/failure.json` records when unsafe/unreadable.
- `FileSystemReader` streams scan/deep-verification enumeration and no longer materializes each
  directory level before yielding entries.
- CLI `execute` updates `job.json` to `Running` and then to the terminal outcome.
- WPF `Clear setup` is Application-policy backed, previews exact setup-data artifacts, supports
  selected/all clearing, explains application effects, blocks active wizard-task cleanup,
  auto-refreshes after clearing, and excludes source/destination folders. AegisSync-created setup
  roots can carry `.aegissync-owned-root.json`; valid matching markers allow empty owned roots to
  be deleted after cleanup, while malformed markers and unrecognized leftovers keep roots in place.
  Valid markers are preserved when unrecognized leftovers keep a root so future cleanup can still
  prove ownership.
- WPF `Configuration` edits master runtime safety policy through the HTTP control channel.
  Suspicious-plan guard fields use `0` as the explicit disable value for that guard/threshold; the
  destination-space buffer uses `0` for no extra buffer while destination-space proof still runs.
- Plan-review Presentation code is now decomposed: `PlanReviewStepViewModel` owns WPF-facing state,
  observable collections, commands, and binding stability, while internal helpers under
  `src/AegisSync.Presentation/ViewModels/PlanReview/` own filtering, reason options, tree
  construction, selection keys, display text, and safety-warning projection from existing
  Application/master facts. Do not move sync or safety policy into these helpers.
- `AegisSync.Service.Endpoint` is a Visual Studio endpoint launch helper used by
  `AegisSync.slnLaunch` to start a second service process with endpoint arguments. It links the
  shared service-host sources and is not a separate production endpoint architecture.

Recent planning/context work now in the tree:

- `.ai/skills/plan-runner.md` exists and should be used for staged active plans.
- `AGENTS.md`, `docs/PROJECT-GUIDE.md`, and related `.ai` context now point agents toward active
  implementation plans and the runner process.
- Active implementation plans exist under `.ai/implementation-plans/active/`:
  - `2026-05-31-live-progress-projection-plan.md`
  - `2026-06-03-master-endpoint-preparation-parallelization-plan.md`
- Completed implementation plans exist under `.ai/implementation-plans/completed/`:
  - `2026-05-31-setup-data-reset-ownership-plan.updated-v2.md`
  - `2026-05-31-staged-execution-scheduling-boundaries-plan.md`
  - `2026-05-31-plan-review-presentation-decomposition-plan.md`
- The setup-data reset ownership plan completed Stages 1-6 on 2026-06-01. Code review resolved
  marker preservation for kept owned roots; documentation was aligned; architecture review found no
  blocking drift.
- The implementation plan structure is intentionally two-layered: short `.ai/implementation-plans/`
  runner plans for immediate staged work, and the longer durable roadmap in
  `docs/AegisSync-ImplementationPlan.md`.
- Active plans may start with behavior-preserving characterization/design stages; read the selected
  active plan file before implementation.

## Current Recommended Next Step

Start by reading the active plans in `.ai/implementation-plans/active/` and confirming whether the
user wants to run one. Use `.ai/skills/plan-runner.md`; do not run multiple active plans without
explicit approval.

Current active plan candidates are the live progress projection plan if progress polling cost or
Phase 9.3 readiness is the priority, and the master/endpoint preparation parallelization plan if
Stage 1 scan/hash topology is the priority.

If no active plan is selected, the next product slice is Phase 9.3:

1. Add durable scheduler-side in-flight state for pipelined staged execution.
2. Keep one ordered operation/staging track and one ordered endpoint validation/finalization track.
3. Preserve approved plan order in reports with one derived action status column.
4. Add destination-space back-pressure before dispatching more staged payloads.

Remaining Phase 9.2 polish is to expose/apply a reviewable reordered schedule for plans that can
be safe only after approved space-releasing work. Until then, such plans are blocked. ETA should
remain sequential until the Phase 9.3 execution model changes.

## Must-Read Files For Code Work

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
- relevant `.ai/standards/*`

For remaining Phase 9.2 or Phase 9.3 execution scheduling work, start with:

- `src/AegisSync.Application/Services/DestinationSpaceScheduler.cs`
- `src/AegisSync.Application/Services/StagedExecutionScheduler.cs`
- `src/AegisSync.Application/Services/PreflightService.cs`
- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
- `src/AegisSync.Application/Services/MasterPlanSubmissionService.cs`
- `src/AegisSync.Domain` plan/action/job models
- existing Application and Service tests around preflight, staged execution, submit, and job status

For Phase 9.3 progress/ETA work, also inspect:

- `docs/AegisSync-Performance-Evaluation-Design.md`
- `src/AegisSync.Application/Services/JobExecutionProgressCalculator.cs`
- `src/AegisSync.Application/Services/JobPauseController.cs`
- `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
- `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`

For Jobs/run-flow UI behavior, also inspect:

- `src/AegisSync.Presentation/ViewModels/MainWindowViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/JobsListViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
- `src/AegisSync.Presentation.Wpf/MainWindow.xaml.cs`
- `src/AegisSync.Presentation.Wpf/Views/JobsView.xaml`
- `src/AegisSync.Presentation.Wpf/Views/RunDetailsView.xaml`

## Critical Invariants

- Copy completion alone is not proof of success.
- Sync plans are generated and reviewed before execution.
- UI controls and observes; services execute long-running work.
- Durable wizard preparation work is master-owned, filesystem-path safe, cancellable, and drained
  on master-service shutdown.
- Modified/new files are checksum-verified by default.
- Staged execution must prove the reviewed plan checksum before trusting copied bytes.
- Staged execution must prove destination-space safety before creating runnable copy work.
- Endpoint services verify staged payloads locally before finalization.
- Ready markers are written only after payload copy is complete and closed.
- Endpoint work is authorized by trusted-pair ready-marker signatures in the service-host topology.
- Optional restricted-path mode may constrain endpoint roots when enabled.
- Destructive operations are valid only when explicitly planned and accepted.
- Suspicious mass overwrite/delete/extension-change plans must be blocked or escalated before
  execution.
- Invalid safety-affecting artifacts fail closed.
- Failed submit claims do not stay in the active queue indefinitely.
- Endpoint services do not execute arbitrary remote commands.
- Two-way sync requires baseline state.

## Verification Status

The recent implementation cycles ran focused tests and full solution verification. Commands run
during the recent implementation cycle included:

```powershell
git status --short
git diff --stat
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
git diff --check
dotnet test AegisSync.slnx -nodeReuse:false
```

The final solution test passed for Domain, Application, Infrastructure, Presentation, and Service
tests; the WPF smoke tests were skipped by their default environment gate. CLI tests were run
separately and passed.

## Session Completion Checklist

When ending a session, update this file if any of these changed:

- architecture decisions;
- implementation progress;
- test status;
- known risks;
- next recommended task;
- documentation filenames or structure.
