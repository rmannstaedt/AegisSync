# AegisSync Staged Implementation Plan

## 1. Purpose of this document

This document is the active project steering plan. It answers:

- What is implemented now?
- What remains outstanding?
- What should the next implementation phases prove?
- Which safety and architecture constraints shape the work?

Historical phase detail is intentionally collapsed. Completed phase implementation notes remain
recoverable from git history and completed implementation-plan records, while this document stays
focused on current and future work.

Current steering update, 2026-06-04:

- The Orchestrator + two Endpoint topology refactor is implemented and completed under
  `.ai/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`.
- The service host now exposes `orchestrator` and `endpoint` roles. `master` remains a compatibility
  alias for current CLI, service, HTTP/class-name, and ready-marker surfaces.
- The refactor introduced FIREBIRD/AEGIS endpoint launch profiles, endpoint preparation contracts,
  validated endpoint manifest import, endpoint-symmetric execution contracts, and endpoint-symmetric
  service-host execution when both endpoint job roots are configured. Compatibility ready-marker
  staged execution remains available when only `--endpoint-jobs` is configured.
- Older active plans for master/endpoint preparation parallelization and live-progress projection
  were moved to `superseded/`; carry forward only their useful characterization/projection notes.

## 2. Guiding strategy

Build AegisSync in small, deliverable-oriented slices. Each phase should produce a buildable,
runnable, user-testable capability that automated tests defend.

Strategy:

1. Preserve the verified one-way synchronization core before expanding sync modes.
2. Keep the WPF UI as a control surface; long-running work stays in the Orchestrator and Endpoint
   services.
3. Build future preparation, progress, and execution scheduling work on the Orchestrator + two
   Endpoint topology instead of adding new master-specific behavior.
4. Preserve the split of the former FIREBIRD master role into:
   - an Orchestrator that owns policy, approvals, durable job state, safety gates, progress
     aggregation, recovery, and reports;
   - a FIREBIRD Endpoint that owns FIREBIRD-local file stats, enumeration, hashing, and source-side
     file work.
5. Keep both Endpoint workers narrow: trust checks, optional path restrictions, endpoint-local file
   operations, local verification/finalization where applicable, failed-payload handling, and
   result/progress artifacts.
6. Add advanced safety, scheduling, and sync modes only when their review/reporting surfaces are
   ready.

The first stable release target remains verified one-way synchronization with inspectable artifacts,
resume/recovery, explicit plan review, endpoint-local verification, and conservative cleanup.

## 3. Architectural principles preserved

- `AegisSync.Domain` has no dependencies on other solution projects.
- `AegisSync.Application` depends only on `AegisSync.Domain`.
- `AegisSync.Infrastructure` implements Application abstractions and depends on Application +
  Domain only.
- `AegisSync.Cli`, `AegisSync.Service`, and `AegisSync.Presentation.Wpf` are composition/host
  layers.
- `AegisSync.Presentation` contains ViewModels and presentation state and has no WPF dependencies.
- The WPF UI never performs transfer, hashing, verification, endpoint finalization, durable job
  execution, or resume logic.
- The current Orchestrator service owns approved job execution, transfer coordination, job state,
  resume, and coordination. The `master` role name remains a compatibility alias.
- The Orchestrator owns sync policy, approvals, durable job state, safety gates, progress
  aggregation, recovery, and reports.
- Endpoint services do not decide sync policy and must not execute arbitrary commands.
- Job-level resume is required. Interrupted individual file transfers may be redone from the
  beginning.
- Two-way synchronization is later-stage and requires durable baseline state.

## 4. Safety principles preserved

- No silent deletion.
- Destructive operations are allowed only when the selected sync/copy policy produces explicit
  planned actions and the user or automation policy accepts that plan.
- No arbitrary remote execution.
- Authoritative side is never modified in one-way sync.
- Copy completion alone is not proof of success.
- Checksums prove copied content.
- Destination files are staged first.
- Endpoint finalization happens only after destination-local checksum verification.
- Ready markers prevent hashing incomplete staged payloads.
- Suspicious high-volume change batches must be blocked or escalated before execution.
- Every run leaves inspectable artifacts: manifests, plans, action event logs, result files, and
  reports.
