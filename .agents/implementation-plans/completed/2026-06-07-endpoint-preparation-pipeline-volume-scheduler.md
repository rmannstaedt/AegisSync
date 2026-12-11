# Implementation Plan: Endpoint Preparation Pipeline And Volume Scheduler

Status: Active - implementation complete; awaiting approval to archive
Created: 2026-06-07
Last updated: 2026-06-07
Owner/context: Codex / Ruben
Plan file: `.agents/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`

Related docs:
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ResumeRecoveryDesign.md`
- `docs/AegisSync-SafetyRequirements.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/ui-design-standards.md`
- `.agents/standards/ui-mechanics.md`

Related skills:
- `architecture-review` when validating the endpoint/orchestrator ownership split.
- `code-review` after the implementation because this changes endpoint scheduling, orchestration, contracts,
   and UI progress behavior.
- `documentation-refresh` after implementation because runtime topology and Step 1 progress semantics change.
- `plan-runner` for staged execution.
- `refactor-planning` if any stage reveals that current endpoint-work classes need broader decomposition before safe
  implementation.

## Goal

Make run preparation a pair-level pipeline where endpoints scan metadata concurrently across independent volumes,
serialize work per endpoint-local volume, and publish separate metadata-scan and content-hash progress so Step 1
is truthful and useful.

## Non-goals

- Do not let endpoints decide sync policy, copy direction, suspicious-batch policy, or plan actions.
- Do not weaken endpoint-work authorization, trusted-orchestrator checks, restricted-path checks, staging safety,
  verification safety, or failure durability.
- Do not implement deletion behavior or any new destructive plan action.
- Do not make the UI perform endpoint work or long-running hashing/scanning.
- Do not use file-size-only comparison; Fast compare remains size plus modified timestamp.
- Do not require durable compatibility with existing internal test job artifacts beyond clean failure/cleanup behavior;
  the project is still in internal test phase.

## Assumptions

- The endpoint owns endpoint-local execution order, concurrency, throttling, and local resource protection.
- The orchestrator owns policy: which roots to scan, when a folder pair has enough metadata to compare, which targeted
  hash requests are needed, and final plan assembly.
- For Fast compare, endpoint "read" means metadata enumeration only: paths, sizes, modified timestamps, status/errors,
  and directory walking. It does not mean file payload bytes were read.
- For Checksum compare, endpoint "hashed" means endpoint-local file content was read and hashed.
- Windows volume identity should be used as the primary endpoint-local work-lane key when it can be resolved.
  Fallbacks must be conservative.
- Same-volume work is sequential. Different-volume work may run concurrently.
- Metadata scan work and hash work share the same per-volume lane. A hash request for a busy volume waits behind that
  volume's current metadata/hash work.
- The endpoint should cap the number of concurrent actions to a reasonable number to avoid resource exhaustion,
  but the exact cap is an implementation detail. The cap may be configurable for testing or future tuning, but a simple
  fixed cap of 4 is fine for initial implementation.
- Before continuing from this plan in a later session, verify that these assumptions still match the current code, tests,
  documentation, and git status.

## Current Problem

Step 1 currently overloads one progress model and one UI label. It can say `Read: 25.85 GB of 25.85 GB` for metadata-only
work, which implies payload bytes were read when only file metadata was scanned. In mixed Fast/Checksum preparation, the
same counter can later show a smaller value for actual hash work, which looks like progress went backwards. The UI can then
spend a long time "Building plan..." without a meaningful ETA because metadata discovery, content hashing, manifest import,
and plan construction are not modeled as distinct observable work.

The current preparation flow also waits too broadly. Metadata collection is endpoint-local and can be independent per
root/volume, but the orchestrator currently receives endpoint preparation results at a coarser granularity. A fast root
pair should be able to advance to compare and optional targeted hashing while unrelated slow root pairs are still scanning
metadata.

## Refactor Verdict

Justified.

This is not only UI wording. The system needs a clearer cross-layer contract for preparation work kinds and endpoint-local
scheduling ownership. The refactor is justified because it removes misleading progress semantics, preserves the
endpoint/orchestrator boundary, and enables safe concurrency that matches the runtime topology.

## Desired End State

- Endpoint preparation work is submitted and observed at folder-pair/root granularity.
- Each endpoint schedules local endpoint-work operations through volume lanes:
  - resolve Windows volume identity where possible;
  - fall back to drive root or UNC share root when identity cannot be resolved;
  - fall back to a conservative normalized root key when neither can be resolved;
  - run one operation per lane at a time;
  - allow different lanes to run concurrently.
- The orchestrator pipelines preparation:
  - submit metadata scan work for all enabled folder pairs;
  - as soon as both sides of one folder pair have metadata manifests, compare that pair;
  - for Fast pairs, build that pair's plan without hashing;
  - for Checksum pairs, submit targeted endpoint-local hash work only for the sides/files that need content hashes;
  - build the pair plan after required hash manifests are imported;
  - assemble final plans in stable folder-pair order.
- Step 1 UI separates:
  - `Scanning metadata` / `Scanned metadata` for Fast/metadata work;
  - `Hashing content` / `Hashed content` for Checksum/content work;
  - one preparation ETA line based on active work, not two competing ETAs.
- The UI no longer says `Read` for metadata enumeration.
- Progress never appears to move backwards because metadata-represented bytes and content-hashed bytes are separate metrics.

## Final User Test Instructions

Prerequisites/setup:
- Start the orchestrator and both endpoints (`firebird` and `aegis`) as usual.
- Use a test job with at least two folder pairs:
  - one Fast pair with files that represent substantial data;
  - one Checksum pair with at least one large file;
  - if possible, place pairs on different Windows volumes to observe concurrent lanes.

User actions or CLI commands:
- Open AegisSync.
- Run the mixed Fast/Checksum test job.
- Watch Step 1 until the Review plan button becomes available.
- Repeat once with two folder pairs on the same physical volume if practical.

Expected successful result:
- Step 1 does not show a `Read:` line for metadata scanning.
- Fast work is reported as metadata scanning/scanned, with file count and data represented.
- Checksum work is reported as content hashing/hashed, with bytes hashed and expected bytes.
- The preparation progress bar does not jump backwards.
- One ETA is shown once enough active work has been measured; if metadata totals are still unknown, the ETA may say
  estimating until a real estimate is possible.
- If one folder pair finishes metadata quickly, the orchestrator can compare/advance that pair while slower pairs
  continue scanning.
- Work on different endpoint-local volumes can proceed concurrently.
- Work on the same endpoint-local volume is serialized by the endpoint.
- The plan review page shows correct actions and compare reasons.
- If one folder pair fails during preparation while another succeeds, Step 1/Prepare shows the
  skipped-pair warning before Plan review, and the failed pair contributes no plan actions or
  submitted job actions.

Expected safety/failure result, if relevant:
- Unauthorized endpoint-work requests are still rejected.
- Restricted-path policy still blocks paths outside allowed roots when enabled.
- Endpoint failures still become durable failed endpoint-work artifacts.
- Preparation cancellation remains explicit and does not leave active `.processing.json` claims in limbo.

Artifacts, reports, logs, or UI state to inspect:
- Step 1 progress text.
- Endpoint console logs, especially `volumeLane` scheduling messages.
- Endpoint-work `working`, `completed`, and `failed` artifacts for metadata and hash operations.
- Retained review plan artifacts for the run.

Cleanup/reset steps:
- Cancel or close any test run only through AegisSync controls.
- If endpoint-work roots contain failed artifacts from intentional tests, keep them unless the user explicitly approves
  cleanup.

Post-completion user test:
- Mandatory after plan completion. The runner has no remaining implementation work after completion, but the user should still run the mixed Fast/Checksum scenario above to validate real disk/volume behavior.

## Correct Ownership / Boundary

- Orchestrator/Application policy: folder-pair readiness, metadata comparison, targeted hash selection, plan assembly,
  suspicious-batch checks, and durable job/preparation status.
- Endpoint/Application service behavior: authorized endpoint-work execution, local scan/hash/finalization operations,
  per-volume scheduling policy, cancellation, local failures, and durable endpoint-work progress/result artifacts.
- Infrastructure implementation detail: Windows volume identity resolution and filesystem-specific path/volume APIs.
- Presentation/UI behavior: truthful Step 1 wording, split metadata/hash metrics, one preparation ETA, and no misleading
  `Read` label.

## Behavior-Preserving Boundary

- Existing safety rules remain unchanged: endpoint authorization, optional restricted paths, failure durability, checksum
  verification, finalization preconditions, and no default deletion.
- Fast compare remains size plus modified timestamp.
- Checksum compare remains endpoint-local hashing; the orchestrator never hashes endpoint-local file contents on behalf of
  an endpoint.
- Plan review remains the gate before execution.
- UI still controls and observes; it does not perform endpoint work.
- Existing completed/failed endpoint-work artifacts remain inspectable JSON/JSONL style artifacts.
- Existing tests for run execution, deep verify, plan review, and endpoint authorization should continue to pass, subject
  to intentional progress-contract updates.

## Affected Areas

Likely affected files/classes:

- `src/AegisSync.Application/Models/EndpointWorkContracts.cs`
  - Add explicit preparation progress fields for metadata scan and content hash metrics.
- `src/AegisSync.Application/Ports/IEndpointPreparationWorker.cs`
  - Confirm or adjust contract for root-granular metadata/hash operations.
- `src/AegisSync.Application/Services/RunPreparationDirector.cs`
  - Change from broad phase batching to pair-level pipeline and targeted hash dispatch as soon as each pair is ready.
- `src/AegisSync.Application/Services/WizardTaskService.cs`
  - Project split preparation metrics into `WizardTaskProgressDto` or a richer preparation snapshot for UI consumption.
- `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - Ensure scan/hash progress preserves metadata versus hash semantics.
- `src/AegisSync.Application/Services/EndpointWorkRunner.cs`
  - Introduce or integrate endpoint-local per-volume scheduling. If this file is too broad, create a focused scheduler class instead.
