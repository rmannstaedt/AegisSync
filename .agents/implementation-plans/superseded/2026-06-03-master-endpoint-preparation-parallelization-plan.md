# Implementation Plan: Master/Endpoint Preparation Pipeline Parallelization

Status: Superseded
Created: 2026-06-03
Last updated: 2026-06-04
Owner/context: AegisSync prepare-run topology, endpoint-local hashing, all-folder-pair Stage 1 progress, and FIREBIRD/AEGIS runtime alignment
Plan file: `.agents/implementation-plans/superseded/2026-06-03-master-endpoint-preparation-parallelization-plan.md`
Superseded by: `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`
Supersession date: 2026-06-04

## Supersession Notice

Do not run this plan directly. Stage 1 characterization work remains useful and should be preserved as input to the
Orchestrator + Two Endpoint topology refactor. The remaining stages assume the older asymmetric Master/Endpoint topology and are
superseded by the completed Orchestrator plan.

Related docs:
- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/AegisSync-ResumeRecoveryDesign.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/persistence-and-artifacts.md`
- `.agents/standards/ui-mechanics.md`

Related skills:
- `refactor-planning`
- `architecture-review`
- `code-review`
- `documentation-refresh`
- `plan-runner`

## Goal

Replace pair-serial prepare-run scan/hash orchestration with a service-owned, run-level preparation pipeline that:

- treats all enabled folder pairs as one Stage 1 preparation workload;
- runs master-side LEFT/source metadata enumeration and hashing on FIREBIRD;
- runs endpoint-side RIGHT/destination metadata enumeration and hashing on AEGIS when endpoint-local preparation is available and authorized;
- streams file path work into bounded queues so hashing can begin as soon as the first file is discovered;
- aggregates master and endpoint progress into one coherent preparation snapshot for WPF;
- preserves per-folder-pair manifests and plan artifacts so compare, plan review, safety checks, and reports remain inspectable and compatible.

The user-visible goal is that Step 1 no longer exposes pair 2 as a separate visual episode. The UI should show one smooth
run-level preparation phase, with no re-painting from scratch between folder pairs and no misleading single-file or side-specific
status noise.

The performance goal is that elapsed prepare time moves toward the slower of master-source hashing and endpoint-destination
hashing, rather than the sum of serial pair-side work.

## Non-goals

- Do not add general remote command execution.
- Do not make WPF perform file I/O, metadata enumeration, hashing, endpoint job processing, compare, plan generation, transfer,
  endpoint finalization, or durable job execution.
- Do not weaken endpoint trusted-master authorization, pairing, signature validation, or optional restricted-path policy.
- Do not change compare semantics, sync-mode semantics, plan generation semantics, action approval semantics, or verification
  requirements.
- Do not replace staged transfer ready-marker verification/finalization.
- Do not implement bounded concurrent staged copy/verify execution.
- Do not add two-way sync, right-to-left execution, mirror cleanup, quarantine, rename detection, or deletion behavior.
- Do not require all file paths to be stored in memory before hashing can begin.
- Do not remove per-folder-pair manifests or per-folder-pair plan inputs.

## Assumptions

- Current code still prepares folder pairs sequentially from WPF:
  `NewJobWizardViewModel.RunPrepareForAllPairsAsync` loops pairs and `CompareStepViewModel.RunAsync` scans and plans each pair.
- Current master wizard scan tasks can run concurrently, but only for one pair at a time in the WPF-driven prepare loop.
- Current `ScanService.ScanAsync` is root-local and serial inside a root. When hashing with progress, it estimates the root first,
  then enumerates and hashes files in the same scan loop.
- Current endpoint service can verify staged payloads locally and emit endpoint hash progress, but it does not yet support a
  trusted endpoint-local tree scan/hash operation for preparation.
- Existing manifest schema can represent endpoint-produced destination manifests if root path and relative path semantics remain
  compatible with current comparers.
- Endpoint preparation should begin with file-based endpoint job/result artifacts unless a later decision explicitly chooses an
  endpoint HTTP API. The file-based pattern is already inspectable and consistent with current endpoint job safety.
- It is acceptable for the master service to aggregate endpoint progress by polling/reading endpoint result or progress artifacts
  during preparation.
- Fallback from endpoint-local destination hashing to master-over-network destination hashing is a safety and UX decision gate.
  The default should be fail-visible for endpoint-backed jobs unless a profile/job policy explicitly allows fallback.

Before continuing from this plan in a later session, verify that these assumptions still match the current code, tests,
documentation, active implementation plans, and git status.

## Current Problem

Step 1 prepare-run work has accumulated two kinds of design drift.

First, the visible workflow is pair-serial. For a job with two folder pairs, AegisSync currently prepares pair 1, produces a pair
plan, then prepares pair 2. Recent UI work hides some of the visual churn, but the underlying model still allows pair 2 to appear
as its own phase. That is why the screen can briefly show pair-specific preflight/building/plan-ready states while the user expects
one continuous preparation phase.

Second, runtime ownership is wrong for the intended FIREBIRD/AEGIS topology. Destination tree hashing for an endpoint-backed folder
pair should happen on the endpoint that owns the destination storage. The current wizard preparation path still treats scan/hash as
master-side wizard tasks. This can force FIREBIRD to read destination contents over SMB, which wastes the two-machine topology and
creates misleading progress behavior.

There is also a layering concern. Live preparation progress, throughput, ETA, and aggregate scan accounting are currently largely
projected in Presentation ViewModels. `.agents/context/architecture.md` states that live progress/ETA belongs to Application/master-service
code, while WPF displays a UI-neutral snapshot. The current UI patch is helpful but should not become the permanent architecture.

## Refactor Verdict

Justified.

This is not aesthetic cleanup. The refactor fixes a mismatch between the documented topology and actual prepare-run behavior,
removes pair-boundary artifacts from the user-facing Step 1 experience, improves performance for large files and large file counts,
and moves progress ownership out of WPF toward Application/master-service orchestration.

The work is safety-sensitive and cross-layer. It must be staged so endpoint authorization, restricted paths, durable artifacts,
cancellation, recovery, progress reporting, and plan compatibility are verified before endpoint-local preparation becomes the default.

## Desired End State

For a trusted FIREBIRD master and AEGIS endpoint, a named job with any number of enabled folder pairs prepares as one run-level
workload:

1. WPF requests prepare/run from the master and then observes a preparation task snapshot.
2. The master creates a run-level Preparation Director for the job.
3. The Preparation Director starts master-local source preparation for all LEFT roots.
4. The Preparation Director submits endpoint-local destination preparation for all RIGHT roots that belong to the configured endpoint.
5. Master and endpoint each run three conceptual concurrent tasks:
   - file stats task: count files and bytes for that side's roots;
   - file-path producer task: walk roots and stream work items into a bounded queue;
   - hash consumer task: hash queued files, write manifest entries, and emit progress.
   The file-path producer must publish work in deterministic order across that side's enabled
   folder-pair roots, and the hash consumer must consume the queue in FIFO order unless a later
   reviewed design adds sequence-numbered reordering. The implementation may use bounded streaming
   instead of materializing every path in memory, but the logical work order must remain stable.
6. The Preparation Director waits for file stats from both sides before presenting a final known total. It may present partial totals
   earlier if clearly labeled as partial.
7. The Preparation Director aggregates progress from both machines into one UI-neutral `PreparationProgressSnapshot`.
   The displayed system speed is effective preparation throughput measured over wall-clock time,
   including time the hash consumer spends waiting for file-path work. Raw hash-loop speed is not
   the system speed unless it already includes producer/queue wait time.
8. Per-pair manifests are written or imported as durable artifacts.
9. When both stats tasks have reported, both file-path producers have completed, both hash consumers
   have drained their queues, and all required manifests are durable, the master builds the per-pair
   plans and then the combined review plan.
10. WPF updates the existing Step 1 screen in place and moves to plan review only after the master reports preparation complete.

Conceptual topology:

```text
WPF
  observes / controls only
        |
        v
