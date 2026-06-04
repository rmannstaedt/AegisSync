# AegisSync Progress Context

## Current state

AegisSync is implemented through Phase 9.2 hard destination-space safety for the current copy-plan
surface, plus the Orchestrator + two Endpoint topology refactor. The local verified one-way engine,
staged orchestrator/endpoint protocol, job-level resume, HTTP control channel, WPF control surface,
durable wizard tasks, combined multi-pair plan review, deep verification, and live progress/ETA are
all present. The CLI, console-runnable `AegisSync.Service`, `AegisSync.Service.Endpoint` Visual
Studio endpoint launch helper, `AegisSync.Presentation` ViewModels, and WPF executable remain active
surfaces.

Recent code-review hardening is also in the current tree:

- Staged execution proves the reviewed plan checksum before copy/finalization and fails on source
  drift or plan checksum mismatch.
- Invalid plan action `approval` values and invalid profile enum values fail closed.
- `JobStatus.Failed` is a real terminal state for automatic safety/action failures; user-selected
  `Ignore` actions do not fail a job.
- Case-only path conflicts are represented as ignored `Report` actions with
  `ActionReason.NameConflict`, visible in plan review with the grey skip marker.
- Preflight checks destination free space through the nearest existing parent/root even when the
  destination folder does not exist.
- Destination-space proof is a hard Application-owned gate before CLI `execute` or orchestrator submit
  processing creates runnable copy work. It models staging peaks, the configured post-step buffer
  (1 MB by default),
  ignored/non-copy actions, shrinking overwrites, and nearest-existing-parent probing. Missing
  source sizes, unreadable free space, insufficient projected space, or safety that requires
  currently unsupported action reordering blocks the run.
- Failed file-based submissions become either a normal failed job artifact or a durable
  `failed-submissions/<timestamp-safe-id>/failure.json` record.
- `FileSystemReader` streams directory traversal from live enumerators instead of materializing
  each directory level. This affects scan/manifest-driven workflows such as review/preflight input
  generation and deep verification; it is not the copy loop itself.
- CLI `execute` persists `job.json` as `Running` and then as the terminal outcome.
- WPF `Clear setup` previews exact setup-data artifacts before removal, supports selected/all
  clearing, explains application effects, blocks active wizard-task cleanup, auto-refreshes after
  clearing, and does not remove source or destination folders. AegisSync-created setup roots can
  carry `.aegissync-owned-root.json`; valid matching markers allow empty owned roots to be deleted
  after cleanup, while malformed markers and unrecognized leftovers keep roots in place. Valid
  markers are preserved when unrecognized leftovers keep a root, so future cleanup can still prove
  ownership.
- Wizard-task cleanup garbage-collects unreferenced scratch manifests/plans while preserving plans
  referenced by pending, claimed, or failed submit records.
- The setup-data reset ownership implementation plan completed on 2026-06-01 and was moved to
  `.ai/implementation-plans/completed/2026-05-31-setup-data-reset-ownership-plan.updated-v2.md`.
- Plan-review presentation decomposition completed on 2026-06-02. `PlanReviewStepViewModel`
  remains the Presentation state/command orchestrator, while filtering, reason options, tree
  construction, row-selection keys, display formatting, and safety-warning text projection live as
  internal helpers under `src/AegisSync.Presentation/ViewModels/PlanReview/`. These helpers are
  display/projection-only and do not own Application/orchestrator sync policy.
- The Orchestrator + two Endpoint topology refactor introduced the preferred `--role orchestrator`
  service role, `--orchestrator-url` WPF option, `aegissync orchestrator stage-file/read-result`
  command namespace, FIREBIRD and AEGIS endpoint launch profiles, endpoint preparation contracts,
  validated endpoint manifest import, and endpoint-symmetric execution contracts. The service host
  now uses endpoint-symmetric execution as primary when both `firebird` and `aegis` endpoint roots
  are configured. `master` remains a compatibility alias for service, CLI, HTTP/class-name, and
  ready-marker surfaces.

The repository was clean at the start of the 2026-06-03 documentation refresh.

## Implemented Phases