- `src/AegisSync.Application/Ports/IEndpointVolumeIdentityResolver.cs`
  - New port for resolving endpoint-local volume lane keys.
- `src/AegisSync.Infrastructure/FileSystem/WindowsVolumeIdentityResolver.cs`
  - New Windows implementation using volume identity APIs when possible.
- `src/AegisSync.Service/Roles/EndpointHostedService.cs`
  - Composition point for injecting the scheduler/resolver into endpoint work execution.
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
  - Replace overloaded `Read` text with metadata/hash labels and one ETA.
- `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
  - Adjust layout only if the split metrics need an extra line.
- Tests under:
  - `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkRunnerTests.cs` or new scheduler tests
  - `tests/AegisSync.Infrastructure.Tests/FileSystem/WindowsVolumeIdentityResolverTests.cs`
  - `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/`

## Risks

- Highest-risk step: changing preparation orchestration from broad phase batching to pair-level pipelining.
- Likely regression points:
  - plan order;
  - mixed Fast/Checksum hash selection;
  - progress aggregation;
  - endpoint-work cancellation/recovery;
  - restricted-path checks;
  - endpoint-work result import and validation.
- Data or artifact compatibility risks:
  - endpoint progress/result schema changes must be additive when practical;
  - internal test artifacts may be cleaned manually if stale schema artifacts confuse local testing.
- Dependency-injection or runtime topology risks:
  - Windows volume resolver must stay in Infrastructure;
  - Application may depend only on an abstraction.
- User-visible behavior risks:
  - ETA may become less frequent but more honest;
  - Step 1 text changes must be clear and stable.
- Tests that should catch regressions:
  - orchestration pipeline tests;
  - per-volume scheduler tests;
  - mixed Fast/Checksum progress projection tests;
  - endpoint authorization/recovery tests.
- Rollback strategy:
  - revert pipeline changes stage by stage;
  - keep progress-contract changes isolated from scheduler changes where possible;
  - preserve existing non-pipelined preparation path until Stage 4 completes, if practical.

## Execution Control

Codex may execute this plan stage by stage using the `plan-runner` skill.

Codex must stop before proceeding when:

* an open question affects the current or next stage;
* tests or verification fail;
* verification cannot be run and the stage is risky;
* implementation differs materially from the plan;
* a new design or safety decision is discovered;
* public behavior, durable formats, safety guarantees, dependency direction, or runtime topology may change;
* a review stop point is reached;
* user testing or manual verification is required.

Open questions are decision gates. Codex must ask the user for input before implementing behavior that depends on them.

The runner may continue automatically from one stage to the next only when the completed stage explicitly allows it,
verification passes, and no stop condition applies.

Before the plan is completed or archived, the runner must update **Final User Test Instructions**
so the user knows exactly how to test the fully implemented result and whether that user test is
mandatory after completion.

## Runner State

Next stage: Move plan to completed after user approval.
Last runner update: 2026-06-07 / Stage 6 completed; stopping for final plan-completion and archival approval.

## Review Stop Points

- Stop after Stage 1 because preparation DTO/progress semantics affect public UI behavior and service contracts.
- Stop after Stage 2 because endpoint runtime scheduling and volume identity handling affect topology and local resource behavior.
- Stop after Stage 4 because orchestrator preparation pipelining changes workflow ownership and failure/cancellation behavior.
- Stop after Stage 5 for user-facing UI review.
- Stop after Stage 6 before recommending plan completion.

## Implementation Stages

### Stage 1 - Preparation Progress Contract And Terminology

Stage type: Implementation
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: Adds or changes progress contract semantics used across Application, Infrastructure, Service, and Presentation.

Runner may continue automatically after this stage:
- No
- Reason: The user should confirm the new Step 1 terms before deeper orchestration changes.

Goal:

Create explicit preparation progress semantics for metadata scanning versus content hashing, and stop using `Read` for
metadata enumeration.

Affected files/classes:

- Modify: `src/AegisSync.Application/Models/EndpointWorkContracts.cs`
- Modify: `src/AegisSync.Application/Services/RunPreparationDirector.cs`
- Modify: `src/AegisSync.Application/Services/WizardTaskService.cs`
- Modify: `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- Test: `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
- Test: `tests/AegisSync.Application.Tests/Services/WizardTaskServiceTests.cs`
- Test: `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`

Concrete implementation steps:

1. Add tests that reproduce the current misleading behavior:
   - Fast metadata-only preparation must not be reported as content bytes hashed.
   - Mixed Fast/Checksum preparation must not show progress going from all bytes complete to fewer bytes complete.
   - Step 1 must not contain `Read:` for metadata scan progress.
2. Extend preparation snapshot/progress models with separate aggregate fields for:
   - metadata files scanned;
   - metadata data represented, in bytes;
   - metadata expected files/data represented when known;
   - content files hashed;
   - content bytes hashed;
   - content bytes expected when known.
3. Keep the existing fields only where needed for compatibility during the refactor, but stop using them as the UI source of
   truth for Step 1.
4. Update `RunPreparationDirector` snapshot tracking so metadata-only requests populate metadata counters, not hash counters.
5. Update `WizardTaskService.BuildRunPreparationProgress` to preserve the split metrics in a DTO shape the UI can consume.
   If `WizardTaskProgressDto` becomes too overloaded, add a `RunPreparationProgressDto` to `WizardTaskDto` rather than encoding
   all preparation-specific state into generic byte fields.
6. Update `WizardStepViewModels` labels:
   - active metadata: `Scanning metadata: ...`;
   - completed metadata: `Scanned metadata: ...`;
   - active hash: `Hashing content: ...`;
   - completed hash: `Hashed content: ...`.
7. Keep one ETA line, but allow it to say `ETA: estimating` only when there is active work and no reliable rate yet.

Behavior that must remain unchanged:

- Endpoint-local hashing remains endpoint-local.
- Fast compare remains size plus modified timestamp.
- Step 2 still opens only after the review plan is ready.
- Existing run-preparation cancellation/failure behavior remains explicit.

Tests to add/update:

- `PrepareAsync_FastCompareReportsMetadataScanWithoutHashingContent`
- `PrepareAsync_MixedFastAndChecksumProgressDoesNotMoveBackwards`
- `BuildRunPreparationProgress_SeparatesMetadataAndHashMetrics`
- `CompareStep_LiveScanProgress_UsesMetadataAndHashLabelsInsteadOfRead`
- Update existing Step 1 ETA tests to use the new labels.

Verification commands or manual checks:

- `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RunPreparationDirectorTests|FullyQualifiedName~WizardTaskServiceTests" -nodeReuse:false`
- `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests" -nodeReuse:false`
- `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`