FIREBIRD master service
  Preparation Director
    - starts master source pipeline
    - submits endpoint destination pipeline
    - aggregates stats/progress/speed/ETA/errors
    - imports endpoint manifests
    - builds per-pair and combined review plans
        |
        v
AEGIS endpoint service
  Endpoint preparation worker
    - validates trusted master and optional restricted paths
    - runs destination stats/path/hash pipeline
    - writes endpoint manifest/result/progress artifacts
```

Conceptual work queues:

```text
Master LEFT roots:
  stats task -> director
  path producer -> bounded channel -> hash consumer -> source manifests -> director

Endpoint RIGHT roots:
  stats task -> director
  path producer -> bounded channel -> hash consumer -> destination manifests -> director
```

The queue is a logical ordered queue. A bounded `Channel<T>` or equivalent FIFO structure is
preferred for memory safety; it should not force the producer to discover the complete tree before
the first file can be hashed.

Working name: use `RunPreparationDirector` when a more specific name is helpful, or
`PreparationDirector` if that matches existing project naming. Avoid code names that imply UI
ownership, such as infotainment-oriented names; progress display may be projected separately by a
`PreparationProgressAggregator` or equivalent collaborator if that keeps the director cohesive.

Queued file work items should include enough context to preserve per-pair artifacts:

```text
preparationRunId
folderPairId
side: Left or Right
rootPath local to the worker
relativePath
absolutePath local to the worker
sizeBytes
lastModifiedUtc
```

The formal class and DTO names may differ during implementation, but this ownership and data shape should remain visible.

## Final User Test Instructions

Prerequisites/setup:

- Build the solution and run the automated verification listed in this plan.
- Start the endpoint service on AEGIS or a local endpoint test root with a shared pairing key and endpoint jobs folder.
- Start the master service on FIREBIRD or a local master test root with jobs root, scratch root, profiles folder, endpoint jobs
  folder, pairing configuration, and master HTTP port.
- Start `AegisSync.Presentation.Wpf` against the master HTTP port.
- Create or use a named job with two enabled folder pairs:
  - Pair 1: a large-file source folder and matching endpoint destination folder.
  - Pair 2: a smaller folder with enough files to prove it is included in the same preparation workload.
- For the main success test, make source and destination identical before running so the plan review should show no copy actions
  unless test data intentionally differs.

User actions:

1. Start `Run` for the named job.
2. Watch Step 1.
3. Confirm Step 1 stays on one stable prepare screen and does not flash through a separate pair 2 preflight/building/plan-ready phase.
4. Confirm progress begins after totals are known or clearly marked as estimating.
5. Confirm source/master and destination/endpoint preparation run concurrently.
6. Confirm the progress bar moves smoothly and approximately forward without jumping back to a small value when pair 2 starts.
7. Confirm throughput/ETA remain stable enough to be useful and do not update in a distracting rapid cadence. Throughput should represent
   effective system speed, including producer/queue wait time, rather than a raw hash-loop-only speed.
8. Let preparation finish and open plan review.

Expected successful result:

- Preparation duration is closer to the slower of source hashing and destination hashing than to the sum of both.
- Step 1 shows one aggregate preparation phase for all folder pairs.
- The UI does not show pair-specific transient screens such as `Preparing next folder pair`, `Building plan`, or `Plan ready: 0 actions`
  before final preparation completion.
- The plan review contains the combined plan for all folder pairs.
- The retained manifests and review rows are deterministic for the same input ordering.
- If source and destination are identical, the plan review shows no file-copy actions except intentionally introduced test differences.
- Master scratch contains source manifests and imported endpoint destination manifests or equivalent durable references.
- Endpoint jobs/results contain inspectable endpoint preparation artifacts.

Expected safety/failure result:

- If the endpoint is unpaired, unauthorized, unavailable, or outside restricted-path policy, endpoint preparation fails visibly and
  does not silently read destination contents from the master unless explicit fallback policy allows it.
- No destination files are modified during preparation.
- Malformed endpoint preparation artifacts are rejected fail-closed.
- Cancellation cancels both master-side source work and endpoint-side destination work or records explicit cancellation/failure artifacts.

Artifacts, reports, logs, or UI state to inspect:

- Master wizard/preparation task records.
- Master scratch source manifests.
- Imported endpoint destination manifests or endpoint manifest reference artifacts.
- Endpoint preparation request/result/progress artifacts.
- Master/endpoint service logs.
- WPF Step 1 progress and final plan review summary.

Cleanup/reset steps:

- Use WPF `Runtime details > Clear setup` for temporary jobs/scratch/endpoint-job areas when appropriate.
- Otherwise remove only the temporary test roots created for the manual test. Do not delete shared developer data or service roots.

Post-completion user test: Mandatory. This is not a runner-blocking gate because the runner has no remaining implementation work
after plan completion.

## Correct Ownership / Boundary

- Domain: stable concepts only if new value types are genuinely domain-level, such as side identity or preparation manifest identity.
  Domain must not know about WPF, HTTP, endpoint job folders, JSON, Windows services, or filesystem traversal.
- Application: preparation orchestration policy, endpoint preparation contracts, scan/hash pipeline abstractions, progress aggregation
  semantics, manifest compatibility, fallback policy, cancellation semantics, and compare/plan coordination.
- Infrastructure: filesystem enumeration, bounded queue/channel implementation details if infrastructure-specific, streaming hash
  implementation, JSON/JSONL persistence, endpoint artifact persistence, and filesystem adapters.
- Master service host: HTTP endpoint translation, task lifetime, DI composition, endpoint job submission/polling composition, and
  service role startup/shutdown.
- Endpoint service: trusted-master authorization, optional restricted-path enforcement, endpoint-local destination preparation
  execution, endpoint preparation result/progress artifacts, and recovery/abandonment of endpoint preparation claims.
- Presentation: display one UI-neutral preparation snapshot, expose cancel/review commands, and show user-facing errors. Presentation
  must not own file enumeration, hashing, endpoint policy, preparation scheduling, compare, or plan decisions.

## Behavior-Preserving Boundary

Behavior that must remain unchanged:

- WPF still requires preflight, preparation, and plan review before execution.
- Existing CLI `scan`, `compare`, and `plan` behavior remains compatible unless explicitly extended by a later plan.
- Existing manifest schema remains consumable by current comparers.
- Existing plan schema and approval behavior remain compatible.
- Existing master-only scan/task endpoints remain available for local or fallback scenarios.
- Endpoint service still does not support arbitrary remote command execution.
- Endpoint restricted-path policy, when configured, is enforced before endpoint-local destination reads.
- Copy/update execution, staged transfer, ready markers, endpoint verification/finalization, reports, job status, and resume behavior
  remain unchanged.
- Destination preparation does not modify destination files.
- Scan errors are represented as manifest error entries or structured preparation failures without hiding the affected path.

Intentional behavior changes:

- Step 1 becomes run-level rather than pair-serial from the user's perspective.
- Master source preparation and endpoint destination preparation run concurrently where safe.
- Endpoint-backed destination tree hashing becomes endpoint-local when trusted and supported.
- Preparation progress, throughput, ETA, and completion state become Application/master-service owned.

## Affected Areas

Likely affected files/classes:

- `src/AegisSync.Application/Ports/IMasterControlClient.cs`
- `src/AegisSync.Application/Ports/IFileSystemReader.cs`
- `src/AegisSync.Application/Services/ScanService.cs`
- `src/AegisSync.Application/Services/WizardEngineService.cs`
- `src/AegisSync.Application/Services/WizardTaskService.cs`
- New Application preparation orchestration types, likely under `src/AegisSync.Application/Services/`:
  - `PreparationDirector`
  - `PreparationRunRequest`
  - `PreparationRunResult`
  - `PreparationProgressSnapshot`
  - `PreparationWorkItem`
  - `PreparationSideProgress`
  - `PreparationManifestResult`
  - `EndpointPreparationRequest`
  - `EndpointPreparationResult`
- `src/AegisSync.Application/Services/EndpointService.cs`
- `src/AegisSync.Application/Services/EndpointRecoveryService.cs`
- `src/AegisSync.Infrastructure/FileSystem/FileSystemReader.cs`
- `src/AegisSync.Infrastructure/Hashing/StreamingSha256HashCalculator.cs`
- New or updated Infrastructure endpoint preparation artifact readers/writers.
- `src/AegisSync.Service/Http/MasterEngineEndpoints.cs`
- `src/AegisSync.Service/Program.cs`
- `src/AegisSync.Service/Roles/MasterHostedService.cs`
- Endpoint role/service host wiring under `src/AegisSync.Service/Roles/`
- `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
- `tests/AegisSync.Application.Tests/`
- `tests/AegisSync.Infrastructure.Tests/`
- `tests/AegisSync.Service.Tests/`
- `tests/AegisSync.Presentation.Tests/`
- `tests/AegisSync.Presentation.Wpf.Tests/`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/PROJECT-GUIDE.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`

## Risks

- Highest-risk step: endpoint-local preparation scan/hash could accidentally bypass trusted-master authorization or restricted-path policy.
- Highest-risk architecture step: moving orchestration out of WPF without creating a new oversized Application service that owns unrelated
  scan, endpoint, compare, plan, UI, and cleanup responsibilities.
- Concurrency risk: too many concurrent file readers/hashers can make performance worse or overwhelm disks. Start with one producer and
  one hash consumer per side; add bounded concurrency only after measurement.
- Artifact risk: endpoint-produced manifests may differ subtly from master-produced manifests and break compare/plan review.
- Recovery risk: service shutdown may leave endpoint preparation requests or progress artifacts in ambiguous states.
- Cancellation risk: WPF cancel may cancel only the master task and leave endpoint work running unless cancellation is explicitly
  propagated and durably recorded.
- Fallback risk: master-over-network fallback could hide endpoint failures and violate user expectations.
- UI risk: progress can become too dense if it exposes both machines, sides, files, and pair IDs directly.
- Test risk: local tests may run master and endpoint on the same machine, so performance assertions must not depend on real throughput.
- Build risk: WPF build/test can lock output or race generated BAML. Use `-nodeReuse:false`, avoid parallel WPF build/test runs, and use
  temporary `OutDir` when needed.

Rollback strategy:

- Preserve existing master-only scan/plan preparation path until endpoint-local preparation is verified.
- Keep endpoint-local preparation behind explicit orchestration selection or configuration until manual topology testing succeeds.
- If endpoint preparation fails in an unsafe or unclear way, disable endpoint preparation and fall back to fail-visible behavior rather
  than silent master-over-network reads.

## Execution Control

Keep this plan for historical reference. See the completed topology plan at
`.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`.

If this plan is inspected for context, Codex must stop before using any pending stage as implementation guidance when:

* an open question affects the current or next stage;
* tests or verification fail;
* verification cannot be run and the stage is risky;
* implementation differs materially from the plan;
* a new design or safety decision is discovered;
* public behavior, durable formats, safety guarantees, dependency direction, or runtime topology may change;
* a review stop point is reached;
* user testing or manual verification is required.

Open questions are decision gates. Codex must ask the user for input before implementing behavior that depends on them.

The runner may continue automatically from one stage to the next only when the completed stage explicitly allows it, verification
passes, and no stop condition applies.

Before the plan is completed or archived, the runner must update **Final User Test Instructions** so the user knows exactly how to
test the fully implemented result and whether that user test is mandatory after completion.

## Runner State

Next stage: None - superseded by `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`
Last runner update: 2026-06-04 / Superseded after Stage 1 characterization because the project is moving to Orchestrator + two symmetric Endpoints.

Stage 1 status: Completed
Stage 2 status: Superseded
Stage 3 status: Superseded
Stage 4 status: Superseded
Stage 5 status: Superseded
Stage 6 status: Superseded
Stage 7 status: Superseded
Stage 8 status: Superseded
Stage 9 status: Superseded
Stage 10 status: Superseded

Notes:

- A local worktree may already contain uncommitted UI progress fixes and tests from Large File Test polishing. Treat those as existing
  user/Codex work and do not revert them.
- Endpoint-local destination preparation is not implemented at this plan update.
- This plan supersedes the earlier narrower "source/destination within one pair" parallelization shape. Pair-local parallelism remains
  useful, but the target design is now all-enabled-folder-pairs as one run-level preparation workload.
- The active Orchestrator plan now supersedes this plan's remaining Master/Endpoint-specific stages. Carry forward the Stage 1
  characterization tests and observations only.

## Review Stop Points

- Stop after Stage 2 because it defines the run-level preparation contract and ownership boundary.
- Stop after Stage 3 because it changes the scan pipeline shape and progress semantics.
- Stop after Stage 4 because it defines endpoint preparation artifacts and trust behavior.
- Stop after Stage 5 because endpoint-local file reads are safety-sensitive.
- Stop after Stage 6 because master orchestration and runtime topology change materially.
- Stop after Stage 7 if WPF behavior or cancellation semantics changed materially.
- Stop after Stage 8 for code/architecture review findings.
- Stop after Stage 9 before documentation closure.
- Stop after Stage 10 before moving the plan to completed.

## Implementation Stages

### Stage 1 - Characterize Current Pair-Serial Prepare Flow

Stage type: Verification / Characterization
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- No
- Reason: This stage should only add characterization tests or notes around existing behavior.

Runner may continue automatically after this stage:
- Yes
- Reason: Continue if characterization tests pass or fail only in the expected way and no code ownership decision is needed.

Goal:

Capture the current pair-serial behavior, current progress projection behavior, and current active task/cancellation behavior so later
stages can refactor safely.

Affected files/classes:

- `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
- `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
- `tests/AegisSync.Application.Tests/Services/WizardTaskServiceTests.cs`
- `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- `src/AegisSync.Application/Services/WizardTaskService.cs`