- File formats stay inspectable: JSON, JSON Lines, Markdown, and HTML where appropriate.
- Setup-data cleanup is explicit, previewed, conservative, and scoped to AegisSync-owned artifacts
  or configured owned roots.

## 5. Current implementation status

This table is the current status overlay on the staged plan. When the worktree is dirty, the
current worktree and `.ai/context/HANDOFF.md` may contain more recent local handoff details.

| Phase | Status | Verified implemented | Still outstanding |
|---|---|---|---|
| 0 | Implemented | Solution skeleton, `Directory.Build.props`, `AegisSync.slnx`, Domain test bootstrap. | None for this phase. |
| 1 | Implemented | `scan`, `inspect-file`, JSONL manifests, streaming SHA-256 hashing, scan progress/error records. | None for this phase. |
| 2 | Implemented | Fast/checksum compare, copy left-to-right plan generation, immutable JSON plans, no filesize-only mode. | None for this phase. |
| 3 | Implemented | Profiles, preflight, durable job store/event log, local verified execution, Markdown/JSON reports. | None for this phase. |
| 4 | Implemented | Single-file staged payloads, ready markers, endpoint processing, endpoint result artifacts; later hardening added signed markers and optional restricted-path policy. | None for this phase. |
| 5 | Implemented | Whole-plan staged execution, endpoint drain loop, per-action events, verification/failure report fields. | None for this phase. |
| 6 | Implemented | `AegisSync.Service` orchestrator/endpoint roles, `master` compatibility alias, file-based submit queue, `submit`, `status`, console-host smoke coverage. | Windows-service installation remains Phase 14. |
| 7 | Implemented in compatibility path | Job-level resume, orchestrator/master compatibility recovery/reconciliation, endpoint recovery/abandoned records, abandoned CLI inspection. | Orchestrator-side stale staged-payload reaper is deferred until reverse-direction staging exists. |
| 8 | Implemented | WPF shell, Presentation ViewModels, loopback HTTP control channel, jobs/reports/job-definition surfaces, pause/resume/cancel. | Production deployment polish remains Phase 14. |
| 8.1 | Implemented | Wizard scan/plan/preflight/profile-backed definition endpoints and WPF wizard/definition editing integration. | Older synchronous endpoints remain for compatibility. |
| 8.5 | Implemented for current product surface | Durable wizard tasks, startup cleanup, task cancellation/status, per-file approval, grouped submission, retained task inspection, required named jobs, rerun-from-previous-job loading, safe task IDs, service-lifetime task draining, and reference-aware scratch cleanup. | Long-term report retention remains Phase 14. |
| 8.6 | Implemented for current product surface | HMAC ready-marker trust, optional restricted-path mode, pairing status in UI health, suspicious overwrite/new-extension guards, and explicit WPF-reviewed safety approval for legitimate suspicious batches. | Delete-wave detection awaits explicit delete actions; scheduled-job-specific tests await a scheduler surface. |
| 8.7 | Implemented for current product surface | Combined run-level review, grouped-folder and folder-tree modes, detached large review, filters/search, explicit missing-side markers, explanatory hover text, keyboard navigation, selected-row details, and final run summary. | Advanced polish only: click-to-drill folder summary rows, column customization, pinned/richer hover cards, and future action categories. |
| 9 | Implemented | Deep verification service, CLI/WPF deep verification, durable wizard-task orchestration, Markdown/JSON deep-audit reports, focused tests, and opt-in large-sample performance-posture test. | No automatic remediation; repair planning remains later work. |
| 9.1 | Implemented for current product surface | Live copy and endpoint-verification byte sampling, UI-neutral progress snapshots, current and one-minute throughput, cautious structured ETA, paused ETA display, WPF execution display, and focused tests. | Historical performance storage, size buckets, anomaly detection, benchmark commands, and deeper report-level performance summaries remain later refinements. |
| 9.2 | Implemented for current copy-action safety | Application-owned destination-space proof runs in preflight, CLI `execute`, and master submit processing. It models per-volume staging peaks, the configured post-step free-space buffer (1 MB by default), ignored/non-copy actions, shrinking overwrites, and nearest-existing-parent probing for destinations that do not yet exist. | Execution still preserves reviewed action order. Plans that are safe only if actions are reordered are blocked until reordered execution can be reviewed and applied. Delete/quarantine/rename space-release cases await those action phases. |
| 9.3 | Outstanding, ready to revisit after topology refactor closure | Current execution is sequential and waits for endpoint verification/finalization before starting the next copy. Endpoint-symmetric service-host execution is now the primary path when both endpoint roots are configured. | Integrate bounded execution through Orchestrator-owned scheduling and endpoint-symmetric contracts, not the old master-overlap model. |
| 10 | Outstanding | Preparatory policy enums exist. | Quarantine execution, rename-incoming execution, CLI/WPF controls, reports, and tests. |
| 10.5 | Outstanding | `DeletePolicy` has forward-compatible values, but copy/update, audit/report, and mirror cleanup semantics are not cleanly separated yet. | Add Mirror left to right planning, reviewed destination-only cleanup actions, execution, reports, UI/CLI controls, and tests; align copy left-to-right so destination-only items are outside normal run work. |
| 11 | Outstanding | `SyncMode.OneWayRightToLeft` exists as a schema value and unsupported modes are rejected. | Right-to-left planner/executors, CLI/WPF option, reverse-direction staged support, and tests. |
| 12 | Outstanding | No durable baseline implementation found. | Baseline schema/store, init/show/update flows, CLI/WPF surface, and tests. |
| 13 | Outstanding | `SyncMode.TwoWay`, conflict policy, and directional approval values exist as forward-compatible schema hooks. | Two-way planner/executor, conflict records/resolution UI, baseline use, reports, and tests. |
| 14 | Outstanding with partial prerequisites | Console service host, pairing-key helpers, launch profiles, WPF report list/open commands, and setup-data cleanup primitives exist. | Windows-service installation, generated endpoint setup/pairing bundles, ACL/service-account hardening, throttling/low-priority I/O, retention policy, report-history polish, installer/bootstrap tests. |