Risks:

- The generic wizard progress DTO may become confusing if too many preparation-specific fields are added directly.
- Existing tests may assume `BytesProcessed` means all preparation bytes.

Rollback point:

- Revert the progress model and UI wording changes before starting Stage 2.

Stop/review criteria:

- Stop if the contract shape requires a durable artifact schema change beyond additive progress fields.
- Stop if UI wording becomes ambiguous between represented data and hashed content.

Documentation impact:

- Update docs in Stage 6 after implementation is proven.

Follow-on actions:

- Use Stage 2 for endpoint-local scheduling after progress semantics are clear.

Final user test instructions impact:

- Adds the expected `Scanning metadata`, `Scanned metadata`, `Hashing content`, and `Hashed content` labels.

Completion criteria:

- Tests demonstrate split metrics.
- No Step 1 `Read:` label remains for preparation.
- Build passes.

Runner completion/update:
- Completed on: 2026-06-07
- Files changed:
  - `src/AegisSync.Application/Models/EndpointWorkContracts.cs`
  - `src/AegisSync.Application/Ports/IOrchestratorControlClient.cs`
  - `src/AegisSync.Application/Services/RunPreparationDirector.cs`
  - `src/AegisSync.Application/Services/WizardTaskService.cs`
  - `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
  - `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
  - `tests/AegisSync.Application.Tests/Services/WizardTaskServiceTests.cs`
  - `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
- Implementation summary:
  - Added additive run-preparation snapshot fields for metadata files/bytes scanned, metadata expected totals,
    content files/bytes hashed, and content expected bytes.
  - Added `RunPreparationProgressDto` to `WizardTaskDto` so the UI can consume preparation-specific split progress
    without overloading the generic wizard progress fields.
  - Updated `RunPreparationDirector` snapshot tracking so metadata-only requests populate metadata counters and
    content-hash requests populate content counters; compatibility `FilesHashed`/`BytesHashed` now mirror content
    hash work rather than metadata enumeration.
  - Updated `WizardTaskService` to persist the split run-preparation progress while keeping aggregate generic progress
    useful for live progress and ETA behavior.
  - Updated Step 1 status text and endpoint lines from `Read:`/`read` to metadata/content terms:
    `Scanning metadata`, `Scanned metadata`, `Hashing content`, and `Hashed content`.
- Tests added or updated:
  - Added `PrepareAsync_FastCompareReportsMetadataScanWithoutHashingContent`.
  - Added `PrepareAsync_MixedFastAndChecksumProgressSeparatesMetadataAndHashMetrics`.
  - Added `BuildRunPreparationProgress_SeparatesMetadataAndHashMetrics`.
  - Added `CompareStep_LiveScanProgress_UsesMetadataAndHashLabelsInsteadOfRead`.
  - Updated existing Step 1 live progress/endpoint assertions to use metadata/content terminology instead of `Read:`.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RunPreparationDirectorTests|FullyQualifiedName~WizardTaskServiceTests" -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests" -nodeReuse:false`
  - After one transient `AegisSync.Application.dll` obj-file lock during a parallel test invocation, reran the presentation
    command serially as `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`
- Verification result:
  - Application focused tests passed: 15 passed, 0 failed.
  - Presentation focused tests passed: 68 passed, 0 failed.
  - Solution build passed: 0 warnings, 0 errors.
- Final user test instructions updated:
  - No. Existing final instructions still apply; this stage is not the final implementation stage.
- Deviations from plan:
  - No material implementation deviation. The presentation test command needed one serial rerun with shared compilation
    disabled after a transient build lock from parallel test execution.
- New risks or assumptions:
  - Additive DTO fields preserve clean deserialization for older persisted tasks, but older tasks naturally have zero split
    progress fields and rely on UI fallback wording.
  - `FilesHashed`/`BytesHashed` remain for compatibility and now represent content-hash progress in run-preparation
    snapshots.
- New open questions:
  - None.
- Next recommended stage:
  - Stage 2 - Endpoint Volume Identity And Per-Volume Scheduler, after the user confirms the Stage 1 terminology/contract.

### Stage 2 - Endpoint Volume Identity And Per-Volume Scheduler

Stage type: Implementation
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: Changes endpoint-local runtime scheduling and introduces Windows volume identity resolution.

Runner may continue automatically after this stage:
- No
- Reason: Endpoint scheduling is topology-sensitive and should be reviewed before orchestration starts relying on it.

Goal:

Add endpoint-owned scheduling so endpoint work runs concurrently across independent Windows volumes and sequentially per volume.

Affected files/classes:

- Create: `src/AegisSync.Application/Ports/IEndpointVolumeIdentityResolver.cs`
- Create or modify: `src/AegisSync.Application/Services/EndpointVolumeWorkScheduler.cs`
- Modify: `src/AegisSync.Application/Services/EndpointWorkRunner.cs`
- Create: `src/AegisSync.Infrastructure/FileSystem/WindowsVolumeIdentityResolver.cs`
- Modify: `src/AegisSync.Service/Program.cs`
- Modify: `src/AegisSync.Service/Roles/EndpointHostedService.cs` if constructor wiring changes.
- Test: new or existing endpoint scheduler tests under `tests/AegisSync.Application.Tests/Services/`
- Test: resolver tests under `tests/AegisSync.Infrastructure.Tests/FileSystem/`

Concrete implementation steps:

1. Define an Application port for resolving a local path to a volume lane key.
2. Implement Windows resolution in Infrastructure:
   - first try Windows volume identity, such as volume GUID path;
   - fall back to normalized drive root;
   - for UNC paths, fall back to normalized `\\server\share`;
   - if all resolution fails, fall back to a conservative normalized root key.
3. Add a focused endpoint scheduler class that:
   - accepts endpoint-work items after authorization/path checks identify the relevant source/root/staging path;
   - resolves the volume lane key;
   - queues same-lane work sequentially;
   - runs different lanes concurrently;
   - honors cancellation tokens;
   - releases lanes after success, failure, or cancellation.