Concrete implementation steps:

1. Read current WPF prepare tests and identify tests already covering two-folder-pair flashes, progress rollback, and cancellation.
2. Add or update a failing characterization test that proves pair 2 currently starts as its own preflight/compare work item if the
   service-level director is not yet present.
3. Add or update a characterization test proving WPF currently drives the pair loop.
4. Add or update a characterization test proving progress aggregation lives in Presentation.
5. Add a service test showing a wizard scan task is still root-scoped, not run-scoped.
6. Record any existing uncommitted tests that already cover these behaviors in the stage completion notes.

Behavior that must remain unchanged:

- No production behavior changes in this stage.

Tests to add/update:

- Characterization tests only.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
```

Risks:

- Tests may overfit transient UI text. Prefer checking task orchestration and stable state transitions.

Rollback point:

- Remove characterization tests if later stages replace them with stronger service-level tests.

Stop/review criteria:

- Stop if the current behavior differs materially from the assumptions in this plan.

Documentation impact:

- None.

Follow-on actions:

- Stage 2 designs the Application-owned run-level preparation contract.

Final user test instructions impact:

- None yet.

Completion criteria:

- Current pair-serial behavior and ownership drift are captured well enough to protect the refactor.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
  - `tests/AegisSync.Application.Tests/Services/WizardTaskServiceTests.cs`
  - `.agents/implementation-plans/superseded/2026-06-03-master-endpoint-preparation-parallelization-plan.md`
- Implementation summary:
  - Added a Presentation characterization test proving the wizard currently drives all pair preparation serially from the UI path: pair preflight, left scan, right scan, plan, then the next pair.
  - Added an Application characterization test proving `WizardTaskService.StartScan` still creates a single-root scan task, not a run-scoped preparation task.
  - Reused existing Presentation progress tests as coverage that aggregate scan progress currently lives in `PreparationProgressScope` under Presentation.
- Tests added or updated:
  - `NextAsync_FromPairs_CurrentlyDrivesPairPreparationSeriallyFromPresentation`
  - `StartScan_CreatesRootScopedWizardTask`
- Verification run:
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
- Verification result:
  - Passed: Presentation tests, 198 total.
  - Passed: Application tests, 295 total.
- Final user test instructions updated: No. Stage 1 was characterization only.
- Deviations from plan:
  - Added passing characterization tests rather than intentionally failing tests; they record the current behavior without breaking Stage 1 verification.
- New risks or assumptions:
  - Stage 2 should treat existing Presentation progress coverage as a reminder to move progress semantics to Application/master-service code, not as an enduring ownership model.
- New open questions:
  - Stage 2 depends on approving or adjusting the plan's default transport/fallback/manifest-import decisions before implementation proceeds.
- Next recommended stage:
  - Stage 2 - Define Run-Level Preparation Director Contract, after the open-question defaults are accepted or revised.

### Stage 2 - Define Run-Level Preparation Director Contract

Stage type: Decision / Implementation
Status: Pending

User input required before this stage:
- No, unless naming or fallback behavior requires a product decision.

Review stop after this stage:
- Yes
- Reason: This stage defines the core Application contract that later stages depend on.

Runner may continue automatically after this stage:
- No
- Reason: Review the contract before wiring endpoint or UI behavior.

Goal:

Introduce the Application-level request/result/progress model for a run-level Preparation Director without changing endpoint behavior yet.

Affected files/classes:

- New Application models and interfaces under `src/AegisSync.Application/Services/` or a nearby folder following existing patterns:
  - `RunPreparationDirector` or `PreparationDirector`, following existing naming patterns
  - `PreparationRunRequest`
  - `PreparationRunResult`
  - `PreparationProgressSnapshot`
  - `PreparationSideProgress`
  - `PreparationPairInput`
  - `PreparationManifestResult`
  - `PreparationFailure`
- `WizardTaskDto` and `WizardTaskProgressDto` only if the current progress DTO cannot represent run-level preparation safely.
- `tests/AegisSync.Application.Tests/Services/`

Concrete implementation steps:

1. Define a request model containing job/profile identity, enabled folder pairs, compare mode, sync mode, endpoint identity or endpoint
   target info, and fallback policy.
2. Define a result model containing per-pair source manifest, destination manifest, plan result, aggregate counts, and failure details.
3. Define a progress snapshot that can represent:
   - master stats known/unknown;
   - endpoint stats known/unknown;
   - aggregate known files/bytes;
   - bytes processed by master;
   - bytes processed by endpoint;
   - total bytes processed;
   - effective system throughput over wall-clock time, including producer/queue wait time;
   - optional side-specific effective throughput for master and endpoint;
   - error count;
   - current phase;
   - cautious ETA text or machine-readable ETA confidence;
   - whether progress is partial, estimating, determinate, cancelling, completed, or failed.
4. Define how per-pair manifests remain distinct even though scheduling is run-level.
5. Define deterministic work ordering semantics for the local and endpoint preparation pipelines.
6. Define cancellation semantics: cancellation is requested once at the run-level and propagated to master and endpoint work.
7. Add tests for progress snapshot aggregation and status transitions independent of WPF.

Behavior that must remain unchanged:

- Existing scan/plan services continue to compile and pass tests.
- No endpoint-local reads are introduced in this stage.

Tests to add/update:

- Application tests for request validation, snapshot aggregation, and completion criteria.
- Tests should cover final-known-total gating, effective throughput including queue wait time, and
  deterministic completion criteria independent of WPF.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
```