- **Phase 0-3** — Solution skeleton, domain primitives, streaming scan/hash, fast/checksum compare,
  one-way plan generation, profiles, preflight, local verified execution, durable job state, and
  Markdown/JSON reports.
- **Phase 4-5** — Staged payloads, ready markers, endpoint processing, whole-plan staged
  execution, endpoint result/failure artifacts, and endpoint drain loop.
- **Phase 6** — Console-runnable orchestrator/endpoint service host, file-based submit queue, CLI
  `submit`, and CLI `status`.
- **Phase 7** — Job-level resume, orchestrator/master compatibility recovery/reconciliation, endpoint recovery, abandoned
  records, and `abandoned list/show`.
- **Phase 8/8.1/8.5** — WPF control surface, loopback HTTP control channel, profile/job editing,
  durable wizard scan/preflight/plan tasks, per-file approval, grouped multi-pair submission, and
  pause/resume/cancel.
- **Phase 8.6** — HMAC ready-marker trust, optional restricted-path mode, pairing status in the UI,
  and suspicious overwrite/new-extension guard coverage.
- **Phase 8.7** — Combined run-level, folder-structured plan review across all enabled folder
  pairs with filters, tree/grouped modes, detached review, details, approval persistence, and one
  final `Run` command. The plan-review Presentation implementation is decomposed into focused
  internal helpers under `ViewModels/PlanReview/` while the view model keeps WPF-facing state,
  observable collections, and commands.
- **Phase 9** — Deep verification from CLI and WPF, writing Markdown/JSON audit reports through a
  durable orchestrator-owned wizard task.
- **Phase 9.1** — Application/orchestrator-owned live copy and verification progress snapshots,
  current and last-minute MB/s, cautious sequential ETA with confidence/ranges, paused ETA display,
  and WPF formatting/display.
- **Phase 9.2** — Application-owned destination-space proof before preflight/execution for current
  copy plans, including staging peaks, the configured post-step buffer (1 MB by default), ignored/non-copy actions,
  shrinking overwrites, nearest-existing-parent probing, and hard CLI/orchestrator execution blocking
  when proof fails or would require reordered execution.
- **Endpoint-symmetric primary execution** — the service host composes the file-based endpoint-work
  client plus endpoint-coordinated executor as primary when both `firebird` and `aegis` endpoint job
  roots are configured. Compatibility ready-marker staged execution remains available when only the
  singular `--endpoint-jobs` root is configured.

## Current UI Surface

- The visible desktop shell is centered on the Jobs hub rather than a left navigation rail.
- Jobs lists saved named job definitions quickly, then loads definition details, run history, and
  wizard task context in the background.
- A selected job exposes `Run`, `Deep verify`, `Edit`, `Copy`, and `Delete`.
- Run details show progress counts, copy/verify bytes, current and last-minute throughput, cautious
  ETA, latest activity, primary run/review commands, secondary artifact actions, and per-file event
  rows that tail live activity for running jobs.
- Run details can be detached. A detached window stays pinned to the selected run snapshot instead
  of changing when another job/run is selected. Embedded and detached run details now expose both
  `Run details` and `Review plan`; the former shows live/retained execution detail and the latter
  opens the retained submitted plan. Technical artifact commands are grouped behind `More` as
  `Open artifact folder(s)`, `Open report` / `Open report folder`, and `Preparation tasks`.
- In the focused named-job run shell, closing the main window from Stage 1/Prepare, Stage 2/Plan
  review, Stage 3/Run details, or a retained submitted-run view navigates back to Jobs instead of
  exiting the UI. Closing from Jobs still exits normally.
- Wizard task and report list ViewModels/views still exist, but they are supporting/contextual
  surfaces rather than the primary left-pane navigation model.
- Runtime details exposes `Clear setup` for explicit previewed cleanup of submit queue records,
  job/run history, scratch artifacts, endpoint job/result artifacts, saved profiles, and
  deep-verification reports, including marker-proven empty owned-root removal.