## 6. Current outstanding action order

1. Start the next Phase 9.3 execution-integration plan only after explicit user approval.
2. Keep deferred Phase 8.6 safety follow-ups queued until prerequisite surfaces exist:
   delete-wave detection and scheduled-job guard coverage.
3. Finish remaining Phase 9.2 execution-order polish as Orchestrator-owned work: expose and apply
   a reviewable reordered schedule for plans that require approved space-releasing work before
   later copies.
4. Revisit Phase 9.3 bounded staged execution using the Orchestrator-owned scheduler and the
   endpoint-symmetric execution contracts introduced by the topology refactor.
5. Implement Phase 10 quarantine and rename-incoming execution paths, CLI/WPF controls, reports,
   and tests.
6. Implement Phase 10.5 Mirror left to right so destination-only files/folders can be explicitly
   cleaned up without waiting for two-way sync.
7. Implement Phase 11 one-way right-to-left planning and execution.
8. Implement Phase 12 durable baseline state for future two-way sync.
9. Implement Phase 13 two-way planning, conflict review, execution, and reports.
10. Complete Phase 14 operational hardening, including Windows-service installation, generated
   endpoint setup/pairing bundles, ACL/service-account hardening, throttling, retention, and
   report-history polish.

## 7. Completed phase summary

Older completed phases are summarized here so the active plan remains readable.

| Phase | Delivered capability | Current durable source of truth |
|---|---|---|
| 0-3 | Local verified one-way sync foundation: scan, compare, plan, preflight, local execute, reports. | `docs/AegisSync-Design.md`, `docs/AegisSync-CliReference.md`, numbered rules. |
| 4-7 | Staged master/endpoint transfer, ready markers, endpoint result artifacts, service hosts, job-level resume/recovery. | `docs/AegisSync-SystemArchitecture.md`, `docs/AegisSync-ResumeRecoveryDesign.md`, safety rules. |
| 8-8.1 | WPF control surface and loopback master HTTP channel for profiles, run preparation, plan generation, job status, and reports. | `docs/AegisSync-UIBehaviour.md`, `docs/AegisSync-CliReference.md`, `docs/AegisSync-SystemArchitecture.md`. |
| 8.5 | Durable wizard tasks, task cleanup, grouped submission, and retained task inspection. | `docs/AegisSync-UIBehaviour.md`, `docs/AegisSync-CliReference.md`, `docs/PROJECT-GUIDE.md`. |
| 8.6 | Endpoint trust, optional restricted paths, and suspicious-batch guards. | `docs/AegisSync-SafetyRequirements.md`, `docs/AegisSync-SystemArchitecture.md`. |
| 8.7 | Combined folder-structured plan review and one user-facing reviewed `Run` command. | `docs/AegisSync-UIBehaviour.md`, `docs/AegisSync-UIConcept.md`. |
| 9 | Deep verification from CLI and WPF. | `docs/AegisSync-CliReference.md`, `docs/AegisSync-Requirements.md`. |
| 9.1 | Live progress, throughput, and cautious ETA. | `docs/AegisSync-Performance-Evaluation-Design.md`, `docs/AegisSync-UIBehaviour.md`. |