4. Integrate the scheduler into `EndpointWorkRunner` without moving policy decisions into Infrastructure.
5. Ensure metadata scan and content hash endpoint-work requests use the same scheduler.
6. Add endpoint log messages at low volume, such as lane key, queued/running/completed status, and operation id.

Behavior that must remain unchanged:

- Endpoint-work authorization and restricted-path checks happen before local I/O.
- Failed endpoint-work requests still write durable failure artifacts.
- Startup recovery remains conservative and safe.

Tests to add/update:

- Same volume: metadata work A starts, hash work B for same volume waits until A completes.
- Different volumes: metadata/hash work for separate fake volume ids run concurrently.
- Resolver fallback: unresolved path uses conservative fallback key.
- Cancellation releases a lane and does not start unauthorized local I/O.

Verification commands or manual checks:

- `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~EndpointVolumeWorkScheduler|FullyQualifiedName~EndpointWorkRunner" -nodeReuse:false`
- `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --no-restore --filter "FullyQualifiedName~WindowsVolumeIdentityResolver" -nodeReuse:false`
- `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`

Risks:

- Deadlock or lane leak if completion/cancellation paths do not release lane state.
- Incorrect volume resolution may serialize too much work or parallelize same-disk work.

Rollback point:

- Keep scheduler integration isolated so `EndpointWorkRunner` can be reverted to current sequential processing if needed.

Stop/review criteria:

- Stop if volume resolution cannot be implemented without violating Application/Infrastructure dependency direction.
- Stop if startup recovery needs a different scheduling model than live work.

Documentation impact:

- Document endpoint-owned per-volume scheduling in Stage 6.

Follow-on actions:

- Stage 3 can use the scheduler by submitting root-granular endpoint work.

Final user test instructions impact:

- Adds same-volume versus different-volume manual observation expectations.

Completion criteria:

- Scheduler tests prove same-volume serialization and different-volume concurrency.
- Build passes.

Runner completion/update:
- Completed on: 2026-06-07
- Files changed:
  - `src/AegisSync.Application/Ports/IEndpointVolumeIdentityResolver.cs`
  - `src/AegisSync.Application/Services/EndpointVolumeWorkScheduler.cs`
  - `src/AegisSync.Application/Services/EndpointWorkRunner.cs`
  - `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - `src/AegisSync.Infrastructure/FileSystem/WindowsVolumeIdentityResolver.cs`
  - `src/AegisSync.Service/Program.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointVolumeWorkSchedulerTests.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/FileSystem/WindowsVolumeIdentityResolverTests.cs`
- Implementation summary:
  - Added `IEndpointVolumeIdentityResolver` as an Application port.
  - Added `EndpointVolumeWorkScheduler`, `EndpointVolumeWorkItem`, schedule events, and an inline scheduler fallback.
  - Implemented `WindowsVolumeIdentityResolver` in Infrastructure with Windows volume GUID resolution for local fully
    qualified paths, UNC share fallback, drive-root fallback, and conservative relative-path fallback.
  - Raised the endpoint runner default concurrency cap from 2 to 4 so different lanes can make progress concurrently.
  - Injected volume scheduling into `EndpointWorkService` after trust/endpoint-id validation and operation-specific
    path-policy checks, wrapping metadata scan/hash, file stats, source transfer, and destination verify/finalize local I/O.
  - Wired the concrete Windows resolver and scheduler into the endpoint service host and added low-volume console
    messages for queued/running/completed/failed/cancelled lane state with operation id and lane key.
- Tests added or updated:
  - Added `EndpointVolumeWorkSchedulerTests` for same-lane serialization, different-lane concurrency, and cancellation
    lane release.
  - Added `WindowsVolumeIdentityResolverTests` for UNC share fallback and conservative relative-path fallback.
  - Added `ProcessOneAsync_EnumerateAndHashUsesVolumeSchedulerAfterAuthorization` to prove authorized preparation work
    enters the scheduler with the vetted root path.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~EndpointWorkServiceTests" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~EndpointVolumeWorkScheduler|FullyQualifiedName~EndpointWorkRunner" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --no-restore --filter "FullyQualifiedName~WindowsVolumeIdentityResolver" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj --no-restore --filter "FullyQualifiedName~CurrentServiceTopologyCharacterizationTests" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
- Verification result:
  - Endpoint work service tests passed: 25 passed, 0 failed.
  - Scheduler/runner focused tests passed: 5 passed, 0 failed.
  - Windows resolver tests passed: 2 passed, 0 failed.
  - Solution build passed: 0 warnings, 0 errors.
  - Service topology characterization tests passed: 5 passed, 0 failed.
- Final user test instructions updated:
  - No. Existing same-volume versus different-volume manual observation instructions still apply; this stage is not the
    final implementation stage.
- Deviations from plan:
  - Scheduler integration is placed inside `EndpointWorkService` rather than directly inside `EndpointWorkRunner` because
    the runner does not know trusted, endpoint-id-matched, path-policy-vetted local paths. `EndpointWorkRunner` still
    participates by polling concurrently and now defaults to the planned cap of 4.
- New risks or assumptions:
  - UNC paths intentionally use the share root fallback before Windows volume APIs to avoid network-dependent resolution
    for unavailable shares.
  - Scheduler lane keys are retained for the process lifetime; this is acceptable for the current bounded endpoint-root
    usage and avoids unsafe semaphore disposal races.
  - Startup recovery remains unchanged and conservative; live work is scheduled after recovery completes.
- New open questions:
  - None.
- Next recommended stage:
  - Stage 3 - Root-Granular Metadata Operations, after the user confirms the Stage 2 scheduler/topology placement.

### Stage 3 - Root-Granular Metadata Operations

Stage type: Implementation
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- No
- Reason: This stage prepares orchestration granularity but should not yet change pair-level policy.

Runner may continue automatically after this stage:
- Yes
- Reason: If verification passes and Stage 4 has no new open questions, this is a mechanical precursor to pipelining.

Goal:

Change metadata preparation work so each endpoint/root side can complete independently and be observed as soon as available.

Affected files/classes:

- Modify: `src/AegisSync.Application/Services/RunPreparationDirector.cs`
- Modify: `src/AegisSync.Infrastructure/Endpoint/FileEndpointRunPreparationWorker.cs`
- Test: `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
- Test: `tests/AegisSync.Infrastructure.Tests/Endpoint/FileEndpointRunPreparationWorkerTests.cs`

Concrete implementation steps:

1. Adjust metadata request construction so each enabled folder pair side is submitted as an independently trackable
   endpoint operation, normally with one root per operation.
2. Keep operation ids unique and stable enough for diagnostics, including run id, phase, endpoint id, side, and folder pair id.
3. Preserve endpoint trust and path policy behavior for each root operation.
4. Import root manifests independently.
5. Preserve final plan ordering by storing imported manifests by `(folderPairId, side)`.
6. Ensure progress snapshots include per-root/pair status when practical; if not practical in this stage, keep aggregate
   progress truthful and defer richer pair-level UI to Stage 5.

Behavior that must remain unchanged:

- Manifest validation remains fail-closed.
- Missing right side may still be allowed as empty where current policy allows it.
- Existing metadata manifest format remains inspectable.

Tests to add/update:

- Metadata requests are one root per operation.
- Operation ids do not collide across pairs, sides, endpoints, or phases.
- A fast metadata operation can complete without waiting for another metadata operation in tests.
- Imported manifests remain keyed to the correct folder pair and side.