Risks:

- Contract can become too broad. Keep it focused on preparation, not execution or report generation.
- UI-friendly strings can leak into Application. Prefer semantic fields plus optional user-facing summary text if existing DTOs require it.

Rollback point:

- Remove unused new preparation contract types before wiring.

Stop/review criteria:

- Stop if the contract cannot clearly express all-pairs progress without exposing UI mechanics.
- Stop if fallback policy is ambiguous.

Documentation impact:

- Record the contract decision in `.agents/context/decisions.md` during documentation stage, not necessarily here.

Follow-on actions:

- Stage 3 introduces the local preparation pipeline.

Final user test instructions impact:

- None yet.

Completion criteria:

- A narrow Application-owned preparation contract exists and is tested.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 3 - Build Local Streaming Preparation Pipeline

Stage type: Implementation
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: This changes scan pipeline shape and progress semantics.

Runner may continue automatically after this stage:
- No
- Reason: Review producer/consumer behavior before endpoint-local implementation.

Goal:

Create a reusable local preparation pipeline that can process multiple roots for one side using a stats task, a file-path producer,
and a hash consumer with bounded streaming while preserving deterministic FIFO work order.

Affected files/classes:

- `src/AegisSync.Application/Services/ScanService.cs`
- `src/AegisSync.Application/Ports/IFileSystemReader.cs`
- `src/AegisSync.Infrastructure/FileSystem/FileSystemReader.cs`
- `src/AegisSync.Infrastructure/Hashing/StreamingSha256HashCalculator.cs`
- New Application pipeline types:
  - `PreparationFileStatsWorker`
  - `PreparationFileProducer`
  - `PreparationHashWorker`
  - `PreparationWorkItem`
  - `PreparationManifestWriter`