- The gear menu exposes `Configuration` for orchestrator runtime safety policy. It edits suspicious-plan
  thresholds and the destination free-space buffer through the orchestrator HTTP control channel, so WPF
  plan-review warnings and orchestrator submission blocking use the same values. Suspicious-plan guard
  fields use `0` as the explicit disable value for that guard/threshold; the destination buffer uses
  `0` for no extra buffer while space proof still runs.

## CLI Surface Today

User-facing CLI reference: `docs/AegisSync-CliReference.md`.

- `scan`, `inspect-file`
- `compare`, `plan`
- `profile new|show|validate`, `preflight`
- `verify --mode deep-all`
- `execute --mode local|staged`, `report`
- `orchestrator stage-file`, `orchestrator read-result` (`master ...` aliases remain compatible)
- `endpoint process-once`, `endpoint run`
- `submit`, `status`
- `abandoned list`, `abandoned show`

## Not Yet Implemented

- **Remaining Phase 9.2 execution-order polish** — current execution preserves reviewed action
  order. Plans that can be safe only by reordering approved space-releasing work are blocked until
  a reviewable/applied reordered schedule exists. Delete/quarantine/rename space-release handling
  awaits those action phases.
- **Phase 9.3 bounded concurrent staged execution** — current staged execution is sequential and
  waits for endpoint verification/finalization before starting the next copy. Pipelined copy/verify
  concurrency and pipelined ETA remain planned.
- **Fully remote endpoint-preparation transport** — run-level preparation now uses endpoint
  preparation contracts, validates endpoint manifest results, and can represent allowed missing
  right roots as empty manifests. The current service-host path still uses the accepted local
  adapter shape; durable file-based endpoint-preparation work transport remains a follow-on slice.
- **Advanced plan-review polish** — click-to-drill folder summaries, column customization,
  pinned/richer hover cards, and future action categories as later phases add quarantine,
  right-to-left, and two-way conflict choices.
- **Remaining hardening phases** — quarantine/rename-incoming, right-to-left, baseline/two-way, and
  operational hardening.
- **Orchestrator-side stale-payload reaper** — deferred until Phase 11 reverse-direction staging because
  the current FIREBIRD-to-AEGIS direction stages on the endpoint side.

## Recommended Next Focus

Continue the planned path:

1. Active implementation plans in `.ai/implementation-plans/active/`.
2. Remaining Phase 9.2 execution-order polish for reorder-required space-constrained plans.
3. Phase 9.3 bounded concurrent staged execution.
4. Phase 10 quarantine/rename-incoming policies.
5. Phase 11 right-to-left, Phase 12 baseline, Phase 13 two-way, and Phase 14 operational hardening.

Keep one narrow phase correct, buildable, and tested before moving on.

Implementation planning currently has two layers: the short `.ai/implementation-plans/active/`
runner plans for immediate staged work, and the longer durable roadmap in
`docs/AegisSync-ImplementationPlan.md`. Treat the active runner plans as near-term execution
guidance, not as a replacement for the full roadmap.

Current active runner plans:

- None at this handoff.
- The endpoint-symmetric primary-path plan completed on 2026-06-04 and was moved to
  `.ai/implementation-plans/completed/2026-06-04-endpoint-symmetric-execution-primary-path-plan.md`.
- The Orchestrator + two Endpoint topology plan completed on 2026-06-04 and was moved to
  `.ai/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`.

## Solution Layout

```text
src/
  AegisSync.Domain/                  net10.0
  AegisSync.Application/             net10.0
  AegisSync.Infrastructure/          net10.0
  AegisSync.Cli/                     net10.0
  AegisSync.Service/                 net10.0 (Web)
  AegisSync.Service.Endpoint/        net10.0 (Visual Studio endpoint launch helper)
  AegisSync.Presentation/            net10.0
  AegisSync.Presentation.Wpf/        net10.0-windows

tests/
  AegisSync.Domain.Tests/
  AegisSync.Application.Tests/
  AegisSync.Infrastructure.Tests/
  AegisSync.Presentation.Tests/
  AegisSync.Presentation.Wpf.Tests/
  AegisSync.Service.Tests/
```

## Build/Test Commands

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
```

If the .NET 10 SDK is unavailable, report that clearly. Do not retarget or downgrade to make a
local build pass.