Verification commands or manual checks:

- `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RunPreparationDirectorTests" -nodeReuse:false`
- `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --no-restore --filter "FullyQualifiedName~FileEndpointRunPreparationWorkerTests" -nodeReuse:false`
- `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`

Risks:

- More endpoint-work artifacts per run can expose naming or cleanup assumptions.
- Aggregation must not lose failures from any individual root.

Rollback point:

- Revert request construction to endpoint/side grouping if Stage 4 is blocked.

Stop/review criteria:

- Stop if root-granular operations require a durable endpoint-work schema change rather than simply more operations.

Documentation impact:

- Document in Stage 6.

Follow-on actions:

- Stage 4 uses root-granular completion to pipeline compare/hash/plan work.

Final user test instructions impact:

- Adds expectation that fast folder pairs can advance before unrelated slow pairs.

Completion criteria:

- Root-granular metadata tests pass.
- Existing preparation tests pass.

Runner completion/update:
- Completed on:
  - 2026-06-07
- Files changed:
  - `src/AegisSync.Application/Services/RunPreparationDirector.cs`
  - `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/FileEndpointRunPreparationWorkerTests.cs`
- Implementation summary:
  - Metadata preparation requests are now emitted as one endpoint operation per enabled folder-pair side/root.
  - Operation ids now include run id, phase, endpoint id, side, and a safe folder-pair token with a stable short hash so
    diagnostics distinguish pairs and phases.
  - Run-preparation progress tracking now keys live state by operation id and aggregates back to endpoint/side snapshots,
    preserving existing UI-level endpoint rows while allowing partial completion for roots on the same endpoint side.
  - Hash requests can be registered dynamically because they are constructed after metadata import.
  - Existing manifest import remains keyed by `(folderPairId, side)`, preserving final plan ordering.
- Tests added or updated:
  - Updated the main director test to expect four metadata root operations plus the existing selective-hash operation.
  - Added a director progress test proving one right-side root can complete and report a manifest while another right-side
    root remains running.
  - Updated Fast/Checksum request assertions to be root-granular.
  - Added a file-worker test proving each published root work item preserves trust validation, folder-pair id, root path,
    missing-as-empty behavior, and selective hash paths.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RunPreparationDirectorTests" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --no-restore --filter "FullyQualifiedName~FileEndpointRunPreparationWorkerTests" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `git diff --check`
- Verification result:
  - Application focused tests passed: 10 passed.
  - Infrastructure focused tests passed: 7 passed. An initial parallel run hit a transient `obj` DLL file lock before test
    execution; rerunning the same command by itself passed.
  - Solution build passed with 0 warnings and 0 errors.
  - `git diff --check` passed, with only LF-to-CRLF working-copy warnings.
- Final user test instructions updated:
  - No. Existing final instructions already cover root-granular advancement expectations; Stage 6 will refresh exact final
    wording after pipeline/UI behavior is complete.
- Deviations from plan:
  - None.
- New risks or assumptions:
  - Progress remains aggregated by endpoint/side for UI compatibility in this stage; richer per-root/pair UI projection is
    deferred to Stage 5 as allowed by the plan.
  - Operation id folder-pair tokens are sanitized and suffixed with a stable hash to avoid collisions from unsafe or long
    folder-pair ids.
- New open questions:
  - None.
- Next recommended stage:
  - Stage 4 - Pair-Level Orchestrator Pipeline And Targeted Hash Dispatch.

### Stage 4 - Pair-Level Orchestrator Pipeline And Targeted Hash Dispatch

Stage type: Implementation
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: Changes preparation workflow ownership, ordering, cancellation, and progress aggregation.

Runner may continue automatically after this stage:
- No
- Reason: This is the highest-risk workflow change and must be reviewed.

Goal:

Let the orchestrator advance each folder pair as soon as that pair's metadata is ready, while endpoints continue
scanning unrelated roots.

Affected files/classes:

- Modify: `src/AegisSync.Application/Services/RunPreparationDirector.cs`
- Possibly create: `src/AegisSync.Application/Services/RunPreparationPipeline.cs`
- Modify: `src/AegisSync.Application/Services/WizardTaskService.cs`
- Test: `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`

Note: If the director implementation becomes materially more complex than current broad-phase orchestration,
prefer a focused RunPreparationPipeline or state object rather than expanding RunPreparationDirector with
ad-hoc dictionaries and flags.

Concrete implementation steps:

1. Replace broad `Task.WhenAll` phase waits with pair readiness tracking:
   - submit metadata operations for all enabled pairs/sides;
   - wait for whichever operation completes next;
   - import its manifest;
   - mark `(pair, side)` ready;
   - when both sides for a pair are ready, continue that pair.
2. For Fast pairs:
   - build the pair plan once both metadata manifests are imported;
   - do not submit hash work unless a per-file override explicitly requires checksum comparison.
3. For Checksum pairs:
   - use metadata manifests to select exactly which endpoint side/files need hashing;
   - submit targeted hash operations immediately for that pair;
   - import hash manifests as they finish;
   - build the pair plan after required hash manifests are ready.
4. Preserve final `RunPreparationResultDto.Plans` ordering to match the job definition folder-pair order.
5. Ensure cancellation cancels outstanding metadata/hash operations and leaves durable failures/cancellations in a known state.
6. Ensure a failure in one required endpoint operation fails preparation closed and reports the endpoint/pair context.
7. Failure for one endpoint side should not block other pairs from advancing if their required operations succeed.
   The failed pair should still be included in the final plan with a failure reason, but other pairs should not be delayed
   from reaching the plan review page.
8. Update progress snapshots so the UI can show:
   - metadata scanning/scanned totals;
   - content hashing/hashed totals;
   - plans prepared count.

Behavior that must remain unchanged:

- The orchestrator still owns compare/hash selection policy.
- Endpoints still only execute authorized endpoint-local work.
- Suspicious-batch and plan-review gates remain after planning.
- Plan actions and reasons remain policy-driven by Application, not endpoint.

Tests to add/update:

- Fast pair plan is built before an unrelated slow pair finishes metadata.
- Checksum pair hash request is submitted as soon as that pair's metadata is ready.
- Hash request is targeted to sender side/files when metadata differs.
- Hash request targets both sides when metadata matches and checksum compare requires content comparison.
- Plans are returned in folder-pair order even when operations complete out of order.
- Failure in one pair fails preparation closed with useful context.
- Cancellation stops outstanding operations.

Verification commands or manual checks:

- `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RunPreparationDirectorTests" -nodeReuse:false`
- `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`

Risks:

- Race conditions in pair readiness tracking.
- Duplicate hash submissions if progress/completion handling is not idempotent.
- Plan order instability.

Rollback point:

- Revert to broad phase wait using root-granular operations if needed.

Stop/review criteria:

- Stop if pair-level pipeline requires a new durable run-preparation artifact format.
- Stop if failure/cancellation semantics become ambiguous.

Documentation impact:

- Document in Stage 6.

Follow-on actions:

- Stage 5 makes the pipelined state comprehensible in the WPF UI.

Final user test instructions impact:

- Adds expectation that a small/fast pair can complete preparation before a slow pair.

Completion criteria:

- Pair-level pipeline tests pass.
- Build passes.

Runner completion/update:
- Completed on:
  - 2026-06-07
