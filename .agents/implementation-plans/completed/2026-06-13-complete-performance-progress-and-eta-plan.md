# Complete Performance Progress and ETA Implementation Plan

> **For agentic workers:** REQUIRED REPO SKILL: Use `.agents/skills/plan-runner/SKILL.md` to execute this plan stage by stage. Use `.agents/skills/code-review/SKILL.md`, `.agents/skills/architecture-review/SKILL.md`, and `.agents/skills/documentation-refresh/SKILL.md` at the named review stops. If using Superpowers execution helpers, use `superpowers:subagent-driven-development` or `superpowers:executing-plans` while preserving the repo plan-runner gates.

**Goal:** Complete the AegisSync performance-progress feature: keep the current Review-plan overall progress strip, add Application-owned historical performance estimates, expose honest ETA/confidence, and record/report performance without putting estimation or execution logic in WPF.

**Architecture:** Application owns the progress model, estimator, historical update policy, and ports. Infrastructure owns durable JSON history storage. The orchestrator service records observations and exposes aggregate snapshots. Presentation consumes UI-neutral snapshots and formats them for WPF only.

**Tech Stack:** C#/.NET, AegisSync Application/Infrastructure/Service/Presentation layers, WPF MVVM, ASP.NET Core service endpoints, JSON artifacts, xUnit tests.

---

Status: Completed
Created: 2026-06-13
Last updated: 2026-06-14
Owner/context: AegisSync Review-plan execution progress and performance-estimation feature planning
Plan file: `.agents/implementation-plans/completed/2026-06-13-complete-performance-progress-and-eta-plan.md`