## 8. Phase 9.2 - Destination-space preflight safety and execution ordering

Status: implemented for current one-way copy-action safety. Preflight, CLI `execute`, and master
submit processing now use an Application-owned `DestinationSpaceScheduler` as a hard gate before
runnable work is created. The proof accounts for destination-volume staging peaks, the configured
post-step free-space buffer (1 MB by default), ignored/non-copy actions, shrinking overwrites,
and nearest-existing-parent probing when the configured destination folder does not exist.

The current executor still preserves the reviewed action order. If a plan can be proved safe only
by changing action order, AegisSync blocks the run instead of silently reordering it. Applying a
reviewable reordered schedule remains follow-up work.

### Purpose

Prevent AegisSync from starting a run that cannot safely fit on the affected destination volume.
The check must account for staging peaks, not only net final size, and must preserve at least a
configured free-space buffer after every scheduled step. When space is tight, the Orchestrator may
choose a safe execution order, but it must never invent destructive work or treat report-only files
as deletions.

### Engineering work

- Keep the Application-owned destination-space scheduler as the only policy owner for
  destination-volume proof.
- Keep the filesystem/application boundary narrow: Infrastructure reports available free bytes;
  Domain and Presentation do not own OS-specific volume logic.
- Continue computing peak required space for destination-volume staging. An overwrite that replaces
  a 10 GB destination file with a 9 GB source still needs room to stage the 9 GB payload while the
  existing destination file remains in place.
- Continue requiring at least the configured free-space buffer after each simulated step, not
  merely after the final run state.
- Treat space-releasing work conservatively:
  - only explicit approved destination-side delete actions may release space;
  - report-only/audit actions and default/no-delete policy outputs do not release space;
  - quarantine or rename-incoming actions release space only if their approved destination moves
    actually leave the constrained volume;
  - shrinking overwrites may improve later free space only after their staged payload has been
    copied, verified, and finalized.
- Add a reviewable Application/Orchestrator execution-order surface for space-constrained runs.
  A safe ordering is: explicit approved destination deletes first; then verified shrinking
  overwrites; then copies and growing overwrites; then non-space-affecting work. Until this order
  can be shown and applied deterministically, reorder-required plans remain blocked.

### User-testable deliverable

Before execution, a reviewed run with insufficient destination space, unknown required source size,
unreadable destination free space, or reorder-required safety is blocked with an explanation of the
affected volume/action and missing proof.

### Manual test procedure

1. Create a destination volume or test share with constrained free space.
2. Prepare a reviewed run whose staged payload peak cannot fit.
3. Confirm preflight blocks the run and identifies the affected volume and missing space.
4. Add a reviewed plan with explicit approved space-releasing work when available.
5. Confirm only explicit approved delete/shrink work is counted as releasing space.
6. Confirm report-only/audit target-only files are not counted as freeable space.

### Automated tests

- Application tests for peak staging pressure, 1 MB buffer, multi-volume plans, shrinking
  overwrites, and report-only/audit target-only files.
- Infrastructure tests for volume/free-space abstraction behavior.
- Service/Presentation tests proving blocked plans surface clear messages and cannot be submitted.

### Exit criteria

- AegisSync can prove or reject destination-space safety before execution.
- The proof accounts for staging peaks and preserves the 1 MB buffer after every simulated step.
- Reorder-required plans are blocked until execution ordering is Application/Orchestrator-owned,
  reviewable, and inspectable.