- Files changed:
  - `src/AegisSync.Application/Services/RunPreparationDirector.cs`
  - `src/AegisSync.Application/Models/EndpointWorkContracts.cs`
  - `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
  - `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
  - `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
  - `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
  - `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
  - `tests/AegisSync.Presentation.Tests/Fakes/FakeOrchestratorControlClient.cs`
- Implementation summary:
  - Replaced broad metadata/hash `Task.WhenAll` phase waits with an operation-completion loop.
  - All metadata root operations are submitted immediately; as each operation completes, its manifest is imported and the
    owning folder-pair state is updated.
  - Fast pairs build their plan as soon as both metadata manifests are ready.
  - Checksum pairs submit targeted per-pair hash requests as soon as both metadata manifests are ready, then build the
    pair plan after required hash operations complete.
  - Plans are stored by folder-pair id and returned in the original enabled folder-pair order even when pairs complete out
    of order.
  - `RunPreparationResultDto` now includes explicit per-folder-pair results. Successful pairs carry their plan; failed
    pairs are returned as `SkippedFailed` with failure kind/message and no plan.
  - Endpoint, manifest-import, and pair-planning failures now skip only the affected pair; unrelated successful pairs can
    still reach plan review.
  - WPF preparation/review state displays skipped-pair warnings and submits only successful plan artifacts, so skipped
    roots do not contribute plan actions or submitted job actions.
  - The prepare page surfaces skipped-pair warnings before the user proceeds to Plan review, including the failed pair
    name and failure message.
  - Outstanding endpoint operations are cancelled and observed if the whole preparation pipeline is cancelled.
- Tests added or updated:
  - Added a test proving a Fast pair plan can be written before unrelated metadata completes.
  - Added a test proving a Checksum pair hash request is submitted before unrelated metadata completes.
  - Added a test proving final `RunPreparationResultDto.Plans` remains in folder-pair order even when an unrelated pair
    reaches planning first.
  - Added director tests proving endpoint failures and invalid manifests produce `SkippedFailed` pair results while
    returning successful plans for unaffected pairs.
  - Added presentation tests proving skipped-pair warnings are shown, plan review remains available for successful pairs,
    zero-action successful plans can still be reviewed when another pair failed, and submission uses only successful plan
    artifacts.
  - Existing director tests continue to cover targeted hash selection and cancellation.
  - Hardened the director test doubles for concurrent request/manifest/plan observation.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RunPreparationDirectorTests" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~NextAsync_FromPairs_WithFailedPreparedPair" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~NewJobWizardViewModelTests|FullyQualifiedName~WizardStepViewModelsTests" -p:OutDir=C:\Tmp\AegisSyncPresentationTests\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `git diff --check`
- Verification result:
  - Director focused tests passed: 13 passed.
  - Focused new Presentation test passed: 1 passed.
  - Broader affected Presentation tests passed: 115 passed. An initial parallel run hit a transient `obj` DLL lock before
    test execution; rerunning the same slice by itself with isolated output passed.
  - Solution build passed with 0 warnings and 0 errors.
  - `git diff --check` passed, with only LF-to-CRLF working-copy warnings.
- Final user test instructions updated:
  - No. Existing final instructions already mention early pair advancement; Stage 6 will refresh exact final wording after
    UI projection is complete.
- Deviations from plan:
  - None. The result/UI contract was changed as needed; no backward-compatibility constraint is retained.
- New risks or assumptions:
  - The director now has more live tasks during preparation; cancellation cancels the linked pipeline token and then
    observes outstanding tasks to avoid background work continuing silently.
  - Failed pairs are deliberately excluded from `Plans`; downstream report/submission behavior therefore naturally ignores
    skipped roots because there are no actions for them.
- New open questions:
  - None.
- Next recommended stage:
  - Stage 5 - WPF Step 1 Progress Projection And Single ETA, after Stage 4 review approval.

### Stage 5 - WPF Step 1 Progress Projection And Single ETA

Stage type: Implementation
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: User-facing behavior and wording changes need visual/user review.

Runner may continue automatically after this stage:
- No
- Reason: The user should test the real Step 1 screen before documentation cleanup.

Goal:

Make Step 1 explain metadata scanning, content hashing, per-endpoint progress, and one ETA without misleading "read" terminology.

Affected files/classes:

- Modify: `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- Modify: `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml` if layout needs adjustment.
- Test: `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
- Test: `tests/AegisSync.Presentation.Wpf.Tests/` if XAML/UI automation coverage exists for the changed labels.

Concrete implementation steps:

1. Replace Step 1 `Read:` headline with separate lines:
   - metadata line for files scanned and data represented;
   - hash line for content bytes hashed and expected bytes, only when checksum work exists.
2. Use endpoint lines that say:
   - `scanning metadata` / `scanned metadata`;
   - `hashing content` / `hashed content`.
3. Keep one ETA line:
   - metadata ETA uses file-count rate when endpoint metadata totals are known;
   - hash ETA uses content-byte rate when hash bytes and hash total are known;
   - when multiple volume lanes are active, the preparation ETA should represent the expected bottleneck lane rather
	 than summing independent parallel lanes;
   - if no reliable rate exists, show `ETA: estimating` only while active work remains.
4. Keep the flowing slider behavior and avoid backwards movement by calculating percent from the split active workload.
5. Keep per-endpoint counts visible so the user can sanity-check whether expected roots/endpoints are progressing.
6. Remove or update stale tests that assume "Read/hash progress" or `Read:` wording.

Behavior that must remain unchanged:

- Step 1 still says no files are being copied or changed.
- Step 2 still shows actual planned copy/overwrite/verify actions.
- Review plan button behavior remains unchanged.

Tests to add/update:

- Metadata-only Fast preparation displays `Scanning metadata`/`Scanned metadata` and does not display `Read:`.
- Checksum preparation displays `Hashing content` and content byte totals.
- Mixed preparation displays both metrics without backwards progress.
- ETA appears once enough active work has been measured and disappears or changes wording when only plan assembly remains.
- Endpoint lines use endpoint ids and sides correctly.

Verification commands or manual checks:

- `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests" -nodeReuse:false`
- `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj --no-restore -nodeReuse:false`
- `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`
- Manual UI run of a mixed Fast/Checksum job.

Risks:

- Too many lines may clutter Step 1.
- ETA may be less precise while metadata totals are unknown.

Rollback point:

- Revert UI projection to Stage 1 split labels while keeping backend pipeline.

Stop/review criteria:

- Stop if the user finds the wording misleading or the ETA unstable.

Documentation impact:

- Document final wording in Stage 6.

Follow-on actions:

- Stage 6 updates documentation and performs review.

Final user test instructions impact:

- This stage defines the concrete Step 1 text the user will validate.

Completion criteria:

- Presentation tests pass.
- Build passes.
- User can visually test Step 1 without seeing `Read:` for metadata.