## Related Docs

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-ResumeRecoveryDesign.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/persistence-and-artifacts.md`
- `.agents/standards/ui-mechanics.md`
- `.agents/skills/refactor-planning/SKILL.md`
- `.agents/skills/plan-runner/SKILL.md`
- `.agents/skills/code-review/SKILL.md`
- `.agents/skills/architecture-review/SKILL.md`
- `.agents/skills/documentation-refresh/SKILL.md`

## Related Existing Code

- `src/AegisSync.Application/Models/JobExecutionProgressDto.cs`
- `src/AegisSync.Application/Services/JobExecutionProgressCalculator.cs`
- `src/AegisSync.Application/Services/JobExecutionProgressAggregator.cs`
- `src/AegisSync.Application/Ports/IOrchestratorControlClient.cs`
- `src/AegisSync.Infrastructure/Control/HttpOrchestratorControlClient.cs`
- `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs`
- `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
- `tests/AegisSync.Application.Tests/Services/JobExecutionProgressCalculatorTests.cs`
- `tests/AegisSync.Service.Tests/OrchestratorHttpContractTests.cs`
- `tests/AegisSync.Presentation.Tests/JobDetailsViewModelTests.cs`
- `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
- `tests/AegisSync.Presentation.Wpf.Tests/WpfCompositionSourceTests.cs`

## Refactor Verdict

Refactoring is justified.

The complete feature crosses Application, Infrastructure, Service, and Presentation. Without explicit ownership boundaries, the likely failure mode is duplicated ETA formatting in ViewModels, historical-performance policy leaking into WPF or HTTP endpoints, and durable history being written without clear artifact/version rules. The smallest safe path is staged: first stabilize the current live Review-plan strip, then introduce Application contracts and tests, then add Infrastructure persistence, then record and consume historical observations.

## Current Problem

AegisSync now has the first live execution-progress slice in progress: the Review-plan surface can display an overall progress strip from `JobExecutionProgressDto`, and the orchestrator can calculate/aggregate snapshots for single jobs and grouped jobs.

The complete feature is still incomplete:

- ETA currently relies on live run data and current defaults; it does not yet use persisted historical performance.
- File-size buckets and per-folder-pair history from `docs/AegisSync-Performance-Evaluation-Design.md` are not implemented.
- Progress display formatting is duplicated or at risk of duplication between Job details and Plan review.
- Reports do not yet include a durable performance summary or historical comparison.
- There is no Application-owned history update policy that excludes cancelled, failure-dominated, tiny, or anomalous runs.
- There is no durable JSON history store with schema/version and atomic writes.

## Correct Ownership / Boundary

- Domain: no change unless a file-size bucket value object becomes a stable domain concept. Prefer Application models first.
- Application: progress snapshot shape, file-size bucket classification, historical key/record/observation models, estimator policy, history update policy, and ports such as `IPerformanceHistoryStore`.
- Infrastructure: JSON history file storage, atomic read/write, schema version, and host configuration path resolution.
- Service/orchestrator: calls Application services, records observations at terminal states, loads history for estimate seeding, exposes snapshots through existing HTTP contracts.
- Presentation: displays `JobExecutionProgressDto`/display model values, owns WPF layout and text formatting only, and never reconstructs ETA from row state or event text.
- Endpoints: no new ETA policy. Endpoint services continue to emit local progress/proof only.

## Desired End State

- Review plan remains the primary run inspection surface before, during, and after execution.
- The open area near the filters shows one quiet overall job progress strip, not folder-row progress bars.
- Overall progress uses checksum-proof semantics:

```text
overallProgress = (copiedBytes + verifiedBytes) / (totalCopyBytes + totalVerifyBytes)
```

- ETA calculation remains honest:
  - use rolling 60-second live rates when available;
  - fall back to whole-run observed rates when rolling data is immature;
  - use historical per-folder-pair estimates only when live data is missing or low-confidence;
  - show low confidence or `estimating` when evidence is insufficient.
- Historical performance is keyed by stable job/folder-pair context and hash/transfer characteristics.
- Historical data influences estimates and reports only; it never changes plan safety, execution order, verification, finalization, or success/failure.
- Reports include a compact performance summary and, when reliable history exists, a historical comparison note.

## Non-goals

- Do not add folder-row progress bars for this feature.
- Do not implement pipelined/concurrent ETA before bounded staged execution exists.
- Do not add low-level OS performance counters.
- Do not replace checksum verification, safety gates, or suspicious-batch blocking with performance heuristics.
- Do not introduce SQLite until JSON storage proves inadequate.
- Do not restore the Preflight pane as a user-facing path. The Review-plan surface is the run inspection surface.
- Do not add CLI benchmark commands in this active plan. Benchmark and performance diagnostic commands belong to Phase 15 in `docs/AegisSync-ImplementationPlan.md`.

## Assumptions

- The current dirty worktree contains a partial live Review-plan progress strip. Stage 1 starts by reconciling and stabilizing that slice rather than reimplementing it from scratch.
- `docs/AegisSync-Performance-Evaluation-Design.md` is the design source for historical performance, rolling averages, file-size buckets, ETA confidence, and reports.
- The existing rolling 60-second calculation in `JobExecutionProgressCalculator` remains the live-data priority.
- Durable performance history should be stored as per-job JSON sidecars under the AegisSync-owned profiles root:
  `<ProfilesFolder>\performance\<profileId>.performance.json`. Do not add a hidden `.aegissync` layer, and do not embed mutable performance telemetry in `<job-name>.profile.json`.
- Performance history records must be keyed per folder pair and per source/destination root identity so jobs that touch different hardware, network shares, or WORM-style storage do not contaminate each other's estimates.
- Grouped jobs should expose aggregate execution progress only when requested with `includeExecutionProgress=true`, preserving fast history loading.

## Behavior-Preserving Boundary

These behaviors must remain unchanged unless a stage explicitly says otherwise:

- Plan review remains mandatory before execution.
- Copy completion alone is not success; verification/finalization remain required.
- The authoritative side of one-way sync is not modified.
- Suspicious mass-change plans remain blocked/escalated before execution.
- Endpoint trust, restricted-path checks, staging, checksum proof, finalization, failure artifacts, and resume behavior remain unchanged.
- Existing job, plan, report, endpoint-work, and event artifacts remain readable.
- Existing HTTP contracts remain backward-compatible; new fields must be optional or additive.
- Existing WPF commands and row-level action approvals/skips keep their current semantics.
- Historical performance data can be absent, corrupt, or stale without blocking job execution or Review-plan loading.

## Risks

- Misleading ETA if historical data overrides fresh live measurements.
- Durable history corruption if multiple terminal runs for the same job update that job's performance sidecar concurrently.
- Contract drift if API DTOs grow in a way that breaks old clients/tests.
- Layer drift if WPF starts recomputing ETA from row state or logs.
- Report noise if tiny or anomalous runs update history.
- False confidence if estimates are shown without enough samples.

## Stage 1 - Stabilize the Current Live Review Progress Slice

Stage type: implementation and verification
Stage status: Completed 2026-06-13

Goal: Keep the current overall progress strip as the stable "now" slice, remove duplicated display logic where practical, and prove WPF consumes Application/orchestrator snapshots only.

Files:

- Modify: `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- Modify: `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
- Modify: `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
- Modify: `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
- Modify: `tests/AegisSync.Presentation.Tests/JobDetailsViewModelTests.cs`
- Modify: `tests/AegisSync.Presentation.Wpf.Tests/WpfCompositionSourceTests.cs`

Steps:

- [x] Reconcile the existing dirty progress-strip changes and confirm the Review plan shows one run-level progress strip in the open filter area or below filters when layout width is constrained.
- [x] Extract Presentation-only progress text formatting into a focused helper owned by Presentation, for example `src/AegisSync.Presentation/ViewModels/ExecutionProgressDisplayFormatter.cs`, if doing so removes duplicated `JobExecutionProgressDto` formatting between `JobDetailsViewModel` and `PlanReviewStepViewModel`.
- [x] Keep `RunExecutionProgressPercent` based on `(CopiedBytes + VerifiedBytes) / (TotalCopyBytes + TotalVerifyBytes)`.
- [x] Keep row-level progress bars only for long active copy/verify states in the State cell.
- [x] Add/adjust ViewModel tests proving:
  - single retained running jobs request execution progress and show the strip;
  - grouped retained running jobs request aggregate execution progress and show the strip;
  - copied-only progress does not render as complete before verification bytes are done;
  - no progress strip appears when no meaningful progress snapshot exists.
- [x] Add/adjust WPF source tests proving `NewJobView.xaml` binds to ViewModel progress properties and does not reference Application calculator classes directly.

Stage 1 implementation summary:

- Added `src/AegisSync.Presentation/ViewModels/ExecutionProgressDisplayFormatter.cs` as the shared Presentation-owned formatter for `JobExecutionProgressDto`.
- Updated `JobDetailsViewModel` and `PlanReviewStepViewModel` to use the shared formatter for hash-proof percent and execution progress text.
- Kept the Review-plan progress strip bound to ViewModel snapshot properties in `NewJobView.xaml`.
- Added tests for no meaningful progress and WPF binding/source guardrails.
- Ran the required code-review pass for the cross-ViewModel formatting extraction; no blocking findings were found. Remaining caveat: source tests do not prove narrow-window visual feel, so manual UI inspection remains useful after the UI stages.

Verification:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Verification results:

- 2026-06-13: `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false` passed: 254 passed, 0 failed.
- 2026-06-13: `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false` passed: 7 passed, 3 skipped, 0 failed.
- 2026-06-13: `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false` passed with 0 warnings and 0 errors.

Expected outcome:

- Current Review-plan strip remains visible for live retained runs.
- Job details and Plan review use consistent copy/verify/ETA wording.
- No Application or Infrastructure implementation detail is introduced into WPF.

Rollback point:

- Revert only the Presentation helper/layout/test edits from this stage. Existing service progress contracts remain untouched.

Stop/review criteria:

- Stop if the progress strip cannot be kept visually quiet without changing Review-plan row layout semantics.
- Run `.agents/skills/code-review/SKILL.md` if formatting extraction touches both Job details and Plan review.

## Stage 2 - Define Application Historical Performance Models and Estimator Contract

Stage type: implementation and characterization tests
Stage status: Completed 2026-06-13

Goal: Add the Application-owned types and estimator seams needed for historical estimates without persistence or service wiring.

Files:

- Create: `src/AegisSync.Application/Models/Performance/FileSizeBucket.cs`
- Create: `src/AegisSync.Application/Models/Performance/PerformanceHistoryKey.cs`
- Create: `src/AegisSync.Application/Models/Performance/PerformanceHistoryRecord.cs`
- Create: `src/AegisSync.Application/Models/Performance/PerformanceObservation.cs`
- Create: `src/AegisSync.Application/Ports/IPerformanceHistoryStore.cs`
- Create: `src/AegisSync.Application/Services/PerformanceHistoryPolicy.cs`
- Create: `src/AegisSync.Application/Services/PerformanceEstimateSeeder.cs`
- Modify: `src/AegisSync.Application/Models/JobExecutionProgressDto.cs`
- Modify: `src/AegisSync.Application/Services/JobExecutionProgressCalculator.cs`
- Modify: `tests/AegisSync.Application.Tests/Services/JobExecutionProgressCalculatorTests.cs`
- Create: `tests/AegisSync.Application.Tests/Services/PerformanceHistoryPolicyTests.cs`
- Create: `tests/AegisSync.Application.Tests/Services/PerformanceEstimateSeederTests.cs`

Steps:

- [x] Add `FileSizeBucket` with the three operational bucket boundaries from the design doc:
  - Tiny: `< 64 KiB`
  - Small: `64 KiB` through `< 32 MiB`
  - Large: `>= 32 MiB`
- [x] Keep the model extensible enough to split `Large` into medium/very-large sub-buckets later if real observations show materially different throughput after normalizing for bytes.
- [x] Add `PerformanceHistoryKey` with the initial stable fields:
  - `ProfileId`
  - `FolderPairId`
  - `SyncDirection`
  - `SourceEndpointId`
  - `DestinationEndpointId`
  - `HashAlgorithm`
  - `TransferMode`
  - optional descriptive source/destination paths stored outside equality if needed.
- [x] Stage 3 follow-up: add or confirm `SourceRootIdentity` and `DestinationRootIdentity` as key fields before durable persistence.
- [x] Add `PerformanceHistoryRecord` with the first supported subset:
  - `SchemaVersion`
  - `Key`
  - `SampleCount`
  - `LastUpdatedUtc`
  - `LastRunId`
  - `CopyThroughputBytesPerSecondEma`
  - `VerifyThroughputBytesPerSecondEma`
  - `ActionOverheadSecondsEma`
  - `FinalizationOverheadSecondsEma`
  - `LastRunWasAnomalous`
- [x] Add `PerformanceObservation` with enough data to update the record after a terminal successful run:
  - run id, key, timestamps, counts, copy bytes/duration, verify bytes/duration, action overhead, finalization overhead, failure/cancel flags.
- [x] Add `IPerformanceHistoryStore` in Application with:

```csharp
Task<PerformanceHistoryRecord?> TryLoadAsync(PerformanceHistoryKey key, CancellationToken cancellationToken);
Task SaveObservationAsync(PerformanceObservation observation, CancellationToken cancellationToken);
```

- [x] Add `PerformanceHistoryPolicy` for eligibility and bounded EMA updates:
  - update when at least 5 completed file actions or at least 1 GiB copied/verified;
  - reject cancelled runs with too little data;
  - reject failure-dominated runs;
  - mark but do not fully trust anomalous samples outside bounded update ranges.
- [x] Add `PerformanceEstimateSeeder` that returns copy/verify rates and overhead defaults from history only when live rolling/observed rates are unavailable or immature.
- [x] Extend `JobExecutionProgressDto` additively with optional fields only, such as `EstimateSource`, `HistoricalSampleCount`, or `PerformanceNote`, if Stage 3 needs them for honest UI display.
- [x] Preserve existing `JobExecutionProgressCalculator.CalculateAsync` overloads and introduce optional history/seeding parameters without breaking current callers.

Tests:

- [x] Bucket boundary tests for `FileSizeBucket`.
- [x] Eligibility tests for tiny, cancelled, failure-dominated, and valid runs.
- [x] EMA bounded update tests proving one extreme anomaly cannot destroy the historical estimate.
- [x] Seeder tests proving live rolling rates beat history, whole-run observed rates beat history, and history is used only when live data is absent/immature.
- [x] Backward-compatible calculator tests proving existing no-history results are unchanged.

Stage 2 implementation summary:

- Added Application-owned performance bucket, history key, history record, observation, and description models.
- Added `IPerformanceHistoryStore` as an Application port without adding any Infrastructure persistence yet.
- Added `PerformanceHistoryPolicy` for minimum-work eligibility, failure-dominated rejection, and bounded EMA anomaly handling.
- Added `PerformanceEstimateSeeder` to prioritize rolling live rates, then observed whole-run rates, then historical rates.
- Extended `JobExecutionProgressDto` additively with `EtaEstimateSource` and `HistoricalSampleCount`.
- Extended `JobExecutionProgressCalculator` with optional history parameters while preserving existing no-history call behavior.
- Added Application tests for bucket boundaries, policy eligibility, bounded anomaly updates, seeder priority, and pending-plan history seeding.

Verification results:

- 2026-06-13: `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed: 372 passed, 0 failed.
- 2026-06-13: `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false` passed with 0 warnings and 0 errors.