## 9. Phase 9.3 - Bounded concurrent staged execution

Status: outstanding and rescoped by the active Orchestrator + two Endpoint topology refactor. The
current master executor processes approved staged actions sequentially and waits for endpoint
verification/finalization before starting the next copy. Do not implement the older model of merely
overlapping master copy work with endpoint verification until the Orchestrator and endpoint-symmetric
execution contracts are defined.

### Purpose

Improve throughput after the topology split by allowing endpoint-local work to overlap safely while
the Orchestrator owns durable scheduling, progress aggregation, safety gates, pause/cancel/resume,
and recovery. The eventual design should let source-side endpoint work and destination-side
verification/finalization overlap without weakening destination-space accounting or checksum proof.

### Engineering work

- Complete the Orchestrator + two Endpoint topology refactor first.
- Add an Application/Orchestrator scheduler with a bounded number of in-flight endpoint work items.
- Preserve Phase 9.2 peak-space constraints while multiple staged payloads exist.
- Keep state transitions durable and replayable from existing job/event artifacts.
- Ensure pause, resume, cancel, and restart recovery do not orphan work or duplicate finalized
  actions.
- Update progress/ETA to use the pipelined model described in
  `docs/AegisSync-Performance-Evaluation-Design.md`.

### User-testable deliverable

In a multi-file staged run, Orchestrator-owned scheduling can keep bounded endpoint work in flight
while destination-local verification/finalization remains the proof of success, with coherent
progress/ETA.

### Automated tests

- Scheduler tests for bounded concurrency, cancellation, restart recovery, and state replay.
- Tests proving Phase 9.2 peak-space constraints still hold with concurrent staged payloads.
- Service/Presentation tests for progress snapshots under pipelined execution.

### Exit criteria

- Multi-file staged runs can overlap endpoint-local source/transfer work and destination
  verification/finalization under Orchestrator-owned scheduling.
- The in-flight scheduler is bounded, deterministic, restart-safe, and peak-space-aware.
- Pause, resume, cancel, and recovery remain explicit and inspectable.
- ETA and progress display reflect the pipelined execution model.

## 10. Phase 10 - Quarantine and rename-incoming policies

Status: outstanding. The domain contains preparatory policy values, but quarantine and
rename-incoming are not yet executable plan actions or user-facing CLI/WPF workflows.

### Purpose

Provide safer alternatives to deletion and ambiguous "keep both" wording.

### Engineering work

- Quarantine policy and folder structure that preserves original path (`BR-QUARANTINE-001`).
- Numbered-duplicate rename strategy (`Report (1).pdf`, etc.) with explicit wording
  (`BR-RENAME-001`).
- Planner/executor/report support for quarantine and rename-incoming actions.
- CLI/WPF controls and warnings for destructive or preservation choices.

### User-testable deliverable

The user can approve quarantine or rename-incoming actions from CLI/WPF, run them, and inspect
reports showing the exact original and final paths.

### Automated tests

- Planner/executor tests for quarantine and rename-incoming.
- Collision tests for numbered duplicate names.
- UI tests proving wording avoids ambiguous "keep both" labels.

### Exit criteria

- Quarantine and rename-incoming flows are executable from CLI and WPF.
- Reports preserve traceability for every moved or renamed item.

## 10.5. Phase 10.5 - Mirror left to right

Status: outstanding. The current executable product surface is copy/update oriented. `DeletePolicy`
contains forward-compatible values, but AegisSync does not yet expose a clear Mirror left to right
mode, does not execute destination-only cleanup actions, and still has documentation/code seams
where report-only destination extras are treated as normal one-way copy work.

### Purpose

Provide a user-facing one-way mirror mode where the left side is authoritative and the right side is
made to match it. This is not two-way synchronization and does not require baseline state.

### Engineering work

- Add explicit product terminology and schema support for "Mirror left to right" distinct from
  copy/update and two-way synchronization.
- Align pure Copy left-to-right so destination-only files/folders are outside normal run work and
  are not shown as ordinary report-only actions.
- Keep destination-only reporting available in verify/audit workflows where the information is
  the point of the operation.
- In Mirror left-to-right, plan destination-only files/folders as explicit cleanup actions instead
  of silently ignoring them.