Runner completion/update:
- Completed on: 2026-06-07
- Files changed:
  - `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
  - `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/AegisSyncProcessHarness.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/RunPreparationViewModelSmokeTests.cs`
  - `tests/AegisSync.Service.Tests/OrchestratorEngineHttpContractTests.cs`
- Implementation summary:
  - Kept the Step 1 split between metadata scanning and content hashing and verified that metadata progress is not presented as `Read:`.
  - Added lane-specific preparation ETA sampling so metadata lanes use file-count progress when available, content lanes use byte progress, and the single ETA reflects the slowest active preparation lane instead of summing parallel endpoint work.
  - Kept aggregate ETA fallback when split endpoint preparation data is unavailable and guarded missing endpoint snapshot collections.
  - Fixed the WPF process harness to launch the freshly built service executable from the test output directory, preventing stale service/client contract mismatches during UI smoke tests.
- Tests added or updated:
  - Added ViewModel coverage for bottleneck-lane ETA behavior.
  - Added ViewModel coverage for missing endpoint snapshot collections.
  - Added service HTTP contract coverage proving async run-preparation tasks return plans and pair results after a real HTTP round trip.
  - Added an opt-in WPF ViewModel smoke test that prepares a real job through the service harness.
- Verification run:
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests.CompareStep_RunPreparationProgress_EtaUsesSlowestActiveEndpointLane" -p:OutDir=C:\Tmp\AegisSyncBuild\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests.CompareStep_RunPreparationProgress_ToleratesSnapshotWithMissingEndpoints" -p:OutDir=C:\Tmp\AegisSyncBuild\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests|FullyQualifiedName~NewJobWizardViewModelTests" -p:OutDir=C:\Tmp\AegisSyncBuild\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RunPreparationDirectorTests|FullyQualifiedName~WizardTaskServiceTests" -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncAppTests\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj --no-restore --filter "FullyQualifiedName~OrchestratorEngineHttpContractTests.WizardTask_RunPreparationTask_ReturnsPlansAndPairResultsAfterHttpRoundTrip|FullyQualifiedName~OrchestratorEngineHttpContractTests.WizardTask_RunPreparation_PreparesBothEndpointsAndReturnsPlan" -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncServiceTests\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncWpfSmoke\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `git diff --check`
- Verification result: Passed. The new tests failed before their corresponding fixes, then passed. The opt-in WPF smoke initially exposed a stale service executable mismatch in the harness; after the harness fix, the full opt-in WPF suite passed with 8 tests and 0 skipped.
- Final user test instructions updated: No. Stage 6 owns final documentation and final test-instruction refresh after the user-facing Step 1 review gate.
- Deviations from plan: Added the WPF harness fix and service HTTP contract test while debugging a real smoke-test failure; this validates the Stage 4/5 task-result contract without changing product behavior.
- New risks or assumptions: The presentation ETA uses the endpoint preparation lanes exposed by the current DTOs. True raw per-volume lane display would require additional service contract telemetry if it becomes a UI requirement.
- New open questions: None.
- Next recommended stage: Stage 6 after the user visually reviews and accepts the Step 1 preparation screen.

### Stage 6 - Verification, Review, And Documentation Refresh

Stage type: Verification / Review / Documentation
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: Completion requires reporting verification and manual test instructions.

Runner may continue automatically after this stage:
- No
- Reason: The plan should be marked complete or moved only with user approval.

Goal:

Verify the full pipeline, refresh durable documentation, and prepare the plan for completion.

Affected files/classes:

- Modify: `docs/AegisSync-SystemArchitecture.md`
- Modify: `docs/AegisSync-Design.md`
- Modify: `docs/AegisSync-UIBehaviour.md`
- Modify: `.agents/context/architecture.md`
- Modify: `.agents/context/decisions.md`
- Modify: `.agents/context/progress.md`
- Modify: this implementation plan's runner state and final user test instructions.

Concrete implementation steps:

1. Run focused tests from Stages 1-5.
2. Run broader test suites for Application, Infrastructure, Presentation, and Service.
3. Run solution build.
4. Perform code review using `.agents/skills/code-review/SKILL.md`.
5. Perform architecture review if endpoint/orchestrator ownership changed materially.
6. Update docs to explain:
   - endpoint-owned per-volume scheduling;
   - pair-level preparation pipeline;
   - metadata scanning versus content hashing;
   - Step 1 progress terminology and ETA semantics.
7. Update this plan's `Final User Test Instructions` with exact final wording and paths/logs to inspect.
8. Recommend moving the plan to `completed/` only after user-facing manual testing is accepted.

Behavior that must remain unchanged:

- All safety invariants from AGENTS.md and `.agents/standards/service-and-job-design.md`.

Tests to add/update:

- No new tests expected in this stage unless review finds a coverage gap.

Verification commands or manual checks:

- `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore -nodeReuse:false`
- `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --no-restore -nodeReuse:false`
- `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore -nodeReuse:false`
- `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj --no-restore -nodeReuse:false`
- `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`
- Manual mixed Fast/Checksum run.

Risks:

- Documentation may lag the final behavior if updated before implementation stabilizes.

Rollback point:

- Keep docs changes separate where practical so they can be revised without touching code.

Stop/review criteria:

- Stop on failed verification, stale docs, unresolved review findings, or user-facing test failure.

Documentation impact:

- This is the documentation stage.

Follow-on actions:

- Move plan to `completed/` after user approval and update `AegisSync.slnx` folder entries.

Final user test instructions impact:

- Must be updated with exact final behavior before completion.

Completion criteria:

- Automated verification passes.
- Follow-on reviews are complete or explicitly deferred with reason.
- Documentation reflects final behavior.
- Final user test instructions are concrete and current.

Runner completion/update:
- Completed on: 2026-06-07
- Files changed:
  - `README.md`
  - `docs/PROJECT-GUIDE.md`
  - `docs/AegisSync-Design.md`
  - `docs/AegisSync-Requirements.md`
  - `docs/AegisSync-SystemArchitecture.md`
  - `docs/AegisSync-UIBehaviour.md`
  - `.agents/context/HANDOFF.md`
  - `.agents/context/architecture.md`
  - `.agents/context/decisions.md`
  - `.agents/context/progress.md`
  - `.agents/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`
- Implementation summary:
  - Ran broad Application, Infrastructure, Presentation, Service, opt-in WPF smoke, and solution-build verification.
  - Performed code review of the preparation pipeline, endpoint-work contract, skipped-pair UI path, and Stage 5 ETA projection with no blocking findings.
  - Performed architecture review of layer ownership, endpoint/orchestrator responsibility split, endpoint-owned scheduling, and UI/MVVM boundaries with no blocking findings.
  - Refreshed formal docs and AI context so the endpoint preparation pipeline and Step 1 progress semantics are documented as implemented.
  - Updated final user test instructions with the skipped-pair safety expectation and current `volumeLane` log wording.
- Tests added or updated: None in Stage 6.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6Application\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6Infrastructure\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6Presentation\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6Service\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj --no-restore --filter "FullyQualifiedName~WpfSmokeTests.NewJob_WizardBuildsPlanSubmitsJob_AndJobAppearsInUi" -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6WpfSingle\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6WpfFullRetry\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
- Verification result: Passed. Application: 335 passed. Infrastructure: 129 passed, 1 skipped. Presentation: 242 passed. Service: 52 passed. WPF isolated submit smoke: 1 passed. WPF full opt-in smoke rerun: 8 passed. Solution build: 0 warnings, 0 errors. An initial attempt to run test projects in parallel collided on shared `obj` intermediates, so the suites were rerun sequentially. One full WPF smoke attempt timed out waiting for a submitted job to reach `Completed`; the isolated failing test and full suite rerun both passed.
- Final user test instructions updated: Yes.
- Deviations from plan:
  - Also refreshed `README.md`, `docs/PROJECT-GUIDE.md`, `docs/AegisSync-Requirements.md`, and `.agents/context/HANDOFF.md` because they contained stale status claims about the pipeline not being implemented.
- New risks or assumptions:
  - The WPF full smoke timeout appears transient after immediate isolated and full reruns passed; treat it as a smoke-test stability caveat.
  - The Step 1 ETA uses endpoint preparation lanes exposed by current DTOs. Raw per-volume lane display would require extra telemetry if it becomes a future UI requirement.
- New open questions: None.
- Next recommended stage: After user approval, move this plan from `active/` to `completed/` and update solution/documentation bookkeeping if needed.

User-test correction:
- Updated on: 2026-06-07
- Files changed:
  - `src/AegisSync.Application/Services/WizardTaskService.cs`
  - `tests/AegisSync.Application.Tests/Services/WizardTaskServiceTests.cs`
  - `.agents/context/progress.md`
  - `.agents/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`
  - `AegisSync.slnx`
- Implementation summary:
  - Fixed the generic run-preparation progress contract so checksum preparation counts content-hash bytes once hash work is known, instead of adding metadata-represented bytes to content-hashed bytes.
  - The split `RunPreparationProgressDto` still carries metadata and content metrics for Step 1 text, while the determinate bar/speed projection now follows the active hash lane for checksum work.
- Tests added or updated:
  - Added `WizardTaskServiceTests.BuildRunPreparationProgress_ChecksumProgressCountsContentHashWork`.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardTaskServiceTests.BuildRunPreparationProgress_ChecksumProgressCountsContentHashWork" -p:OutDir=C:\Tmp\AegisSyncBuild\BugProgressApp\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardTaskServiceTests" -p:OutDir=C:\Tmp\AegisSyncBuild\BugProgressApp\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\BugProgressApplication\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests" -p:OutDir=C:\Tmp\AegisSyncBuild\BugProgressPresentation\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\BugProgressSolution\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `git diff --check`
- Verification result:
  - Regression test first failed with `BytesProcessed` equal to metadata represented plus content hashed.
  - After the fix, the regression test passed and the `WizardTaskServiceTests` suite passed: 7 passed.
  - Full Application tests passed: 336 passed.
  - Presentation `WizardStepViewModelsTests` passed: 70 passed.
  - Solution build passed: 0 warnings, 0 errors.
  - `git diff --check` passed with line-ending normalization warnings only.
- New risks or assumptions:
  - Running app/service instances must be restarted to observe the corrected progress contract.

Second user-test correction:
- Updated on: 2026-06-07
- Files changed:
  - `src/AegisSync.Application/Services/RunPreparationDirector.cs`
  - `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
  - `.agents/context/progress.md`
  - `.agents/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`