Deviations:

- None. Durable storage and service wiring remain deferred to later stages.

Risks and assumptions:

- The history key uses string identifiers for profile, folder pair, direction, endpoints, hash algorithm, and transfer mode. Stage 3 must add or confirm stable source/destination root identity fields before persistence; endpoint ids alone are not precise enough for jobs whose folder pairs span different hardware or network roots.
- Group aggregation does not yet surface history source/sample metadata; Stage 5 owns historical seeding for service snapshots and group aggregation semantics.

Verification:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Expected outcome:

- Application has a clear historical-performance policy boundary.
- No Infrastructure, WPF, or HTTP dependency appears in the new Application types.

Rollback point:

- Revert the new Application performance types and calculator optional-parameter changes. Existing live progress remains.

Stop/review criteria:

- Stop if historical seeding requires changing existing success/failure semantics or job event meaning.
- Run `.agents/skills/architecture-review/SKILL.md` before continuing if the estimator starts needing Infrastructure or Presentation details.

## Stage 3 - Add Durable JSON Performance History Storage

Stage type: implementation and persistence tests
Stage status: Completed 2026-06-14

Goal: Implement the Application history port in Infrastructure with inspectable JSON, schema versioning, and atomic writes.

Files:

- Create: `src/AegisSync.Infrastructure/Performance/JsonPerformanceHistoryStore.cs`
- Create: `src/AegisSync.Infrastructure/Performance/PerformanceHistoryDocument.cs`
- Create: `src/AegisSync.Infrastructure/Performance/NoOpPerformanceHistoryStore.cs`
- Modify: `src/AegisSync.Application/Models/Performance/PerformanceHistoryKey.cs` if Stage 2 has not yet added explicit source/destination root identity fields.
- Modify: `tests/AegisSync.Application.Tests/Services/PerformanceHistoryPolicyTests.cs` or related key tests if the key shape changes.
- Modify: service/infrastructure composition root files after locating the existing registration pattern.
- Create: `tests/AegisSync.Infrastructure.Tests/Performance/JsonPerformanceHistoryStoreTests.cs`