- Support safe cleanup policies for destination-only items:
  - quarantine outside the mirrored destination tree when preservation is desired;
  - permanent delete only as an explicit advanced choice;
  - report/ignore where the user intentionally wants non-mirror behavior.
- Ensure every cleanup action is reviewable, skippable, reportable, and protected by suspicious
  delete-wave guards before execution.
- Teach destination-space proof that only approved cleanup actions may release space, and only at
  the point where the reviewed action order actually performs them.
- Add WPF and CLI controls that make the difference between "Copy left to right" and "Mirror left
  to right" unmistakable.

### User-testable deliverable

The user can choose Mirror left to right for a folder pair, review the exact destination-only
files/folders that will be quarantined or deleted, run the plan, and verify that the destination no
longer accumulates items that are absent from the source.

### Automated tests

- Planner tests for left-only copy, differing overwrite, same no-op, and right-only cleanup actions.
- Executor/staging tests for quarantine and explicit delete actions, including endpoint-backed
  destinations.
- Safety tests for suspicious delete waves, cleanup approval, and destination-space accounting.
- WPF/CLI tests proving mirror wording, cleanup review, skip behavior, and reports are clear.
- Tests proving pure copy/update mode does not surface destination-only items as normal run work.

### Exit criteria

- Mirror left to right is available only when destination cleanup planning and execution are complete.
- Left remains authoritative and is never modified.
- Copy left-to-right updates/adds source content but does not list or manage destination-only
  files/folders as normal run work.
- Destination-only files/folders are never removed silently; they appear as explicit reviewed
  cleanup actions.
- Reports list each cleanup action, original destination path, chosen policy, final outcome, and
  quarantine path where applicable.

## 11. Phase 11 - One-way right-to-left

Status: outstanding. `SyncMode.OneWayRightToLeft` exists as a forward-compatible schema value, but
the planner and executors reject unsupported modes.

### Purpose

Support verified one-way synchronization where the right side is authoritative.

### Engineering work

- Add right-to-left planner and executor support without duplicating policy logic unnecessarily.
- Ensure one-way authority rules protect the right side.
- Add reverse-direction staged transfer support, including staging/finalization rules.
- Add CLI/WPF option exposure only when the execution path is complete.

### User-testable deliverable

A reviewed right-to-left run can copy/replace files on the left side while preserving the right
side as authoritative.

### Automated tests

- Planner tests for right-to-left copy/update authority and ignored left-only extras.
- Execution/staging tests for reverse-direction transfer.
- UI/CLI tests proving unsupported partial modes are not exposed as runnable.

### Exit criteria

- Right-to-left sync works through reviewed plans, service execution, endpoint verification, and
  reports.
- One-way authority invariants remain protected.

## 12. Phase 12 - Baseline state for two-way sync

Status: outstanding. No durable baseline schema/store or CLI/WPF baseline workflow is implemented.

### Purpose

Create the durable state required to detect two-way changes safely.

### Engineering work

- Define baseline schema and storage location.
- Add baseline initialize/show/update flows.
- Update verification/reporting so baseline changes occur only after verified success.
- Add CLI/WPF surfaces for initialization and inspection.

### User-testable deliverable

The user can initialize and inspect baseline state for a folder pair without running two-way sync.

### Automated tests

- Baseline schema/store tests.
- Tests proving baseline updates only after verified successful actions.
- CLI/WPF tests for baseline initialization and inspection.

### Exit criteria

- Baseline state is durable, inspectable, and safe to use as a prerequisite for two-way planning.

## 13. Phase 13 - Two-way plan generation and execution

Status: outstanding. `SyncMode.TwoWay`, conflict policy, and directional approval values exist as
forward-compatible schema hooks, but two-way planning, conflict resolution, execution, and reports
are not implemented.

### Purpose

Support safe two-way synchronization using durable baseline state, explicit conflict records, and
reviewed operator choices.

### Engineering work

- Add two-way planner using current left/right state plus baseline state.
- Surface conflicts explicitly; do not auto-resolve from current state alone.
- Add conflict review/editing flows to CLI/WPF.
- Execute approved two-way actions with verification and report traceability.

### User-testable deliverable

The user can review a two-way plan, resolve or leave conflicts unresolved, execute approved actions,
and inspect a report showing baseline use and conflict decisions.