- Tests under `tests/AegisSync.Application.Tests/Services/` and `tests/AegisSync.Infrastructure.Tests/`

Concrete implementation steps:

1. Add an Application-level abstraction for enumerating preparation work items across many roots while preserving `folderPairId` and side.
2. Add a stats worker that counts files/bytes/errors across all roots for one side without hashing.
3. Add a bounded FIFO queue/channel between file producer and hash consumer.
4. Add a hash consumer that writes manifest entries to the correct per-pair manifest session.
5. Ensure hashing can begin when the first file is produced.
6. Ensure producer completion and hash completion are separately observable.
7. Ensure queue completion with errors records errors and does not deadlock the consumer.
8. Keep memory bounded for large file counts.
9. Ensure progress throughput is based on effective consumer progress over elapsed wall-clock time,
   including time spent waiting for producer output.
10. Add tests for:
   - hashing starts before enumeration completes;
   - work items are produced and consumed in deterministic folder-pair/root/file order;
   - all roots are represented;
   - per-pair manifests remain separate;
   - errors are written to the correct manifest;
   - cancellation stops producer and consumer;
   - progress includes wait time when hash consumer waits for producer;
   - memory remains bounded and no complete-tree materialization is required before hashing starts.

Behavior that must remain unchanged:

- Existing CLI/root `ScanService.ScanAsync` behavior remains compatible.
- Existing manifest JSONL format remains compatible.
- Manifest entries should remain deterministic for a given input ordering.

Tests to add/update:

- Application unit tests for producer/consumer coordination.
- Infrastructure tests for real filesystem enumeration compatibility.
- Existing scan service tests must remain green.
- Ordering tests should use deterministic fixtures rather than depending on filesystem enumeration
  order where the platform does not guarantee it.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
```

Risks:

- Bounded queues can deadlock if producer exceptions do not complete the writer.
- Per-pair manifest writers must be closed exactly once.
- Progress samples can double count current-file bytes if file completion is handled incorrectly.

Rollback point:

- Keep `ScanService.ScanAsync` unchanged and remove the new pipeline if it cannot be made reliable.

Stop/review criteria:

- Stop if producer/consumer cancellation is not deterministic.
- Stop if manifests differ from existing scan output beyond allowed ordering/timestamp differences.

Documentation impact:

- Performance docs should later note streaming producer/consumer preparation.

Follow-on actions:

- Stage 4 defines endpoint preparation artifacts.

Final user test instructions impact:

- None yet.

Completion criteria:

- Master-local all-left-roots preparation can be expressed as one streaming side pipeline while preserving per-pair manifests.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 4 - Define Endpoint Preparation Artifacts and Trust Contract

Stage type: Decision / Implementation
Status: Pending

User input required before this stage:
- Conditional. Ask if file-based endpoint preparation artifacts are unsuitable or if an HTTP endpoint API is proposed instead.

Review stop after this stage:
- Yes
- Reason: Durable endpoint artifacts and trust behavior are safety-sensitive.

Runner may continue automatically after this stage:
- No
- Reason: Endpoint artifact contract must be reviewed before endpoint reads destination files.

Goal:

Define a narrow, inspectable endpoint-local preparation request/result/progress artifact contract.

Affected files/classes:

- New Application endpoint preparation models:
  - `EndpointPreparationRequest`
  - `EndpointPreparationResult`
  - `EndpointPreparationProgress`
  - `EndpointPreparationStatus`
- New or updated Infrastructure JSON readers/writers for endpoint preparation artifacts.
- Endpoint trust/signature services if the existing ready-marker trust service can be reused or adapted.
- Tests under `tests/AegisSync.Application.Tests/` and `tests/AegisSync.Infrastructure.Tests/`

Concrete implementation steps:

1. Define request fields:
   - schema version;
   - preparation run ID;
   - request ID;
   - job/profile identity;
   - folder-pair IDs;
   - endpoint identity;
   - destination roots local to endpoint;
   - hash algorithm;
   - created timestamp;
   - master identity;
   - key ID or trust identity;
   - signature/HMAC.
2. Define result fields:
   - schema version;
   - request ID;
   - status;
   - per-pair manifest paths or payload references;
   - file count;
   - error count;
   - total bytes;
   - failure code/message;
   - started/completed timestamps.
3. Define progress artifact/event fields:
   - files discovered;
   - files hashed;
   - bytes discovered;
   - bytes hashed;
   - current side/root/pair if safe to expose;
   - producer completed;
   - hash consumer completed;
   - total stats known;
   - error count.
4. Define fail-closed parsing for malformed, unsigned, unsupported, expired, or path-unsafe requests.
5. Define cleanup and recovery states for abandoned endpoint preparation requests.
6. Add contract and serialization tests.

Behavior that must remain unchanged:

- Existing staged payload ready markers and endpoint result artifacts remain compatible.
- Existing endpoint finalization is unaffected.

Tests to add/update:

- Contract serialization/deserialization tests.
- Trust validation tests for malformed/missing signatures.
- Path validation tests.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
```

