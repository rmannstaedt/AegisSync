# AegisSync Decisions

This file records durable architectural and implementation decisions for AI-assisted work. Update it when a decision changes
or a new durable decision is made.

## ADR-001 — Verified sync over blind copy

AegisSync exists to produce trustworthy synchronization jobs, not merely to copy files.

Consequences:

- Copy completion alone is not success.
- Modified/new files are checksum-verified by default.
- Reports and durable artifacts matter.

## ADR-002 — Staged workflow

The workflow is:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Compare and execution are intentionally separated by a reviewable plan.

## ADR-003 — Initial topology, now compatibility

The initial real-world topology was:

```text
FIREBIRD: UI + former master-role service
AEGIS: endpoint service
```

The UI controls and observes. The former master-role service executed. The endpoint service verified and finalized local payloads.
As of ADR-029, `master` is retained as compatibility terminology and the durable architecture is
Orchestrator + two Endpoints.

## ADR-004 — Service-owned long-running work

Long-running transfer, hashing, verification, finalization, durable execution, and resume logic belong in services and Application workflows,
not in WPF code-behind or UI ViewModels.

Durable background preparation work follows the same rule: wizard scan/plan/preflight tasks are
orchestrator-owned, cancellable, and tied to host lifetime so shutdown can cancel and drain active
work before the process exits.

## ADR-005 — Endpoint-local verification

For networked folder pairs, destination-side verification should be performed locally by the endpoint service to avoid reading
multi-terabyte destination contents back over SMB.

## ADR-006 — File-based endpoint protocol first

The initial remote endpoint communication model uses SMB-visible job/staging/result folders rather than a custom remote API.

Consequences:

- Remote coordination remains inspectable.
- Job/result artifacts are ordinary files.
- Trusted-orchestrator/master compatibility authorization and ready markers are mandatory safety
  controls for compatibility staged work; signed endpoint-work requests are the corresponding
  safety control for endpoint-symmetric service-host work.
- Optional restricted-path policy remains available when a deployment needs local root scoping.

## ADR-007 — Destination-volume staging

Large payloads should be staged on the same volume as their final destination to permit cheap same-volume finalization moves.

## ADR-008 — Ready markers declare payload completeness

Compatibility endpoint services process ready markers, not raw payload files. A ready marker is
written only after payload copy is complete and closed. The endpoint-symmetric service-host path uses
signed endpoint-work requests instead of ready markers.

## ADR-009 — Job-level resume, not partial-file resume initially

AegisSync supports job-level resume. Interrupted individual file transfers may be redone from the beginning.
Partial-file resume is not an early requirement.

## ADR-010 — One-way first, two-way later

The first stable feature set is verified one-way synchronization. Two-way sync requires stored baseline state and explicit conflict handling.

## ADR-011 — Inspectable artifacts

Profiles, manifests, plans, job state, endpoint results, and reports should use inspectable formats such as JSON, JSON Lines,
Markdown, and HTML.

## ADR-012 — Hyphenated documentation filenames

Documentation filenames use hyphens, for example `PROJECT-GUIDE.md` and `AegisSync-SystemArchitecture.md`.

## ADR-014 — UI↔orchestrator control channel: localhost HTTP + JSON

Phase 8 adds a UI control surface (`AegisSync.Presentation.Wpf`) that needs to drive interactive controls
(status polling, cancel, pause/resume, list jobs, list events, list reports) against the orchestrator service.