### Automated tests

- Two-way planner tests for left-only/right-only/both-changed/conflict cases.
- Conflict-resolution tests for use-left, use-right, rename incoming, and leave unresolved.
- Baseline-update tests after verified success only.

### Exit criteria

- Two-way sync never runs without baseline state.
- Conflicts are explicit and reviewable.
- Reports explain each two-way decision.

## 14. Phase 14 - Operational hardening

Status: outstanding with partial prerequisites. The console service host, pairing helpers, launch
profiles, WPF report list/open commands, and setup-data cleanup primitives exist. Windows-service
installation, deployment bundles, ACL/service-account hardening, throttling, retention policy, and
installer/bootstrap tests are not implemented.

### Purpose

Turn the development/service-hosted system into a deployable operational tool.

### Engineering work

- Windows-service installation and uninstall flow.
- Generated endpoint setup/pairing bundles and explicit operator pairing steps.
- ACL and service-account recommendations or automation.
- Throttling and low-priority I/O controls.
- Retention policy for setup data, reports, failed payloads, and historical artifacts.
- Report-history polish.
- Installer/bootstrap tests where practical.

### User-testable deliverable

The user can install services, pair endpoints, run AegisSync with operational defaults, inspect
reports/history, and perform conservative setup-data cleanup.

### Automated tests

- Tests for generated config/package content where possible.
- Tests for retention/cleanup policy decisions.
- Smoke tests for service install helpers if they can be safely automated.

### Exit criteria

- A real multi-terabyte FIREBIRD -> AEGIS run completes with generated deployment pairing,
  throttling, reports, and conservative cleanup as designed.

## 15. Deferred decisions

- **Hash algorithm beyond SHA-256**: adopt BLAKE3 only if SHA-256 throughput proves to be a
  measured bottleneck.
- **Shared test support**: extract `AegisSync.TestSupport` only when more than one test project
  needs the same fakes.
- **Future design-decision storage**: keep durable product/architecture decisions in the formal
  docs they affect. Use `.ai/context/decisions.md` for AI-oriented working memory. Add a
  `docs/design-decisions/` subfolder only if the number of focused decision records grows enough
  that the top-level `docs/` folder becomes hard to navigate.

## 16. Risk register

- **Two-way sync complexity**: delay two-way sync; require baseline state; surface conflicts
  explicitly.
- **Accidental deletion**: no silent deletion; destructive operations must be explicit planned
  actions accepted by the user or automation policy.
- **Ransomware propagation**: detect suspicious mass overwrites/deletes/extension changes before
  execution; block or escalate instead of silently propagating damage.
- **Files changing during sync**: capture metadata before and after reads; revalidate before copy;
  mark unstable files (`SR-FILE-003`).
- **Destination volume exhaustion**: preflight must model destination-volume staging peaks,
  preserve the configured free-space buffer after every scheduled step, and block execution when
  no safe schedule exists.
- **Network verification bottleneck**: use endpoint hashing; transfer manifests and result files
  instead of destination content (`QR-NET-001`).
- **Partial copy artifacts**: stage payloads; use ready markers; finalize only after checksum
  verification.
- **Service coordination complexity**: use inspectable job folders and durable state transitions.
- **WPF code-behind growth**: keep non-view logic in `AegisSync.Presentation`; reserve
  `AegisSync.Presentation.Wpf` for views, WPF mechanics, App startup, and composition.
- **Documentation drift**: keep active docs concise and archive design-session material once durable
  decisions have been moved into formal rules/design docs.

## 17. Testing approach

- **Contract-oriented tests** for value objects and safety-critical primitives: paths, IDs,
  checksums, staging names, ready-marker identifiers, action states, and path normalization.
- **Workflow tests** for `scan -> compare -> plan -> execute -> verify` and for the staged
  transfer protocol. These assert observable artifacts end-to-end.
- **No brittle private-implementation tests.** Tests describe contracts and outcomes, not internal
  call sequence.
- **Safety rules are encoded as tests as soon as the code they protect exists** (`SR-*`, `BR-*`,
  `UI-*`).
- **Docs stay correlated with implementation.** When a feature is partial, docs must say partial;
  when a behavior is implemented, docs should name the artifacts and user-visible effects.