Steps:

- [x] Resolve the store path from `WizardWorkspaceOptions.ProfilesFolder` / orchestrator profile configuration.
- [x] Store one JSON sidecar per saved job definition at:
  `<ProfilesFolder>\performance\<profileId>.performance.json`.
- [x] Do not create or use `<ProfilesFolder>\.aegissync` for performance history; `<ProfilesFolder>` is already AegisSync-owned.
- [x] Do not embed performance data in `<job-definition-name>.profile.json`; keep job definition and runtime telemetry separate.
- [x] Ensure `PerformanceHistoryKey` includes source/destination root identity as key fields, not only descriptive path metadata.
- [x] Define JSON document shape:

```json
{
  "schemaVersion": 1,
  "jobDefinitionName": "<job-definition-name>",
  "profileId": "<profile-id>",
  "records": []
}
```

- [x] Store root identities in keys and descriptive path metadata separately so path text helps humans but does not become the only identity.
- [x] Implement read behavior:
  - missing sidecar returns no record;
  - unknown schema version fails closed by ignoring the file and logging/reporting the reason through existing logging if available;
  - invalid JSON returns no record and does not block job execution.
- [x] Implement write behavior:
  - read current document;
  - update one record through `PerformanceHistoryPolicy`;
  - write to a unique temp file in the same directory;
  - replace or move atomically according to existing repository file-store patterns;
  - clean temp file conservatively after failure.
- [x] Add async cancellation token use to all file I/O.
- [x] Register `IPerformanceHistoryStore` in the orchestrator/service composition path only.

Tests:

- [x] Missing per-job sidecar returns null.
- [x] Save creates `performance\<profileId>.performance.json` with schemaVersion 1 and one record.
- [x] Second save updates only matching key.
- [x] Different folder pairs or different source/destination root identities create separate records.
- [x] Different job definitions write different sidecar files.
- [x] Invalid JSON does not throw into service callers.
- [x] Save is atomic enough that a failed write leaves either the old complete document or no partial main document.
- [x] Cancellation token is passed into async file operations where practical.