The chosen transport is **localhost HTTP plus a small JSON contract** served by `Microsoft.AspNetCore` (minimal API)
hosted inside `AegisSync.Service` when running in the orchestrator role. The Phase 6 file-based submit protocol is **retained**
(the UI's "Submit" calls into the same `MasterPlanSubmissionService` via HTTP, which then writes the durable submit artifact).
HTTP adds *new* surfaces on top.

Rationale:

- Inspectable with `curl`, easier to test than named pipes.
- Plays well with `Microsoft.Extensions.Hosting`, which is already in the service host.
- Loopback-only binding (`http://127.0.0.1:<port>`) keeps the API off the network without bringing in TLS work in Phase 8.
- Submit stays file-based so the durable-artifact safety property of Phase 6 is preserved.

Consequences:

- New preferred port `AegisSync.Application.IOrchestratorControlClient` + concrete
  `Infrastructure.HttpOrchestratorControlClient`; master-named ports/clients remain compatibility wrappers.
- Orchestrator service composition adds Kestrel; default bind `http://127.0.0.1:<port>` with `--http-port` flag
  (no default port chosen here; lands during 8a).
- ViewModels (and `Presentation.Tests`) talk to the port, not to HTTP directly; tests use a `FakeMasterControlClient`.
- Tests cover the HTTP contract end-to-end in `AegisSync.Service.Tests`.

## ADR-015 — MVVM helper: CommunityToolkit.Mvvm

`AegisSync.Presentation` uses `CommunityToolkit.Mvvm` for `ObservableObject`, `[ObservableProperty]`,
and `RelayCommand` source generators. No alternative MVVM frameworks are introduced. ViewModels stay `net10.0` (no WPF dependency).

## ADR-016 — Soft pause/resume semantics

Phase 8 introduces job-level **soft pause/resume**, not action-level. When paused:

- The master finishes the currently-executing action.
- The executor's outer loop (`ResumableStagedExecutor.ExecuteAsync` → inner `StagedTransferExecutor.ExecuteAsync`)
  checks an `IJobPauseController` between actions and waits (with cancellation support) while the job is paused.
- Resume releases the gate.

Pause state is **in-process only**: not durable, not propagated to the endpoint. On master-host restart,
any paused job comes back up as Running and continues. This matches `SR-JOB-004` (job-level resume);
per-action restart from beginning remains the contract. A future hardening phase may add durable pause state.

Cancel uses the existing `CancellationToken` plumbing — the in-flight action is interrupted;
the job stays Running so master-host recovery picks it back up.
Cancelling a paused job is allowed and immediately throws `OperationCanceledException` from the pause gate.

## ADR-017 — Engine operations exposed over the same HTTP control channel

Phase 8.1 extends the orchestrator service's loopback HTTP channel (ADR-014) with endpoints that drive the engine
on behalf of the WPF wizard, so the GUI can run a full job end-to-end without dropping to the CLI.

New surfaces:

- `POST /scan` — runs `ScanService` against a folder; returns a manifest path + counts.
- `POST /plan` — runs `FastComparer`/`ChecksumComparer` + `OneWayLeftToRightPlanGenerator` against two manifest paths;
  returns a plan path + summary.
- `POST /preflight` — runs `PreflightService` against an optional profile + optional plan; returns the issue list.
- `GET /profiles` — lists `*.profile.json` files in a configured profiles folder.
- `GET /profiles/{name}` — reads one profile.
- `POST /profiles` — writes one profile (create-or-update by `name`).

All accept and return JSON. They are still loopback-only and unauthenticated (ADR-014).

Manifests, diffs, and plans produced by the wizard land in a configured **scratch folder** owned by the orchestrator service.
The wizard refers to them by path through subsequent calls; nothing is hidden behind opaque session ids in this first cut.
Wizard task cleanup now garbage-collects unreferenced scratch manifests/plans while protecting plans still referenced by
pending, claimed, or failed submit records. Manual Clear setup remains the explicit full preview/clear path for setup data.

Scope guardrails (preserved):

- The UI never reads or writes files directly. Every engine call goes through HTTP (UI-ROLE-001).
- Scan/hash work happens **inside the orchestrator service process or delegated endpoint worker**, not inside the WPF executable.
  Phase 8.5 switches the WPF path to durable background wizard tasks with polling/cancel/status semantics;
  unfinished job definitions are intentionally not resumed across WPF restarts. The older synchronous endpoints remain for compatibility.
- The endpoint role of the service is unchanged.

## ADR-018 — Multi-pair wizard work is serially reviewed, durable, and per-file approvable

Status: superseded for the primary user experience by ADR-022. The durable task, safe task ID,
service-lifetime draining, per-file approval, and grouped submission parts remain valid. The serial
per-folder-pair review decision is retained here as implementation history for Phase 8.5.

Profiles can contain multiple folder pairs, but the user should not be forced into a dense or
ambiguous review surface. Phase 8.5 originally walked through consequences per folder pair; ADR-022
now supersedes that serial review with one combined run-level review. The durable UI decisions are
captured in `docs/AegisSync-UIConcept.md` and `docs/AegisSync-UIBehaviour.md`; the older long-form
folder-view design brief was removed after its useful decisions were moved into those current docs.

Decisions:

- Phase 8.5 owns durable wizard sessions/tasks for scan, preflight, compare/plan, progress polling, cancellation,
  startup cleanup of unfinished job definitions, per-file action approval, and grouped multi-pair submission.
  Its original serial multi-pair review UI is superseded by ADR-022.
- Wizard task IDs are service-generated filesystem-safe path segments. Any externally supplied task
  ID must be validated before it is used for record lookup, cancellation, cleanup, or deletion.
- Active wizard task work is linked to the master-service lifetime so host shutdown cancels and
  drains scan/plan/preflight tasks.
- A new job uses the enabled folder pairs in its job/profile definition as a coherent set. The wizard should not offer ad-hoc
  "run only this subset today" toggles.
- To run a different subset, the user copies the job/profile, edits the copied folder-pair set, and starts that as a new job.
  The UI needs a visible copy-job/copy-profile-for-new-job command.
- Historical Phase 8.5 UI: for N folder pairs, the wizard produced N plan artifacts and reviewed them serially.
  Current primary UX: ADR-022 combines all folder-pair plans into one review surface.
- If any folder pair fails preflight or cannot produce a valid plan, no execution submission happens for the current job
  until the issue is resolved and all job pairs pass preflight.
- Plan review must support per-file action decisions. Directional copy/update actions need `Process` or `Ignore`;
  two-way/sync actions need `Ignore`, `Left-to-right`, or `Right-to-left`.
- Per-file choices are persisted in plan/job artifacts and must appear in reports as user-approved/user-ignored choices,
  not merely transient UI state.

## ADR-013 — Endpoint-owned durable state, no time-based stale heuristics

Recovery decisions on the endpoint are driven by explicit durable state, not by inferences from file age, modification timestamps,
or any other indirect signal.

The endpoint continuously maintains durable per-claim state during normal operation. On restart, recovery reconstructs
that state from artifacts. Anything in `working/` that does not correspond to a freshly-resumed in-process operation is
transitioned to `abandoned/` with a structured reason code. "Stale" is not a state; the absence of clear ownership is itself the evidence.

Consequences:

- The endpoint must write durable state updates as it claims, hashes, verifies, finalizes, fails, or abandons work, not only at restart.
- A runtime `IEndpointOperationRegistry` represents live operations; durable artifacts represent persisted truth. Recovery reasons over both.
- The vocabulary of endpoint states (`queued`, `working`, `completed`, `failed`, `abandoned`) and abandonment reasons
  (`EndpointRestartedWithClaimedMarker`, `PayloadWithoutReadyMarker`, `MarkerReferencesMissingPayload`, `MalformedMarker`, ...)
  lives in Domain.
- The master applies the same model to its own FIREBIRD-side staging for consistency.
- Time thresholds, "old enough to be stale" rules, and any similar heuristics are rejected as the basis for safety decisions.

See `docs/AegisSync-ResumeRecoveryDesign.md` for the detailed model.

## ADR-019 — Trusted endpoint pairing plus ransomware propagation guard

Mandatory destination allowlists are not the primary safety boundary for the intended
FIREBIRD-to-AEGIS backup topology because AEGIS may receive data across many drives. The endpoint
must instead accept work only from its configured trusted/paired orchestrator. Optional restricted-path
mode remains available for deployments that want root scoping.

Implementation: compatibility service-host and staged CLI flows use HMAC-SHA256 signed ready
markers with a shared pairing key plus `masterId`, `endpointId`, and `keyId`. The endpoint-symmetric
service-host path uses HMAC-SHA256 signed endpoint-work requests with the same trusted pairing
model. The endpoint verifies the signature before claiming work or touching local paths. Optional
restricted roots are available but are not the primary trust boundary.

AegisSync also needs a guard against becoming a ransomware propagation tool. It does not try to
survive malware that already owns a machine or service account, but before execution the orchestrator must
detect suspicious mass-change plans such as broad overwrite waves, delete waves, extension-change
waves, or timestamp waves. Suspicious plans are blocked or escalated for explicit
human/operator approval. Scheduled jobs obey the same guard.

Destructive operations are not forbidden. Deletes and overwrites are allowed when the selected
sync/copy policy produces explicit plan actions and the user or automation policy accepts that plan.
The current implementation blocks suspicious overwrite waves, excessive overwrite bytes, same-size
overwrite waves, and suspicious new-extension waves. Delete-wave checks follow when plans can
represent explicit delete actions. The implemented thresholds are orchestrator runtime policy and can be
edited from WPF `Configuration`; invalid values fail closed. A configured value of `0` is the
explicit operator-controlled disable value for that specific guard field or threshold.

## ADR-020 — Generated endpoint setup packages for deployment

Pairing keys are deployment artifacts, not compiled product secrets. The intended deployment model
is that the Master/UI installer runs locally on the master machine, asks which endpoint machine will
be installed, and generates endpoint-specific bootstrap material. The endpoint installer executable
can be static; the generated deployment artifact is a small pairing bundle placed beside or imported
by that installer. That bundle may contain a per-deployment one-time bootstrap token; the generic
product installer must not contain a universal bootstrap secret. The endpoint setup wizard may be
copied manually or placed on a share, but before pairing it is inert: it cannot process ready
markers, hash payloads, finalize files, or execute jobs.

The bootstrap package exists only to complete pairing and write the endpoint's local service
configuration with tight ACLs. After pairing, bootstrap mode is disabled and normal endpoint trust
uses the HMAC ready-marker signing model. AegisSync must not add a general-purpose remote command
or remote deployment protocol; future convenience can orchestrate generated packages with explicit
Windows administration tooling.

## ADR-021 — Execution IDs are per execution, not plan identity

`runIdCandidate` in a plan is provenance for the reviewable plan artifact. It must not be reused as
the durable job ID for every execution of that plan.

Decisions:

- CLI `execute`, CLI `submit`, HTTP submit, and grouped multi-pair submission mint fresh execution
  run IDs for new work.
- Existing run IDs are reserved for recovery/resume of already-created durable jobs and claims.
- Submit/job stores reject duplicate durable execution artifacts rather than silently merging two
  independent runs into one job folder.

## ADR-022 — Plan review is combined at run level, not serial by folder pair

The primary WPF plan-review experience for a named job with multiple folder pairs is one combined
run-level review workspace. Users should not be required to review "pair 1", "pair 2", and so on.
The folder pair remains an internal execution, approval, reporting, and troubleshooting identity,
but it is not the primary user-facing navigation model.

Decisions:

- The Run flow prepares all enabled folder pairs, then shows one combined plan-review page.
- The combined review explains what will happen, where it will happen, and why, using folder
  structure, action filters, summaries, and details rather than internal pair IDs.
- The review supports Grouped by Folder and Folder tree modes. Folder tree is the preferred large-tree inspection mode because
  it keeps compact rows while showing current left/right folder paths.
- Action-first filtering is required review behavior. The retired folder-summary mode is now handled
  by collapsing folders in Folder tree.
- Plan approval, save-as-draft, and Run operate on the combined review. There is no separate
  submit page in the primary flow.
- The review can be detached into a larger window. The embedded and detached views share the same
  review model and selection state.
- Missing files and folders are explicit with `<not present>` markers and explanatory tooltips.
- Keyboard navigation is part of the plan-review contract: Up/Down move selection, Home/End jump
  to first/last row, Left collapses the selected folder, and Right expands the selected folder and
  descendants.
- The implementation should use a virtualized flattened row projection rather than relying on WPF
  `TreeView` or heavyweight grouping for large plans.
- The orchestrator service still owns scan/preparation coordination, preflight, plan creation, submission, execution, and reports.
  Presentation owns review state and WPF owns only view mechanics.

Consequences:

- Phase 8.7 supersedes the Phase 8.5 serial folder-pair review UI.
- ViewModels must map combined rows and user approval choices back to the correct underlying plan
  artifact and action ID.
- The UI should avoid exposing internal identifiers such as `pair-1` in primary text, especially in
  warnings and review rows.

## ADR-023 — Safety artifacts fail closed and failed submissions become durable records

Plan, profile, and submit artifacts influence whether AegisSync copies, skips, verifies, or fails
work. Invalid values in those artifacts must therefore fail closed instead of silently defaulting.

Decisions:

- Plan action `approval` is required for current artifacts. Invalid values such as a misspelled
  approval are rejected instead of becoming `Process`.
- Profile enum values must be valid strings for their fields. Well-formed JSON with invalid values
  is rejected with a field-specific error and leaves the existing profile unchanged.
- `JobStatus.Failed` is a first-class terminal state for automatic safety/action failures. User
  `Ignore` choices remain successful ignored outcomes and do not make the job failed.
- File-based submit failures must leave a durable, inactive artifact. If the run ID and plan can be
  read safely, create a normal failed job folder/report. If the claim cannot be read safely or
  required identifiers/paths are unsafe, move it to `failed-submissions/<timestamp-safe-id>/` with
  `failure.json`.

Consequences:

- AegisSync may reject hand-edited artifacts that older prototypes tolerated, but it will not
  silently weaken a checksum-intended profile or process an action that was meant to be ignored.
- Submit recovery can distinguish active/recoverable claims from invalid claims that need operator
  inspection.

## ADR-024 — Live progress and ETA are Orchestrator/Application-owned

Live transfer progress, throughput, verification progress, and ETA are execution observability,
not WPF policy.

Decisions:

- Copy and verification byte sampling belongs in Application/orchestrator execution paths and is
  exposed as a UI-neutral progress snapshot.
- WPF displays current MB/s, last-minute averages, copy/verify bytes, ETA confidence/ranges, and
  paused markers from that snapshot. It must not parse action-event messages or inspect files to
  reconstruct progress.
- ETA must match the execution model. While staged execution is sequential, ETA remains sequential
  and cautious. After Phase 9.3 introduces bounded pipeline concurrency, ETA should switch to the
  pipelined model in `docs/AegisSync-Performance-Evaluation-Design.md`.
- Pausing a run should preserve the last useful ETA text with a paused marker rather than letting
  wall-clock pause time degrade the estimate.

Consequences:

- Presentation tests can verify formatting, but correctness of rates and ETA belongs in
  Application tests.
- Historical performance, anomaly detection, and report-level performance summaries can build on
  the snapshot later without moving ownership into the UI.

## ADR-025 — Setup-data root deletion requires ownership-marker proof

Setup-data cleanup distinguishes shared/configured containers from AegisSync-created operational
roots. Shared containers may lose only recognized AegisSync artifacts. A root folder itself may be
deleted only when ownership is proven by a valid `.aegissync-owned-root.json` marker for the
matching reset area and cleanup leaves the folder empty.

The marker format is JSON with `schemaVersion`, `application`, `category`, `purpose`, and
`createdAt`. Current valid markers use `schemaVersion: "1"` and `application: "AegisSync"`.
Malformed, unknown, or mismatched markers do not grant ownership, and unrecognized leftover entries
keep the root folder in place. If a marked root is kept because unrecognized entries remain, the
valid marker is preserved so future cleanup can still prove ownership; the marker is deleted only
when the root itself is deleted.

## ADR-026 — Destination-space proof is a hard execution gate

AegisSync must not start copy execution when destination-space safety cannot be proved. Preflight
is useful early feedback, but execution must repeat the proof because plans and disks can drift
between review and run.

Decisions:

- Destination-space policy belongs in Application, not Infrastructure, Presentation, CLI, or HTTP
  endpoints.
- CLI `execute` and orchestrator submit processing require a `DestinationSpaceScheduler`; this is not an
  optional safety add-on.
- Approved copy actions are modeled per destination volume with staging peaks, the configured
  post-step free-space buffer (1 MB by default), ignored/non-copy actions excluded, shrinking
  overwrites accounted only after finalization, and nearest-existing-parent probing when the
  destination folder does not yet exist.
- If required source sizes are missing, destination free space cannot be read, projected free space
  would fall below the buffer, or safety requires an execution order the current executor cannot
  apply, the run is blocked.
- The current executor preserves reviewed action order. Reordered execution for space-releasing
  plans must be a reviewable Application/orchestrator scheduling feature before it is allowed.

Consequences:

- Some plans that might be safe after reordering will fail closed until reordered execution is
  implemented.
- Tests and future composition roots must provide the destination-space scheduler explicitly rather
  than bypassing it by omission.

## ADR-027 — Phase 9.3 concurrency is an ordered pipeline

The first bounded-concurrency target is not broad parallel file operations. It is a pipeline that
overlaps master staging work with endpoint validation/finalization while keeping ordering,
readability, and recovery conservative.

Decisions:

- Use one ordered operation/staging track and one ordered endpoint validation/finalization track.
- Both tracks preserve approved plan order. Operations may advance ahead of validations, but
  validations must not overtake earlier approved actions.
- Destination-space back-pressure pauses dispatch of more staging work when queued/in-flight staged
  payloads would threaten the Phase 9.2 buffer, while validation/finalization continues to drain.
- The user-facing file report remains in approved plan order and should expose one derived status
  column, with labels equivalent to skipped, ready, transferring, validating, OK, and failed.
- Durable scheduler-side in-flight state is required before non-sequential execution is enabled.
- Endpoint multi-threaded validation can be considered later for performance, but it is not part of
  the first pipelined default.

Consequences:

- Sequential execution remains the runtime default until durable in-flight state, recovery,
  progress, and ETA behavior are implemented for the pipeline.
- ETA must remain sequential until the execution model changes.

## ADR-028 — Copy and mirror are separate one-way modes

Copy left-to-right and Mirror left-to-right are distinct user-facing concepts.

Decisions:

- Copy left-to-right updates/adds source-side content on the destination, but destination-only
  files and folders are outside normal run work.
- Mirror left-to-right makes the destination match the source and owns destination-only cleanup
  planning.
- Destination-only reporting remains useful in verify/audit workflows, where inspection is the
  purpose of the operation.
- Mirror cleanup must be represented as explicit reviewed plan actions such as quarantine or
  advanced delete; copy/update mode must not quietly grow into cleanup behavior.

Consequences:

- Documentation and implementation plans should not describe right-only report rows as default
  copy-left-to-right behavior.
- Existing planner/UI seams that still treat destination-only extras as ordinary one-way report
  rows should be aligned during the Mirror left-to-right phase.

## ADR-029 — Orchestrator + two Endpoint topology

The durable runtime topology is Orchestrator + two Endpoints:

```text
FIREBIRD: UI + Orchestrator + FIREBIRD Endpoint
AEGIS: AEGIS Endpoint
```

Decisions:

- The Orchestrator owns sync policy, approvals, durable job state, safety gates, run-level
  preparation coordination, endpoint manifest import, progress aggregation, recovery, and reports.
- Endpoints own endpoint-local file stats, enumeration, hashing, staged-payload verification,
  finalization, optional restricted-path policy, failed-payload handling, and result/progress
  artifacts for their assigned roots.
- The WPF UI remains a control surface. It observes the Orchestrator through loopback HTTP and does
  not own long-running scan/hash/transfer/verification/finalization work.
- `master` remains a compatibility alias for the Orchestrator in current CLI, service-host,
  class-name, and ready-marker surfaces. New user-facing docs and new code should prefer
  Orchestrator terminology.
- Endpoint-local preparation is implemented through Application contracts and local adapter tests.
  Fully remote file-based endpoint-preparation transport remains a follow-on integration step.
- Endpoint-symmetric execution is the default service-host submit path when both `firebird` and
  `aegis` endpoint job roots are configured. Compatibility ready-marker staged execution remains
  available when only the singular `--endpoint-jobs` root is configured or older staged CLI flows
  are used.

Consequences:

- Do not add new master-specific preparation/progress/execution behavior when it can be expressed as
  Orchestrator-owned coordination plus Endpoint-owned local work.
- Future bounded execution work should build on endpoint-symmetric contracts rather than the old
  "master overlaps copy while endpoint verifies" model.
- Documentation should say "trusted orchestrator/master compatibility pairing" where current
  artifact fields still use `masterId`.