- Implementation summary:
  - Fixed checksum preparation progress so the first ready checksum pair is not published as the final hash workload total.
  - For one-way checksum pairs, the authoritative side's completed metadata contributes the expected content-hash lower bound before every pair's selective hash operation has registered.
  - Preserved selective receiving-side hashing: when metadata differs, the sender is hashed and the receiving endpoint is not; when metadata matches, both sides are hashed so content differences are still detected.
- Tests added or updated:
  - Added `RunPreparationDirectorTests.PrepareAsync_ChecksumProgressDoesNotPublishFirstReadyPairAsFinalHashTotal`.
  - Updated the metadata-different checksum test to assert the receiving side is not hashed.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RunPreparationDirectorTests.PrepareAsync_ChecksumProgressDoesNotPublishFirstReadyPairAsFinalHashTotal|FullyQualifiedName~RunPreparationDirectorTests.PrepareAsync_ChecksumCompareDoesNotHashReceivingSideWhenMetadataDiffers|FullyQualifiedName~RunPreparationDirectorTests.PrepareAsync_ChecksumCompareHashesBothSidesWhenMetadataMatches" -p:OutDir=C:\Tmp\AegisSyncBuild\ChecksumProgressFocused\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RunPreparationDirectorTests" -p:OutDir=C:\Tmp\AegisSyncBuild\ChecksumProgressDirector\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ChecksumProgressApplication\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests" -p:OutDir=C:\Tmp\AegisSyncBuild\ChecksumProgressPresentation\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  - `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ChecksumProgressSolution\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
- Verification result:
  - The new progress test first failed with `ContentBytesExpected` equal to the first ready checksum pair's 10-byte workload instead of the known 110-byte authoritative-side workload.
  - After the fix, focused checksum tests passed: 3 passed.
  - Full `RunPreparationDirectorTests` passed: 14 passed.
  - Full Application tests passed: 337 passed.
  - Presentation `WizardStepViewModelsTests` passed: 70 passed.
  - Solution build passed: 0 warnings, 0 errors.
- New risks or assumptions:
  - Running app/service instances must be restarted to observe the corrected progress contract.

## Overall Verification Strategy

- Use TDD for each behavior change: write failing tests before production code.
- Verify each stage with focused tests and `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`.
- For endpoint scheduling, use deterministic fake volume identities and blocking test operations to prove same-lane
  serialization and cross-lane concurrency.
- For orchestration, use fake endpoint workers that complete operations out of order to prove pair-level readiness and
  stable final plan order.
- For UI, test ViewModel strings and progress math first, then rely on WPF tests/manual checks for rendering.
- Do not claim verification passed unless it was actually run.
- Automated verification must be paired with the final user test instructions before this plan is closed.

## Follow-on Reviews and Documentation

- `code-review` is required after Stages 4 or 5 because the changes are non-trivial, service/job-sensitive, endpoint-sensitive,
  and user-visible.
- `architecture-review` is required after Stage 4 because orchestration and endpoint scheduling boundaries change.
- `documentation-refresh` is required in Stage 6 because runtime topology, UI behavior, and progress semantics change.

## Documentation Impact

Update after implementation:

- `docs/AegisSync-SystemArchitecture.md`: endpoint-owned per-volume scheduling and pair-level preparation pipeline.
- `docs/AegisSync-Design.md`: preparation workflow and progress semantics.
- `docs/AegisSync-UIBehaviour.md`: Step 1 terminology and ETA behavior.
- `.agents/context/architecture.md`: endpoint/orchestrator boundary update.
- `.agents/context/decisions.md`: Windows volume identity primary key with conservative fallback.
- `.agents/context/progress.md`: current implementation state after completion.

## Open Questions

- None currently. The user has approved Windows volume identity as the primary lane key when possible, with endpoint-owned
  scheduling and sequential same-volume work.

## Completion Log

- 2026-06-07: Created plan.
- 2026-06-07: Completed Stage 1 and stopped at the planned review gate before endpoint volume scheduling work.
- 2026-06-07: Completed Stage 2 and stopped at the planned review gate before root-granular metadata operations.
- 2026-06-07: Completed Stage 3 and continued automatically to pair-level orchestrator pipelining.
- 2026-06-07: Completed Stage 4 and stopped at the planned workflow review gate before UI projection work.
- 2026-06-07: Revised Stage 4 after review to add explicit skipped-failed pair results and allow plan review/submission
  for successful pairs only.
- 2026-06-07: Tightened Stage 4 prepare-page warning copy so skipped-pair failures are explicit before Plan review.
- 2026-06-07: Completed Stage 5 and stopped at the planned user-facing Step 1 review gate before documentation cleanup.
- 2026-06-07: Completed Stage 6 verification, review, documentation refresh, and final user test instruction update.
- 2026-06-07: Corrected user-test regressions after completion:
  - metadata progress without explicit totals is no longer promoted to known completion totals;
  - metadata-only endpoint preparation uses a distinct priority scheduler lane and does not wait behind same-volume content hashing;
  - presentation copy treats running endpoints with partial counts as still scanning until explicit totals or terminal results prove completion.
- 2026-06-08: Reduced metadata-only preparation self-inflicted I/O:
  - metadata-only endpoint scans now throttle durable progress artifact writes instead of writing one progress JSON file per discovered file;
  - metadata-only scans no longer append per-file hash activity rows;
  - final manifest/result totals remain durable and are still published when enumeration completes.