Stage 3 implementation summary:

- Added `JsonPerformanceHistoryStore` as the Infrastructure implementation of `IPerformanceHistoryStore`.
- Added inspectable per-job sidecar documents under `<ProfilesFolder>\performance\<profileId>.performance.json` with `schemaVersion`, `jobDefinitionName`, `profileId`, `updatedAtUtc`, and `records`.
- Added `SourceRootIdentity` and `DestinationRootIdentity` to `PerformanceHistoryKey` before any durable history is written.
- Added `NoOpPerformanceHistoryStore` so orchestrator mode can still run when profiles are intentionally disabled.
- Registered `IPerformanceHistoryStore` in the orchestrator service composition path and mirrored it in the service test fixture.
- Serialized same-process writes per sidecar and kept the existing temp-file plus `File.Replace`/`File.Move` write pattern.
- Added Infrastructure tests for missing, created, updated, separated, corrupt, blocked-write, and concurrent same-job history writes.
- Ran the required code-review pass for the durable JSON artifact. Initial review found the need for same-process per-sidecar serialization and explicit root sidecar metadata; both were fixed before completion. No blocking findings remain.

Verification results:

- 2026-06-14: `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false` passed: 142 passed, 1 skipped, 0 failed.
- 2026-06-14: `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed: 373 passed, 0 failed.
- 2026-06-14: `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false` passed: 59 passed, 0 failed.
- 2026-06-14: `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false` passed with 0 warnings and 0 errors.

Deviations:

- Added `NoOpPerformanceHistoryStore` beyond the original file list so the orchestrator can keep supporting the existing "profiles folder disabled" startup path.

Verification:

```powershell
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Expected outcome:

- Historical performance is durable, inspectable, co-located with the saved job definitions, and separated per job/root identity.
- Corrupt or absent history cannot prevent a job from running or a review surface from loading.

Rollback point:

- Unregister `IPerformanceHistoryStore` and remove the Infrastructure store files. Application calculator continues to work without history.

Stop/review criteria:

- Run `.agents/skills/code-review/SKILL.md` before service wiring because this stage changes a durable artifact.

## Stage 4 - Record Performance Observations at Safe Job Terminal Points

Stage type: implementation and service/job tests
Stage status: Completed 2026-06-14

Goal: Update historical performance only after jobs have completed enough valid work, without changing execution safety or terminal-state semantics.

Files:

- Modify: `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs` only if endpoint exposure needs constructor/dependency changes.
- Modify: the orchestrator job execution/finalization service that currently writes terminal job state and reports, after locating the exact owner.
- Modify: report writer inputs if observations are easiest to build during report generation.
- Create/modify: service tests under `tests/AegisSync.Service.Tests/`.
- Create/modify: Application tests if observation building lives in Application.

Steps:

- [x] Locate the code path that transitions jobs to `Completed`, `Failed`, and `Cancelled`.
- [x] Add an Application service, for example `PerformanceObservationBuilder`, that builds one observation per child job/folder pair from:
  - run id;
  - profile/folder-pair identifiers;
  - plan actions;
  - action event log;
  - current action states;
  - hash algorithm and transfer mode.
- [x] Have the orchestrator call the builder only after terminal state is durable.
- [x] Call `IPerformanceHistoryStore.SaveObservationAsync` only when `PerformanceHistoryPolicy` says the observation is eligible.
- [x] For grouped jobs, record per child/folder-pair observations rather than one broad group-only observation.
- [x] Do not record observations for blocked plans that never executed.
- [x] Do not record observations for retained review-only inspections.
- [x] Ensure history-write failure is non-fatal to job completion; record/report the failure through existing logging/diagnostics if available.

Tests:

- [x] Completed job with enough work writes one observation.
- [x] Group job writes one observation per eligible child.
- [x] Cancelled job with too little data writes no observation.
- [x] Failure-dominated job writes no observation.
- [x] History-write exception does not turn a completed job into a failed job.
- [x] Observation key includes hash algorithm and transfer mode.

Stage 4 implementation summary:

- Added `PerformanceObservationBuilder` in Application to build conservative per-job observations from plans plus durable action events.
- Extended job metadata, submit DTOs, submit files, and HTTP/group submission mapping with optional `FolderPairId`, preserving backward compatibility for old job artifacts and submit files.
- Updated `OrchestratorPlanSubmissionService` and `OrchestratorJobRecoveryService` to record eligible observations only after durable terminal status updates.
- Kept history writes nonfatal: storage exceptions are swallowed after the terminal job state and reports are already durable.
- Updated the single-plan WPF submission path to include the folder-pair id when the run comes from a saved job/folder pair; group submissions already carried per-child ids.
- Ran the required code-review pass for terminal job behavior. Review found the missing single-plan folder-pair id path; it was fixed with Presentation test coverage before completion.

Verification results:

- 2026-06-14: `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed: 379 passed, 0 failed.
- 2026-06-14: `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false` passed: 254 passed, 0 failed.
- 2026-06-14: `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false` passed: 59 passed, 0 failed.
- 2026-06-14: `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false` passed: 142 passed, 1 skipped, 0 failed.
- 2026-06-14: `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false` passed: 10 passed, 0 failed.
- 2026-06-14: `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false` passed with 0 warnings and 0 errors.

Deviations:

- No explicit logging hook was added for history write failures because the affected Application services do not currently own a logging abstraction. Failures remain nonfatal as required; adding structured diagnostics can be done later without changing job safety semantics.

Verification:

```powershell
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Expected outcome:

- Real successful runs begin producing safe historical performance records.
- History writes are helpful diagnostics, not part of the safety proof.

Rollback point:

- Remove the terminal observation call and DI registration. Existing performance-history files can remain as inert diagnostics.

Stop/review criteria:

- Run `.agents/skills/code-review/SKILL.md` because this stage touches service/job terminal behavior.
- Stop if the terminal job path is unclear or mixed with endpoint finalization logic; use `.agents/skills/refactor-planning/SKILL.md` for that narrower ownership problem first.

## Stage 5 - Seed ETA from Historical Performance in Service Snapshots

Stage type: implementation and contract tests
Stage status: Completed 2026-06-14

Goal: Use historical performance to improve early estimates while preserving the rolling 60-second live-data priority.

Files:

- Modify: `src/AegisSync.Application/Services/JobExecutionProgressCalculator.cs`
- Modify: `src/AegisSync.Application/Services/JobExecutionProgressAggregator.cs`
- Modify: `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs`
- Modify: `tests/AegisSync.Application.Tests/Services/JobExecutionProgressCalculatorTests.cs`
- Modify: `tests/AegisSync.Service.Tests/OrchestratorHttpContractTests.cs`

Steps:

- [x] Load `PerformanceHistoryRecord` for each job/folder pair when computing detailed job or group progress with `includeExecutionProgress=true`.
- [x] Pass history into `JobExecutionProgressCalculator` through optional parameters or a small Application estimator service.
- [x] Preserve priority order:
  - active rolling 60-second rate;
  - whole-run observed rate;
  - historical rate;
  - default/estimating state.
- [x] For group jobs, calculate child snapshots with their own history, then aggregate.
- [x] Aggregate ETA confidence conservatively; the group should not claim higher confidence than its weakest material child.
- [x] Keep list endpoints fast by leaving default group list progress/history omitted.
- [x] Add optional `EstimateSource`/confidence details to DTOs only if needed for UI honesty.

Tests:

- [x] Pending job with reliable history has non-null cautious ETA and low/medium confidence.
- [x] Active job with rolling live rate ignores stale historical rate.
- [x] Group job with mixed child history aggregates progress and confidence conservatively.
- [x] Default list endpoints still omit execution progress.
- [x] Missing/corrupt history produces the same response shape as no history.

Stage 5 implementation summary:

- Added `PerformanceHistoryKeyBuilder` in Application so observation recording and service snapshot loading use the same per-job/per-root key construction.
- Updated the HTTP job status endpoint to load matching history and pass it into `JobExecutionProgressCalculator`.
- Extended group child records additively with `JobDefinitionName`, allowing queued/unclaimed group children to use saved-job history before `job.json` exists.
- Updated group detail progress to calculate child snapshots with their own history and aggregate them conservatively.
- Updated `JobExecutionProgressAggregator` to preserve `EtaEstimateSource`, summed historical sample count, and weakest confidence across child snapshots.
- Kept list endpoints fast: group list calls still request no execution progress and do not load plan/history data.

Verification results:

- 2026-06-14: `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed: 380 passed, 0 failed.
- 2026-06-14: `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false` passed: 62 passed, 0 failed.
- 2026-06-14: `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false` passed: 142 passed, 1 skipped, 0 failed.
- 2026-06-14: `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false` passed with 0 warnings and 0 errors.

Deviations:

- Added `JobDefinitionName` to `JobGroupChildRecord` beyond the original file list so queued child progress can look up per-job history before the child job is materialized. Existing group artifacts remain compatible because the new field is optional.

Verification:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Expected outcome:

- Early Review-plan ETA can be useful before enough live data exists.
- Live measurements take over as soon as they are meaningful.

Rollback point:

- Keep the store and observation recording but stop passing history into the calculator. Historical data remains available for reports later.

Stop/review criteria:

- Run `.agents/skills/architecture-review/SKILL.md` if HTTP endpoint code begins to contain estimate policy rather than Application calls.

## Stage 6 - Complete Review and Job Details Display Semantics

Stage type: implementation and UI behavior tests

Goal: Show the improved snapshot clearly without introducing visual clutter or false precision.

Files:

- Modify: `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- Modify: `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
- Modify: `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
- Modify: `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
- Modify: `tests/AegisSync.Presentation.Tests/JobDetailsViewModelTests.cs`

Steps:

- [x] Display compact text in Review plan, for example:

```text
Overall 18% - Copy 8.1 GB of 44.9 GB - Verify 0 bytes of 44.9 GB - ETA measuring...
```

- [x] When history seeds the estimate, use honest wording such as:

```text
ETA about 12 min, using previous runs until live speed is measured
```

- [x] When confidence is low or no rate exists, show `ETA measuring...` rather than precise seconds.
- [x] Keep the progress strip in the open filter area when width allows and under filters when constrained.
- [x] Keep the Details box focused on warnings, preparation/run log, and retained-run notes; do not move ETA policy text into the details log.
- [x] Keep Close as the only bottom-left navigation button in Review.

Tests:

- [x] ViewModel text test for live estimate.
- [x] ViewModel text test for history-seeded estimate.
- [x] ViewModel text test for insufficient evidence.
- [x] Test that the Close command remains the only Review bottom navigation command if existing tests cover command visibility.

Verification:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Manual check:

- Start a representative run and confirm the Review window shows:
  - details box;
  - filter row;
  - one overall progress strip;
  - plan rows after preparation;
  - row-level active progress only for the active file.

Expected outcome:

- Users get one useful overall answer without a sea of progress bars.

Rollback point:

- Revert only Presentation display text/layout changes. Service snapshots remain compatible.

## Stage 7 - Add Report-Level Performance Summary

Stage type: implementation, reporting tests, documentation

Goal: Make performance history inspectable after the run through reports, without turning reports into prediction engines.

Files:

- Modify: existing report writer files under `src/AegisSync.Infrastructure/Reports/` after locating current report ownership.
- Modify: report models under `src/AegisSync.Application/` if report input models are Application-owned.
- Modify/create: tests under `tests/AegisSync.Infrastructure.Tests/Reports/`.
- Modify: `docs/AegisSync-Performance-Evaluation-Design.md`.

Steps:

- [x] Add a `Performance Summary` section to Markdown/HTML report output when execution progress or observations exist.
- [x] Include:
  - total elapsed;
  - copy bytes;
  - verified bytes;
  - average copy throughput;
  - average endpoint verification throughput;
  - files completed;
  - average action overhead when available;
  - ETA confidence at midpoint only if the data exists;
  - historical comparison only if there is a reliable prior record.
- [x] Add a short anomaly note when `PerformanceHistoryPolicy` marks the run anomalous.
- [x] Keep machine-readable report JSON additive and schema/version-aware if report JSON exists.

Tests:

- [x] Report includes performance summary for a completed run with measurements.
- [x] Report omits historical comparison when no reliable history exists.
- [x] Report includes anomaly note for anomalous observation.
- [x] Existing report tests keep their current expected safety/action content.

Verification:

```powershell
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Expected outcome:

- Performance becomes auditable after the run, not only visible while running.

Rollback point:

- Revert report writer/model additions. History and Review progress continue to function.

Stop/review criteria:

- Run `.agents/skills/documentation-refresh/SKILL.md` because report content and design status changed.

## Stage 8 - Final Review, Documentation Refresh, and Plan Completion

Stage type: review, documentation, cleanup

Goal: Close the feature cleanly once implementation stages are complete.

Files:

- Modify: `docs/AegisSync-Performance-Evaluation-Design.md`
- Modify: `docs/AegisSync-UIBehaviour.md`
- Modify: `docs/PROJECT-GUIDE.md` if user-visible workflow or commands changed.
- Modify: `.agents/context/progress.md`
- Move: this plan from `.agents/implementation-plans/active/` to `.agents/implementation-plans/completed/` after user acceptance.

Steps:

- [x] Run `code-review` for the full diff.
- [x] Run `architecture-review` focused on layer boundaries and runtime ownership.
- [x] Run `documentation-refresh`.
- [x] Update docs to state:
  - Review plan is the run progress surface;
  - overall progress uses copy+verify hash-proof semantics;
  - live rolling rates outrank historical rates;
  - historical performance is diagnostic/estimation only;
  - durable history format/location and schema version.
- [x] Update `.agents/context/progress.md` with implemented stages, verification, and remaining follow-up.
- [x] Move this plan to `.agents/implementation-plans/completed/` only after implementation is accepted.

Final verification:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Expected outcome:

- Feature is implemented, reviewed, documented, and the active plan is no longer active.

## Smallest Safe First Step

Finish Stage 1 only: stabilize the current live Review-plan progress strip and extract shared Presentation formatting if it clearly reduces duplication. This keeps the user-visible benefit while deferring persistence and historical estimation until the current slice is clean.

## Alternatives Considered

- Folder-row progress bars: rejected for this feature because they create visual noise and duplicate the active State-cell progress behavior.
- WPF-calculated ETA from row states: rejected because Presentation must not own execution/progress policy.
- HTTP endpoint calculates history policy inline: rejected because service endpoints should translate/orchestrate, not own estimation policy.
- SQLite history store first: rejected because JSON is inspectable and adequate for the first durable history implementation.
- Historical estimate before live strip: rejected because the rolling 60-second live snapshot is already implemented and should remain the primary truth source.

## Overall Verification Strategy

- Application unit tests for buckets, eligibility, EMA updates, seeding priority, and no-history compatibility.
- Infrastructure tests for JSON history read/write, schema behavior, corruption tolerance, and atomic writes.
- Service contract tests for optional progress inclusion, group aggregation, history-seeded estimates, and history-write non-fatal behavior.
- Presentation ViewModel tests for display text, progress percent, estimate source wording, and absent-progress cases.
- WPF source tests for binding/layout guardrails.
- Manual WPF check with a real mixed workload after Stage 6.

## Overall Documentation Impact

Documentation refresh is required after implementation because this feature changes:

- user-visible Review-plan progress behavior;
- durable performance-history artifacts;
- performance/ETA semantics;
- report content;
- `.agents/context/progress.md` project status.

The likely docs to refresh are:

- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/PROJECT-GUIDE.md`
- `.agents/context/progress.md`

## Final User Test Instructions

Post-completion user test: mandatory.

After all implementation stages are complete:

1. Start the AegisSync orchestrator/endpoints and WPF UI using the normal local full-stack launch profile.
2. Run a representative one-way sync job with mixed file sizes and checksum verification enabled.
3. During preparation and execution, inspect the Review window:
   - the Details box should remain visible and focused on warnings/log notes;
   - the filter row should remain usable;
   - a single overall progress strip should appear for live retained execution progress;
   - the progress percentage should not reach complete merely because copy bytes are done while verification bytes remain;
   - row-level progress should appear only for long active copy/verify rows.
4. Let the run complete, then reopen the historical/retained run review:
   - the run should load without submitting another job;
   - terminal row states should remain truthful;
   - performance summary/report artifacts should be inspectable once report stages are implemented.
5. Run a second similar job after history recording is implemented:
   - early ETA should be seeded from previous history only until live speed is measured;
   - live rolling rates should take precedence once available.
6. Cleanup any scratch source/destination folders and generated test jobs only through the normal project-safe cleanup path.

## Review Stop Points

- After Stage 1: review UI behavior and current dirty progress-strip baseline.
- After Stage 2: architecture review if any new model feels like Domain rather than Application.
- After Stage 3: code review for durable JSON artifact safety.
- After Stage 4: code review for terminal job/update behavior.
- After Stage 5: architecture review if endpoint or HTTP code starts owning estimator policy.
- After Stage 7: documentation refresh for reports and performance design.
- After Stage 8: full code review and architecture review before moving plan to completed.

## Resolved Questions

1. Historical comparison is report-focused. The Review strip remains a compact live/seeded ETA surface and does not show historical comparison text.
2. The first performance-history implementation uses schema/versioned per-key bounded overwrite records. Retention queues and richer history aging are deferred until there is evidence they are needed.
## Completion Log

- 2026-06-13: Plan created from `refactor-planning` for the complete performance progress and ETA feature. No source code implementation performed as part of plan creation.
- 2026-06-13: Stage 1 completed. Presentation progress formatting was consolidated, Review-plan progress tests were extended, WPF binding source guardrails were added, code-review pass found no blocking issues, and the planned Stage 1 verification passed.
- 2026-06-13: Stage 2 completed. Application-owned performance history models, estimator seeding, eligibility policy, additive progress DTO fields, and characterization tests were added. Application tests and solution build passed.
- 2026-06-13: Decision recorded: AegisSync does not support ad-hoc jobs. Performance history can assume saved job definitions and stable folder-pair identifiers; no path-based fallback key is required.
- 2026-06-14: Decision recorded: durable performance history will use per-job JSON sidecars under `<ProfilesFolder>\performance\`, not a global all-jobs file, not `<ProfilesFolder>\.aegissync\`, and not embedded in `<job-name>.profile.json`. Records must be separated per folder pair and source/destination root identity.
- 2026-06-14: Stage 3 completed. Added Infrastructure JSON performance-history sidecars, per-root history key fields, orchestrator DI registration, no-op disabled-profile store, durable persistence tests, and a code-review pass. Infrastructure/Application/Service tests and the temp-output solution build passed.
- 2026-06-14: Stage 6 completed. Review and job-details progress text now says `ETA measuring...` when no ETA evidence exists, labels history-seeded ETA as using previous runs until live speed is measured, keeps the progress strip in the Review filter area, keeps Details focused on warnings/logs, and preserves Close as the only Review bottom-left navigation command. Added Presentation ViewModel tests for history-seeded and insufficient-evidence ETA wording; fixed the WPF smoke-test harness to ignore incomplete copied apphost outputs. Verification passed: `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`, `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false` with `AEGISSYNC_RUN_UI_TESTS=1`, and `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`.
- 2026-06-14: Stage 7 completed. Run reports now have schema version `7` with optional `performanceSummary`, Markdown reports render a `Performance Summary` section when observations exist, JSON reports include additive performance summary fields, and orchestrator report-writing attaches observation-derived performance facts before history is saved. Historical comparison and anomaly notes are based only on prior history records loaded before the current run is recorded. Updated `docs/AegisSync-Performance-Evaluation-Design.md`. Verification passed: Domain, Application, Infrastructure, Service, and CLI test projects plus `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`.
- 2026-06-14: Decision recorded: CLI benchmark and performance diagnostic commands are out of scope for this active performance progress/ETA plan. They were moved to Phase 15 in `docs/AegisSync-ImplementationPlan.md`, together with finished-solution user/admin documentation work.
- 2026-06-14: Stage 8 review and documentation refresh completed except final plan archival pending user acceptance. Code review found and fixed two final issues: cancellation is no longer swallowed by performance-history attachment paths, and report overhead deltas are now labelled `higher`/`lower` instead of `faster`/`slower`. Architecture review confirmed Application owns estimator/history policy, Infrastructure owns JSON sidecars/report writing, service endpoints orchestrate/translate, and Presentation displays UI-neutral snapshots only. Updated `docs/AegisSync-Performance-Evaluation-Design.md`, `docs/AegisSync-UIBehaviour.md`, `docs/PROJECT-GUIDE.md`, and `.agents/context/progress.md`. Verification passed: Application, Infrastructure, Service, Presentation, WPF opt-in, CLI tests, and temp-output solution build.
- 2026-06-14: User accepted the performance/progress work. Plan status changed to Completed and the plan was moved from `.agents/implementation-plans/active/` to `.agents/implementation-plans/completed/`.