Risks:

- Contract may accidentally become a general remote command.
- Path policy may be under-specified.

Rollback point:

- Remove unused endpoint preparation artifacts before endpoint execution wiring.

Stop/review criteria:

- Stop if authorization, restricted paths, or artifact storage location are unclear.

Documentation impact:

- Record the endpoint preparation artifact contract in architecture docs after implementation.

Follow-on actions:

- Stage 5 implements endpoint-local destination pipeline execution.

Final user test instructions impact:

- Add artifact names and locations once implemented.

Completion criteria:

- Endpoint preparation request/result/progress artifacts are narrow, inspectable, signed/trusted, and tested.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 5 - Implement Endpoint-Local Destination Preparation

Stage type: Implementation
Status: Pending

User input required before this stage:
- No, if Stage 4 contract was approved.

Review stop after this stage:
- Yes
- Reason: Endpoint-local reads and endpoint job lifecycle are safety-sensitive.

Runner may continue automatically after this stage:
- No
- Reason: Requires safety review before master orchestration uses it.

Goal:

Teach the endpoint service to process trusted destination preparation requests by running the local streaming preparation pipeline
against RIGHT/destination roots.

Affected files/classes:

- `src/AegisSync.Application/Services/EndpointService.cs`
- `src/AegisSync.Application/Services/EndpointRecoveryService.cs`
- Endpoint claim/event/result log types.
- New endpoint preparation artifact readers/writers.
- `src/AegisSync.Service/Program.cs`
- Endpoint role wiring.
- Tests under Application, Infrastructure, and Service test projects.

Concrete implementation steps:

1. Add endpoint service polling/claiming for preparation request artifacts.
2. Validate trusted-master signature before reading destination paths.
3. Enforce optional restricted-path policy before reading destination paths.
4. Run endpoint stats, file producer, and hash consumer tasks over all requested RIGHT roots with
   deterministic FIFO work ordering.
5. Write per-pair destination manifests or manifest payload references.
6. Write progress updates at a throttled cadence.
7. Write terminal result artifact on success, failure, or cancellation.
8. Handle service shutdown so in-flight endpoint preparation is cancellable and recoverable.
9. Add tests for:
   - successful endpoint-local manifest generation;
   - deterministic endpoint work ordering across requested destination roots;
   - unauthorized request rejection;
   - restricted-path rejection;
   - malformed request rejection;
   - scan error entries;
   - effective endpoint throughput includes producer/queue wait time;
   - cancellation;
   - shutdown/recovery classification;
   - no destination mutation during preparation.

Behavior that must remain unchanged:

- Endpoint staged payload verification/finalization remains unchanged.
- Endpoint does not decide sync policy.

Tests to add/update:

- Endpoint service tests.
- Endpoint recovery tests.
- Infrastructure artifact tests.
- Service role wiring tests if needed.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Risks:

- Endpoint preparation could read outside allowed roots if path normalization is wrong.
- Result artifacts could reference paths unavailable to the master.
- Interrupted endpoint jobs could leave manifests that look complete but are not trustworthy.

Rollback point:

- Disable preparation request claiming and leave artifacts ignored.

Stop/review criteria:

- Stop if trust, restricted-path, cancellation, or recovery tests are incomplete.

Documentation impact:

- Endpoint preparation lifecycle must be documented after wiring.

Follow-on actions:

- Stage 6 wires master-side run-level orchestration.

Final user test instructions impact:

- Add endpoint artifact inspection steps.

Completion criteria:

- Endpoint can produce trusted destination preparation manifests locally without modifying destination files.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 6 - Implement Master Preparation Director Orchestration

Stage type: Implementation
Status: Pending

User input required before this stage:
- Conditional. Ask before implementing any fallback that reads endpoint-backed destination contents from the master.

Review stop after this stage:
- Yes
- Reason: This changes runtime topology and core prepare-run ownership.

Runner may continue automatically after this stage:
- No
- Reason: Requires integrated verification and review.

Goal:

Move prepare-run orchestration from WPF/pair loop into a master-side `RunPreparationDirector` or
equivalent Application service that runs all LEFT roots locally, delegates all RIGHT roots to
endpoint preparation where supported, imports endpoint manifests, and builds the combined review
plan.

Affected files/classes:

- New `RunPreparationDirector`, `PreparationDirector`, or equivalent Application service.
- `src/AegisSync.Application/Services/WizardEngineService.cs`
- `src/AegisSync.Application/Services/WizardTaskService.cs`
- `src/AegisSync.Service/Http/MasterEngineEndpoints.cs`
- `src/AegisSync.Service/Program.cs`
- `src/AegisSync.Infrastructure/Control/HttpMasterControlClient.cs`
- `src/AegisSync.Application/Ports/IMasterControlClient.cs`
- Tests under Application, Service, and Presentation.

Concrete implementation steps:

1. Add a master service method/task that accepts all enabled folder pairs for one preparation run.
2. Start the master LEFT/source side pipeline for all pairs.
3. Submit the endpoint RIGHT/destination side preparation request for all endpoint-backed pairs.
4. Poll/read endpoint progress and terminal results.
5. Aggregate master and endpoint progress into `PreparationProgressSnapshot`, including effective
   system throughput measured over elapsed wall-clock time with producer wait included.
6. Wait for both stats tasks before reporting final known totals.
7. Wait for both producers to complete and both hash consumers to drain their queues before
   finalizing scan/hash work.
8. Import/copy endpoint-produced destination manifests into master scratch if required by existing plan code.
9. Build per-pair plans from matching source/destination manifests.
10. Build/load the combined review plan exactly as current plan review expects.
11. Expose cancellation that cancels both master and endpoint work.
12. Preserve master-only/local behavior for jobs without endpoint-backed destination roots.
13. Add tests for:
    - all pairs are scheduled at run start;
    - pair 2 does not wait for pair 1 plan generation before its scan/hash is eligible;
    - master and endpoint work overlap;
    - effective system throughput includes producer/queue wait time rather than raw hash-loop speed;
    - progress totals include all folder pairs;
    - endpoint failure is visible;
    - cancellation propagates;
    - combined plan review remains correct.

Behavior that must remain unchanged:

- Existing per-pair compare/plan semantics remain unchanged.
- Plan review receives the same logical plans/actions as before.
- Master-only local jobs still work.

Tests to add/update:

- Application orchestration tests.
- Service HTTP/task contract tests.
- Presentation tests adjusted to consume run-level preparation task snapshots.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
```

Risks:

- The director can become too large. Keep endpoint submission/polling, progress aggregation, and plan building in cohesive collaborators.
- Combined plan review may assume plans arrive one pair at a time.
- Too many endpoint requests can be created for many folder pairs. Start with one endpoint preparation request per run per endpoint.

Rollback point:

- Keep existing WPF pair loop and master-only scan task path while the director is disabled.

Stop/review criteria:

- Stop if fallback policy needs user decision.
- Stop if plan review cannot consume director results without broad UI changes.

Documentation impact:

- Architecture docs must change after this lands.

Follow-on actions:

- Stage 7 simplifies WPF into an observer of run-level preparation.

Final user test instructions impact:

- Add master/endpoint startup and artifact inspection commands once exact surfaces exist.

Completion criteria:

- Master can prepare a multi-folder-pair run through one service-owned preparation task.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 7 - Convert WPF Step 1 to Observe Run-Level Preparation

Stage type: Implementation / Verification
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop if user-visible labels or ETA wording need product review.

Runner may continue automatically after this stage:
- Yes, if tests pass and UI behavior matches the existing user-approved direction.

Goal:

Remove pair-loop orchestration and progress inference from WPF. WPF should request preparation, observe snapshots, render stable Step 1
state, cancel the run-level task, and show the combined review plan when ready.

Affected files/classes:

- `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
- `src/AegisSync.Presentation.Wpf/Behaviors/AnimatedProgressBar.cs`
- Presentation tests.
- WPF tests if XAML/behavior changes.

Concrete implementation steps:

1. Replace WPF pair-by-pair preparation loop with a call to the run-level preparation task.
2. Remove Presentation-owned aggregate scan accounting that duplicates Application/master progress semantics.
3. Keep display smoothing and throttling as UI mechanics only.
4. Render progress fields from the preparation snapshot:
   - read bytes;
   - errors;
   - ETA;
   - speed;
   - estimating/known totals;
   - cancellation/failure state.
5. Avoid displaying current filename during normal concurrent preparation. Include filename/path details only in error summaries.
6. Ensure Step 1 does not repaint from scratch between pairs.
7. Ensure progress bar never visibly resets when later folder-pair work begins.
8. Ensure text update cadence remains calm: progress bar can animate smoothly, average/speed/ETA updates are throttled.
9. Add tests for:
   - no pair 2 transient screens;
   - no progress rollback;
   - no current filename during normal concurrent preparation;
   - cancellation calls run-level cancel;
   - final combined review appears once preparation completes.

Behavior that must remain unchanged:

- Previously approved Step 1 wording remains where still applicable.
- WPF remains responsive.
- Review plan button enables only when preparation is complete and reviewable.

Tests to add/update:

- Presentation tests.
- WPF behavior tests if binding or animation behavior changes.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```

Risks:

- Removing WPF pair orchestration may break current wizard state assumptions.
- UI tests can become brittle if they assert exact transient text.

Rollback point:

- Keep the old WPF pair loop behind a temporary fallback until the run-level task path passes tests.

Stop/review criteria:

- Stop if the UI needs new wording or if ETA semantics are not clear.

Documentation impact:

- UI behavior docs must be updated.

Follow-on actions:

- Stage 8 performs code and architecture review.

Final user test instructions impact:

- Update UI observation steps.

Completion criteria:

- WPF no longer orchestrates folder-pair preparation and no longer exposes pair 2 as a visible phase.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 8 - Code Review and Architecture Review

Stage type: Review
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: Cross-layer endpoint and runtime topology changes require explicit review disposition.

Runner may continue automatically after this stage:
- No
- Reason: High-severity findings may require owner decision.

Goal:

Review implementation for safety, layering, endpoint trust, restricted-path policy, artifact durability, cancellation/recovery, progress
ownership, and UI boundaries.

Affected files/classes:

- All files changed in Stages 1-7.

Concrete implementation steps:

1. Use `.agents/skills/code-review/SKILL.md`.
2. Use `.agents/skills/architecture-review/SKILL.md`.
3. Check that Application owns preparation orchestration and progress semantics.
4. Check that Endpoint owns endpoint-local destination reads and enforces trust/policy first.
5. Check that WPF only observes and controls.
6. Check that file formats and artifacts are inspectable and fail-closed.
7. Resolve accepted findings or record explicit deferrals.
8. Re-run focused tests after fixes.

Behavior that must remain unchanged:

- No new feature behavior beyond review fixes.

Tests to add/update:

- Tests for accepted review findings.

Verification commands or manual checks:

```powershell
dotnet test AegisSync.slnx -nodeReuse:false
```

Risks:

- Review may require changing endpoint artifacts or fallback policy.

Rollback point:

- Disable endpoint-local preparation wiring while preserving tests and review notes.

Stop/review criteria:

- Stop if high-severity safety, topology, artifact, or cancellation findings remain unresolved.

Documentation impact:

- Review findings drive Stage 9.

Follow-on actions:

- Stage 9 runs full verification and manual dry-run preparation if possible.

Final user test instructions impact:

- Include any new safety/failure checks identified by review.

Completion criteria:

- Review findings have disposition and no unresolved high-severity issues remain.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 9 - Integrated Verification

Stage type: Verification
Status: Pending

User input required before this stage:
- No, unless manual topology setup needs machine-specific credentials or paths.

Review stop after this stage:
- Yes
- Reason: Integrated verification gates documentation closure.

Runner may continue automatically after this stage:
- No
- Reason: Failures may require implementation stages to be revisited.

Goal:

Verify the complete preparation pipeline across automated tests and at least one manual or semi-manual master/endpoint scenario.

Affected files/classes:

- No source files expected unless verification reveals defects.

Concrete implementation steps:

1. Run Application tests.
2. Run Infrastructure tests.
3. Run Service tests.
4. Run Presentation tests.
5. Run WPF tests sequentially with temp output if needed.
6. Run full solution build with `-nodeReuse:false` and temp `OutDir` if Visual Studio locks outputs.
7. Run a local two-folder-pair scenario if feasible.
8. Inspect artifacts for source manifests, endpoint destination manifests, plans, endpoint results, and progress records.
9. Record verification evidence in the plan runner update.

Behavior that must remain unchanged:

- Verification-only unless defects are found.

Tests to add/update:

- Add regression tests only for defects found during verification.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -m:1
```

Risks:

- Full WPF test/build can fail due to locked outputs rather than code defects. Use temp output and sequential execution.

Rollback point:

- Revert or disable the latest failing stage.

Stop/review criteria:

- Stop if automated verification fails.
- Stop if manual topology cannot be tested and the remaining risk is high.

Documentation impact:

- Verification outcomes must be reflected in Stage 10 docs.

Follow-on actions:

- Stage 10 documentation refresh and closure.

Final user test instructions impact:

- Update final instructions with exact commands and artifact names observed.

Completion criteria:

- Automated verification passes and manual or semi-manual topology behavior is either verified or clearly documented as requiring user test.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 10 - Documentation Refresh and Plan Closure

Stage type: Documentation / Cleanup
Status: Pending

User input required before this stage:
- No, unless implementation and documentation disagree.

Review stop after this stage:
- Yes
- Reason: Plan closure must be reviewed before moving to completed.

Runner may continue automatically after this stage:
- No
- Reason: This is the closure stage.

Goal:

Update durable docs and `.agents/context` so the documented architecture matches the implemented master/endpoint preparation pipeline.

Affected files/classes:

- `README.md` if startup/setup behavior changes.
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/AegisSync-Requirements.md` if endpoint preparation is now a formal capability.
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`
- This implementation plan.

Concrete implementation steps:

1. Use `.agents/skills/documentation-refresh/SKILL.md`.
2. Document the Preparation Director and master/endpoint preparation pipelines.
3. Document that WPF observes run-level preparation snapshots and does not drive pair loops.
4. Document endpoint-local destination preparation trust, restricted-path, progress, result artifacts, and failure behavior.
5. Document fallback behavior honestly.
6. Update final user test instructions with the exact implemented commands and artifact paths.
7. Run cross-reference checks.
8. Recommend moving this plan to `.agents/implementation-plans/completed/` only after implementation, verification, and user acceptance.

Behavior that must remain unchanged:

- Documentation-only unless docs reveal a source inconsistency requiring user approval.

Tests to add/update:

- None unless source/project files change.

Verification commands or manual checks:

```powershell
rg -n "Preparation Director|endpoint-local preparation|preparation pipeline|scan/hash|parallel" README.md docs .agents
git diff --check
```

Risks:

- Docs may overstate endpoint-local preparation support before all modes are implemented.

Rollback point:

- Revert inaccurate documentation edits.

Stop/review criteria:

- Stop if docs and implementation disagree.

Documentation impact:

- This is the documentation stage.

Follow-on actions:

- Move the plan to completed after user acceptance.

Final user test instructions impact:

- Must be finalized before closure.

Completion criteria:

- Durable docs and `.agents/context` accurately describe the implemented preparation pipeline and remaining limitations.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

## Overall Verification Strategy

Automated verification:

- Application tests for preparation contracts, pipeline coordination, progress aggregation, cancellation, endpoint contract validation,
  and plan orchestration.
- Infrastructure tests for filesystem enumeration, bounded pipeline behavior, manifest persistence, endpoint preparation artifacts,
  and JSON/JSONL compatibility.
- Service tests for master task endpoints, endpoint role wiring, endpoint authorization, restricted-path enforcement, endpoint result
  polling/import, cancellation, and recovery.
- Presentation tests for WPF observing run-level preparation, no pair 2 transient screen, no progress rollback, no normal current
  filename display, cancellation, and plan review transition.
- WPF tests for progress-bar binding/animation only where stable and not brittle.
- Full solution build/test before closure, using `-nodeReuse:false` and temp output for WPF when needed.

Manual verification:

- Run a two-folder-pair job with enough large data to observe Step 1.
- Confirm pair 2 does not appear as a separate UI phase.
- Confirm endpoint-local destination preparation artifacts exist.
- Confirm no destination files are modified during preparation.
- Confirm cancellation/failure behavior is visible and safe.

Do not claim verification passed unless it was actually run.

## Follow-on Reviews and Documentation

- `code-review` is required because this is cross-layer, endpoint-sensitive, cancellation-sensitive, and artifact-sensitive.
- `architecture-review` is required because ownership, runtime topology, service boundaries, and UI boundaries change.
- `documentation-refresh` is required before closure because the implemented behavior changes architecture, progress semantics,
  endpoint capabilities, and project state.

## Documentation Impact

Expected documentation updates after implementation:

- System architecture: Preparation Director and master/endpoint preparation pipeline lifecycle.
- Requirements or implementation plan docs: endpoint-local preparation capability and safety/failure behavior.
- Performance design: all-pairs preparation, bounded queues, source/destination concurrency, and ETA assumptions.
- UI behavior: Step 1 run-level progress semantics and no pair-specific transient states.
- Project guide: local development topology, startup commands, `-nodeReuse:false` testing guidance if command examples change.
- `.agents/context`: architecture, decisions, progress, and handoff.

## Open Questions

1. Should endpoint-local preparation use file-based endpoint job/result artifacts as the default transport?
   - Suggested default: Yes. It preserves inspectability and avoids adding a new endpoint network API.
2. When endpoint-local preparation is unavailable, should endpoint-backed jobs fail visibly or allow explicit master-over-network fallback?
   - Suggested default: fail visibly unless the profile/job explicitly allows fallback.
3. Should one endpoint preparation request cover all folder pairs for that endpoint in a run, or should there be one request per folder pair?
   - Suggested default: one request per endpoint per run, containing all relevant destination roots, to avoid pair 2 becoming a visible phase.
4. Should source and destination each start with one producer and one hash consumer, or should hashing be internally parallel per side?
   - Suggested default: one producer and one hash consumer per side first. Add bounded internal parallelism only after measurement.
     If later parallelism is added, preserve deterministic manifest/review ordering with explicit sequence numbers or an equivalent
     reviewed ordering mechanism.
5. Should endpoint preparation manifests be imported into master scratch or referenced from endpoint result artifacts?
   - Suggested default: import/copy endpoint-produced manifests into master scratch so existing plan code can consume local manifest paths.
6. How should ETA combine master and endpoint throughput?
   - Suggested default: compute aggregate effective system progress from total bytes processed over wall-clock time, including time hash
     consumers spend waiting for producers. Keep ETA cautious until both stats totals are known.
7. Should normal progress display include current file names?
   - Suggested default: no. Concurrent preparation makes a single filename misleading. Include current path only in errors/failures.

## Completion Log

- 2026-06-03: Created initial plan after Large File Test revealed source/destination task concurrency and endpoint-local hashing gap.
- 2026-06-03: Refined plan to target all-folder-pair run-level preparation with separate master and endpoint stats/path/hash pipelines,
  a master-side Preparation Director, endpoint-local destination preparation, and WPF as an observer only.
- 2026-06-04: Clarified alignment with the original six-worker model: master/endpoint stats, ordered file-path producers, ordered hash
  consumers, a service-owned preparation director, effective system speed that includes producer/queue wait time, and Stage 1 completion
  only after stats, producers, hash consumers, and durable manifests are complete.
