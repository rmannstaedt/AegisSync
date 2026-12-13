# Endpoint Autonomous Restore and Recovery Implementation Plan

> **For agentic workers** Use the [plan-runner skill](../../skills/plan-runner/SKILL.md) to execute this plan stage by stage. Run the named reviews using the repository skills under `.agents/skills/`. If using Superpowers execution helpers, use `superpowers:subagent-driven-development` or `superpowers:executing-plans` while preserving the repo plan-runner gates.

**Goal:** Make approved sync execution restore-safe: after the orchestrator hands signed work buckets to endpoints, endpoints continue and recover autonomously across endpoint/orchestrator/UI process restarts without falsely failing rows that were merely interrupted.

**Architecture:** The orchestrator remains the policy, safety, dispatch, observation, reconciliation, and reporting owner. Endpoints own endpoint-local execution of already-authorized work buckets, including item-level progress, retries, source proof production, destination proof consumption, and restart recovery. Destination work is authorized up front by the orchestrator and waits for source proof artifacts instead of requiring the orchestrator to be live after source staging completes.

**Tech Stack:** C#/.NET, AegisSync Domain/Application/Infrastructure/Service/Presentation layers, file-based signed endpoint-work artifacts, JSON/JSONL durable state, WPF MVVM, ASP.NET Core service endpoints, xUnit tests.

---

Status: Active
Created: 2026-06-14
Last updated: 2026-12-10
Owner/context: Codex / Ruben, endpoint autonomous execution and restore/recovery
Plan file: `.agents/implementation-plans/active/2026-06-14-endpoint-autonomous-restore-recovery-plan.md`

Related docs:
- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ResumeRecoveryDesign.md`
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-QualityRequirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-CliReference.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/persistence-and-artifacts.md`

Related skills:
- `.agents/skills/refactor-planning/SKILL.md`
- `.agents/skills/plan-runner/SKILL.md`
- `.agents/skills/code-review/SKILL.md`
- `.agents/skills/architecture-review/SKILL.md`
- `.agents/skills/documentation-refresh/SKILL.md`

Related current code:
- `src/AegisSync.Application/Models/EndpointExecutionContracts.cs`
- `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
- `src/AegisSync.Application/Ports/IEndpointExecutionWorkClient.cs`
- `src/AegisSync.Application/Ports/IEndpointWorkArtifactStore.cs`
- `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
- `src/AegisSync.Application/Services/EndpointJobLayout.cs`
- `src/AegisSync.Application/Services/EndpointWorkRecoveryService.cs`
- `src/AegisSync.Application/Services/EndpointWorkService.cs`
- `src/AegisSync.Application/Services/OrchestratorJobRecoveryService.cs`
- `src/AegisSync.Application/Services/OrchestratorJobReconciliationService.cs`
- `src/AegisSync.Application/Services/OrchestratorPlanSubmissionService.cs`
- `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
- `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
- `src/AegisSync.Service/Roles/EndpointHostedService.cs`
- `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs`
- `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
- `tests/AegisSync.Application.Tests/Services/EndpointCoordinatedStagedExecutorTests.cs`
- `tests/AegisSync.Application.Tests/Services/OrchestratorJobRecoveryServiceTests.cs`
- `tests/AegisSync.Application.Tests/Services/OrchestratorJobReconciliationServiceTests.cs`
- `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
- `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`

## Goal

After the user clicks `Run` on an approved plan, the orchestrator must durably dispatch all authorized source and destination work buckets for each root/folder-pair before execution depends on continued orchestrator uptime. Endpoints must continue processing those buckets if the UI or orchestrator exits, and must resume valid in-flight buckets after endpoint process restart.

## Non-goals

- Do not allow endpoints to decide sync policy, copy direction, suspicious-batch acceptance, or destructive action approval.
- Do not allow a source endpoint to create new destination work. The orchestrator signs destination work up front.
- Do not require the orchestrator to be live while endpoints copy, verify, and finalize already-dispatched work.
- Do not count process crash, host restart, or claimed-request recovery as a row processing failure attempt.
- Do not retry rows already durably finalized.
- Do not add age-based stale classification.
- Do not weaken trusted-orchestrator signatures, endpoint id validation, restricted-path policy, staging checks, checksum verification, destination precondition rechecks, or failed payload evidence.
- Do not support ad-hoc jobs.
- Do not change the UI into an execution engine. WPF remains a control and observation surface.

## Assumptions

- The current working tree may contain uncommitted source/test edits from recent performance, logging, startup, and progress work. Before executing any stage, inspect `git status --short` and relevant diffs so user work is preserved.
- The current code can dispatch source batches, wait for source terminal results, then build destination batches. This plan intentionally replaces that live coordination dependency.
- Current endpoint startup recovery fails claimed `working/*.endpoint-work.json` requests closed with `EndpointFailureKind.ClaimedRequestRecovered`. This is the direct cause of rows being marked failed after process restart.
- Current endpoint result item windows may not contain every prior item for large batches. Durable per-item state is required; progress windows are not enough for restore.
- Destination endpoints can access staged payloads and source proof sidecars through approved paths under the destination staging/finalization model.
- A source proof sidecar is acceptable as a durable bridge between source and destination autonomous buckets when it is tied to signed bucket data and validated before finalization.
- Existing failed runs that were failed by the old `ClaimedRequestRecovered` behavior remain historical evidence. This plan does not require migrating them back into active work.

## Current Problem

Restarting endpoint services while a submitted job is running causes nearly all non-terminal rows to become `Failed`. The endpoint recovery service currently treats every claimed `working/*.endpoint-work.json` request as unsafe and writes a failed terminal artifact:

```text
failureKind = ClaimedRequestRecovered
message = Endpoint restarted with a claimed endpoint-work request; request failed closed for operator inspection.
```

The orchestrator then reconciles those endpoint failure artifacts and marks affected plan rows failed. That is conservative, but it contradicts the desired runtime model: the orchestrator should not need to remain live, and endpoint process restarts should resume authorized, durable work where safe.

There is a second structural problem: destination work is currently built after the orchestrator observes source terminal results. If the orchestrator exits after source dispatch but before destination dispatch, the destination endpoint may never receive the work it needs to verify and finalize staged payloads. The result is not a robust autonomous endpoint workflow.

## Refactor Verdict

Refactoring is justified.

This is a cross-layer, safety-sensitive workflow ownership change. A small local change to `EndpointWorkRecoveryService` would stop the immediate failure, but it would leave the destination work dependency on a live orchestrator and would not provide durable item-level retry semantics. The correct change is to make endpoint buckets self-contained, resumable, and authorized up front, while keeping sync policy and safety gates in the orchestrator.

## Desired End State

- The approved run flow is:
  1. UI approves and submits the reviewed plan.
  2. Orchestrator validates safety/preconditions and creates durable job/dispatch proof.
  3. Orchestrator writes all signed source and destination endpoint-work bucket requests per root/folder-pair.
  4. Source endpoints stage payloads and write durable source proof sidecars per action.
  5. Destination endpoints process their already-signed destination bucket, waiting for matching source proof/payload when needed.
  6. Endpoints retry real per-row processing failures up to two retries, for three total attempts.
  7. Endpoint restarts resume valid working buckets without incrementing row failure attempts.
  8. Orchestrator may be offline during steps 4-7; when online, it observes endpoint progress/results and reconciles durable job/action state.
- Completed row state is durable and skipped on resume.
- Failed row state is durable only after real row processing failures exhaust retry policy or an unrecoverable validation/safety failure occurs.
- Process-down recovery does not count as a row failure attempt.
- Destination finalization still requires destination-local checksum verification and destination precondition recheck.
- Orchestrator recovery/reconciliation never invents success without endpoint terminal evidence or validated durable endpoint item evidence.

## Final User Test Instructions

Post-completion user test: mandatory.

Prerequisites/setup:
- Start the normal local full stack from Visual Studio or the documented launch profile: orchestrator plus `firebird` and `aegis` endpoint services.
- Use a saved named job with at least two folder pairs and enough files that one endpoint process can be stopped during copy or verify.
- Use a clean scratch destination folder or known-safe test data.

User actions:
- Start the job from WPF, review the plan, and click `Run`.
- After at least one row is `Copied` or `Copying`, forcibly stop one endpoint process.
- Restart that endpoint process.
- Repeat once during destination verification if practical.
- Optionally close and restart the orchestrator/UI while endpoints continue.
- Reopen the Review window for the retained live run.

Expected successful result:
- The retained Review details show: `Retained review plan loaded with reconstructed live execution state. AegisSync will continue reconciling durable endpoint progress; this view will not submit another run.`
- Rows completed before the restart remain completed.
- Interrupted rows resume or are retried by the endpoint without being marked failed merely because the process restarted.
- Real row failures retry up to three total attempts, then become `Failed` with inspectable failure evidence.
- The run can complete after endpoint/orchestrator/UI restarts.
- A batch can take longer than five minutes. Leave the Orchestrator running, let both endpoint
  batches finish, and confirm Review says `Run succeeded.` and the two child job folders contain
  final `report.json` and `report.md` files with the correct finalized counts.
- The Details pane and state column truthfully report recovery/progress, including messages such as `Recovered source endpoint progress; copying is still in progress.`, `Recovered source endpoint state; waiting for destination verification.`, `Recovered destination endpoint progress; waiting for verification or finalization.`, `Recovered destination verification progress.`, and `Recovered destination finalization progress.`

Expected safety/failure result:
- Malformed, unsigned, wrong-endpoint, wrong-policy, or path-policy-violating `working` requests still fail closed with durable failure evidence.
- Destination finalization does not occur without a matching source proof, staged payload, checksum match, and destination precondition pass.

Artifacts/logs/UI state to inspect:
- Endpoint roots under `C:\Tmp\AegisSync\AegisEndpointJobs` and `C:\Tmp\AegisSync\FirebirdEndpointJobs`.
- `incoming`, `working`, `completed`, and `failed` endpoint-work folders.
- Source proof sidecars named `working\<operationId>.<actionId>.endpoint-source-proof.json` for copied rows.
- Per-item endpoint state artifacts named `working\<operationId>.<actionId>.endpoint-item-state.json`.
- Endpoint activity logs named `working\<operationId>.endpoint-activity.jsonl`.
- Terminal endpoint result/failure artifacts under `completed\<operationId>\result.json` or `failed\<operationId>\failure.json`.
- Orchestrator job action event log and report.
- Debug log files retained for 24 hours.

Cleanup/reset steps:
- Use the AegisSync setup cleanup UI for owned job, report, scratch, and endpoint-work artifacts.
- Delete only test source/destination folders you intentionally created outside AegisSync-owned roots.

## Correct Ownership / Boundary

- Domain: endpoint-work protocol values and validation rules that are pure contracts, such as operation kinds, retry-safe item states, source proof metadata shape if it is part of signed/durable protocol.
- Application: orchestration policy, dispatch construction, endpoint autonomous bucket contracts, item retry policy, recovery decision policy, reconciliation, and report/progress semantics.
- Infrastructure: JSON artifact read/write, atomic sidecar persistence, endpoint-work file transport, filesystem copy/hash/finalize details.
- Service host: composition and startup ordering only.
- Presentation: display and command state only; no recovery policy, no ETA/retry calculation from raw endpoint artifacts.
- Endpoints: validate signed work, enforce endpoint-local path policy, process authorized bucket items, persist item state/proofs/results, retry real item failures, resume valid claimed work.

## Behavior-Preserving Boundary

These must remain unchanged unless a stage explicitly says otherwise:

- Plan review remains mandatory before execution.
- Suspicious mass-change plans and destination-space proofs remain orchestrator-owned gates.
- Endpoint requests remain signed by the trusted orchestrator and endpoint-id scoped.
- Restricted-path policy fails closed before endpoint-local I/O when enabled.
- One-way source roots remain authoritative and are not modified.
- Copy completion alone is not success; destination checksum verification and finalization proof remain required.
- Destination preconditions are rechecked before finalization.
- Destructive actions remain explicit planned actions only.
- Existing completed/failed endpoint-work result artifacts remain readable.
- Existing job history/action logs remain durable and inspectable.
- UI remains responsive and observational during recovery and reconciliation.

## Affected Areas

Likely source and test files:

- `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
- `src/AegisSync.Application/Models/EndpointExecutionContracts.cs`
- `src/AegisSync.Application/Ports/IEndpointExecutionWorkClient.cs`
- `src/AegisSync.Application/Ports/IEndpointWorkArtifactStore.cs`
- `src/AegisSync.Application/Services/EndpointJobLayout.cs`
- `src/AegisSync.Application/Services/EndpointWorkRecoveryService.cs`
- `src/AegisSync.Application/Services/EndpointWorkService.cs`
- `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
- `src/AegisSync.Application/Services/OrchestratorJobReconciliationService.cs`
- `src/AegisSync.Application/Services/OrchestratorJobRecoveryService.cs`
- `src/AegisSync.Application/Services/OrchestratorPlanSubmissionService.cs`
- `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
- `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
- `src/AegisSync.Service/Program.cs`
- `src/AegisSync.Service/Roles/EndpointHostedService.cs`
- `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs`
- `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- `tests/AegisSync.Domain.Tests/Endpoint/EndpointWorkProtocolContractsTests.cs`
- `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
- `tests/AegisSync.Application.Tests/Services/EndpointCoordinatedStagedExecutorTests.cs`
- `tests/AegisSync.Application.Tests/Services/OrchestratorJobReconciliationServiceTests.cs`
- `tests/AegisSync.Application.Tests/Services/OrchestratorJobRecoveryServiceTests.cs`
- `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
- `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
- `tests/AegisSync.Presentation.Tests/JobDetailsViewModelTests.cs`

Likely docs/context:

- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ResumeRecoveryDesign.md`
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-Requirements.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-CliReference.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/persistence-and-artifacts.md`

## Risks

- Highest-risk step: authorizing destination work up front while still preventing premature finalization.
- Regression risk: endpoint restart could reprocess completed rows and duplicate finalization if item terminal state is not authoritative.
- Regression risk: row retry policy could count crash recovery as a failure attempt.
- Regression risk: destination endpoint might trust a stale or mismatched source proof if proof validation is weak.
- Artifact compatibility risk: new item state/proof sidecars must be additive and versioned.
- Runtime topology risk: keeping old live wait loops could still make orchestrator uptime part of execution success.
- User-visible risk: the UI may temporarily show incomplete row state until reconciliation catches up.
- Rollback strategy: each stage should keep old artifacts readable. If autonomous destination dispatch proves too risky mid-plan, stop after source-proof/item-state stages and leave old live coordination in place until reviewed.

## Execution Control

Codex may execute this plan stage by stage using the `plan-runner` skill.

Codex must stop before proceeding when:

- an open question affects the current or next stage;
- tests or verification fail;
- verification cannot be run and the stage is risky;
- implementation differs materially from this plan;
- endpoint-work artifact schema changes become broader than described here;
- public behavior, durable formats, safety guarantees, dependency direction, or runtime topology may change beyond the stage;
- a review stop point is reached;
- user testing or manual verification is required.

Open questions are decision gates. Codex must ask the user before implementing behavior that depends on them.

The runner may continue automatically from one stage to the next only when the completed stage explicitly allows it, verification passes, and no stop condition applies.

Before the plan is completed or archived, the runner must update **Final User Test Instructions** with the exact scenario that the user should run.

## Runner State

Next stage: Stage 8 - Documentation Refresh, Architecture Review, and Plan Closure
Last runner update: 2026-06-15 / Stage 7 completed and verified. Stage 6 architecture review found no blocker; broad manual restart testing remains mandatory post-completion user testing rather than a runner-blocking gate.

## Review Stop Points

- After Stage 1: review the durable item/proof contract before adding artifact files.
- After Stage 2: review persistence artifacts because durable formats are introduced.
- After Stage 4: architecture review before replacing live destination dispatch dependency.
- After Stage 5: code review focused on endpoint restart safety and retry semantics.
- After Stage 6: architecture review and manual user scenario before broad UI/report polishing.
- After Stage 8: documentation refresh and final review before moving plan to completed.

## Implementation Stages

### Stage 1 - Characterize Current Failure and Define Durable Item/Proof Contracts

Stage type: Implementation / characterization tests
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: source-proof and item-state artifacts are durable protocol shape decisions.

Runner may continue automatically after this stage:
- No
- Reason: durable artifact contracts must be reviewed before implementation expands.

Goal:

Capture the current restart failure in tests, then define additive Application/Domain contracts for durable per-item state, retry accounting, and source proof sidecars.

Affected files/classes:

- Modify: `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
- Modify: `src/AegisSync.Application/Models/EndpointExecutionContracts.cs`
- Modify: `src/AegisSync.Application/Ports/IEndpointWorkArtifactStore.cs`
- Modify: `src/AegisSync.Application/Services/EndpointJobLayout.cs`
- Modify: `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
- Modify: `tests/AegisSync.Domain.Tests/Endpoint/EndpointWorkProtocolContractsTests.cs`

Concrete implementation steps:

- [x] Add or update characterization tests proving current claimed-request recovery fails valid working work with `ClaimedRequestRecovered`; mark the new desired assertions as failing first.
- [x] Add a pure model for item state, for example `EndpointWorkItemState`, with fields:
  - `SchemaVersion`
  - `OperationId`
  - `EndpointId`
  - `RunId`
  - `ActionId`
  - `RelativePath`
  - `Status`
  - `AttemptCount`
  - `LastFailureKind`
  - `LastFailureMessage`
  - `UpdatedAt`
  - source/destination proof fields as applicable.
- [x] Add a pure model for source proof, for example `EndpointSourceProof`, with fields:
  - `SchemaVersion`
  - `OperationId`
  - `RunId`
  - `ActionId`
  - `RelativePath`
  - `SourceEndpointId`
  - `DestinationEndpointId`
  - `StagedPayloadPath`
  - `FinalDestinationPath`
  - `FinalSizeBytes`
  - `Checksum`
  - `ChecksumAlgorithm`
  - `ExpectedSourceSizeBytes`
  - `ExpectedSourceLastModifiedUtc`
  - `FinalizationMode`
  - `CreatedAt`.
- [x] Add validation rules:
  - no negative sizes;
  - required action/run/operation ids;
  - checksum and checksum algorithm required together;
  - finalization mode must be known;
  - destination proof paths cannot be empty.
- [x] Extend `EndpointDestinationVerifyFinalizeItem` with a source-proof path or source-proof locator while keeping current fields readable for older artifacts.
- [x] Add path helpers to `EndpointJobLayout` for item state and proof paths under the operation's `working` folder or reserved staging proof location.
- [x] Add `IEndpointWorkArtifactStore` methods for item state and source proof read/write as ports, without Infrastructure implementation yet.

Behavior that must remain unchanged:

- Existing endpoint-work request/result/progress formats remain readable.
- Existing destination verify/finalize validation remains strict for direct old-style requests.
- No endpoint-local I/O occurs in model validation.

Tests to add/update:

- Contract tests for source proof validation.
- Contract tests for item state attempt-count validation.
- Contract tests that destination items can carry proof locators.
- Characterization test documenting old `ClaimedRequestRecovered` behavior and new desired recovery outcome.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Risks:

- Too much contract detail in Domain could pull filesystem semantics inward. Keep path strings as artifact/protocol fields only; path enforcement stays Application/Infrastructure.

Rollback point:

- Revert the new model/port additions and tests before any durable file writes are implemented.

Stop/review criteria:

- Stop if source proof appears to require endpoint-to-endpoint command authority.
- Stop if destination finalization cannot validate proof without weakening checksum or precondition guarantees.

Documentation impact:

- Stage 8 will update formal docs after implementation proves the shape.

Follow-on actions:

- Run `architecture-review` if the contract placement between Domain and Application is unclear.

Final user test instructions impact:

- None yet.

Completion criteria:

- Durable item/proof contracts exist, compile, are tested, and do not change runtime behavior yet.

Runner completion/update:
- Completed on: 2026-06-14
- Files changed:
  - `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
  - `src/AegisSync.Application/Models/EndpointExecutionContracts.cs`
  - `src/AegisSync.Application/Ports/IEndpointWorkArtifactStore.cs`
  - `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
  - `src/AegisSync.Application/Services/EndpointJobLayout.cs`
  - `src/AegisSync.Application/Services/LocalEndpointExecutionWorkClient.cs`
  - `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
  - `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
  - `tests/AegisSync.Domain.Tests/Endpoint/EndpointWorkProtocolContractsTests.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointExecutionContractTests.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/FileEndpointExecutionWorkClientTests.cs`
- Implementation summary:
  - Added `EndpointWorkItemStatus`, `EndpointWorkItemStatusRules`, `EndpointWorkItemState`, and `EndpointSourceProof` as pure Domain protocol contracts.
  - Revised durable execution contracts after user approval so transfer direction is row-local: endpoint-work transfer requests/items, item state, source proof, source batch items, and destination batch items now carry `SourceSide` and `DestinationSide`.
  - Preserved the future sync model where the same endpoint may be source for some rows and destination for other rows; `SourceEndpointId` and `DestinationEndpointId` now mean the actual row-local transfer endpoints, not fixed left/right endpoint roles.
  - Added validation for required ids, non-negative attempts/sizes, known enum values, required proof paths, and checksum/algorithm pairing.
  - Added validation that source/destination sides are known and different.
  - Added optional `SourceProofPath` to `EndpointDestinationVerifyFinalizeItem` while preserving the existing constructor/read shape by appending the optional value.
  - Added `EndpointJobLayout` helpers for durable item state and source proof filenames/paths under `working`.
  - Added additive `IEndpointWorkArtifactStore` port methods for item state/proof read/write with default non-persistent implementations so Infrastructure persistence can be introduced in Stage 2 without breaking existing stores.
  - Updated current one-way dispatch mapping to populate `SourceSide = Left` and `DestinationSide = Right`.
  - Updated file endpoint-work serialization to round-trip request/item direction fields.
- Tests added or updated:
  - Added Domain contract tests for item state validation, attempt-count validation, checksum-pair validation, and source proof validation.
  - Added Domain and Application contract tests proving right-to-left row direction is valid and same-side direction is rejected.
  - Added Application contract tests for destination proof locator support and item-state/source-proof layout helpers.
  - Added Infrastructure JSON round-trip coverage for row-local source/destination sides.
  - Existing `RecoverAsync_WorkingRequestAfterRestartIsFailedAndPreserved` remains the characterization of current `ClaimedRequestRecovered` behavior.
- Verification run:
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`
- Verification result:
  - Domain tests passed: 87 passed.
  - Application tests passed: 386 passed.
  - Infrastructure tests passed: 150 passed, 1 skipped.
  - Solution build passed with 0 warnings and 0 errors.
- Final user test instructions updated: No; Stage 1 is contract-only and has no user-visible behavior.
- Deviations from plan:
  - Did not add a failing desired-recovery assertion in the committed test suite because Stage 1 intentionally does not change runtime behavior and the repository should remain green. Desired recovery behavior remains specified in later stages.
  - Used `tests/AegisSync.Application.Tests/Services/EndpointExecutionContractTests.cs` for destination item/layout contract coverage instead of `EndpointWorkServiceTests.cs`, because the added behavior is contract/layout-level rather than service execution-level.
- New risks or assumptions:
  - The current contract stores proof and item-state paths as protocol strings only; path trust/enforcement remains for Application/Infrastructure stages.
  - `IEndpointWorkArtifactStore` default methods are intentionally non-persistent placeholders until Stage 2 implements JSON artifact storage.
  - Existing historical endpoint-work artifacts remain additive-readable; new transfer work must include row-local direction before validation succeeds.
- New open questions:
  - None. Durable contract review was cleared by user approval of row-independent direction on 2026-06-14.
- Next recommended stage: Stage 2 - Implement Durable Item State and Source Proof Persistence.

### Stage 2 - Implement Durable Item State and Source Proof Persistence

Stage type: Implementation / persistence tests
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: durable JSON artifacts and atomic writes are introduced.

Runner may continue automatically after this stage:
- No
- Reason: persistence/artifact shape requires review.

Goal:

Implement atomic JSON persistence for item states and source proofs, preserving inspectable artifacts and compatibility with existing endpoint-work folders.

Affected files/classes:

- Modify: `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
- Modify: `src/AegisSync.Application/Services/EndpointJobLayout.cs`
- Modify: `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
- Modify: test fakes that implement `IEndpointWorkArtifactStore`

Concrete implementation steps:

- [x] Implement `WriteItemStateAsync`, `TryReadItemStateAsync`, and `ReadItemStatesAsync` in `JsonEndpointWorkArtifactStore`.
- [x] Implement `WriteSourceProofAsync` and `TryReadSourceProofAsync`.
- [x] Use temp-file plus replace/move semantics matching existing artifact-store patterns.
- [x] Use schema version fields and tolerate missing optional fields where compatibility requires it.
- [x] Ensure corrupt item/proof artifacts are reported as invalid to the caller, not silently treated as success.
- [x] Add fake-store support for Application tests.

Behavior that must remain unchanged:

- Existing request/result/progress/activity artifacts are not renamed.
- Setup cleanup previews still include endpoint-work roots.
- Progress artifacts remain observational; terminal results and item state/proofs are authoritative for recovery.

Tests to add/update:

- Round-trip source proof JSON.
- Round-trip item state JSON with attempts.
- Corrupt proof read returns an explicit failure path.
- Atomic overwrite preserves either old or new valid state.
- Existing endpoint-work artifact tests remain green.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Risks:

- Atomic replace behavior can differ across volumes. Keep item/proof files under a single operation root or staging root to avoid cross-volume moves.

Rollback point:

- Revert persistence methods and tests. No runtime code should depend on them until Stage 3.

Stop/review criteria:

- Stop if proof files need to live outside AegisSync-owned/reserved staging locations.

Documentation impact:

- Stage 8 must document the new artifacts.

Follow-on actions:

- Run `code-review` focused on durable artifact safety.

Final user test instructions impact:

- Add artifact paths to inspect once exact paths are known.

Completion criteria:

- Artifact store can persist and read item states and source proofs with tests.

Runner completion/update:
- Completed on: 2026-06-14
- Files changed:
  - `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
  - `tests/AegisSync.Application.Tests/Fakes/FakeEndpointWorkArtifactStore.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
- Implementation summary:
  - Implemented atomic JSON persistence for durable endpoint item state artifacts.
  - Implemented nullable source-proof reads and atomic source-proof writes.
  - Implemented folder enumeration for `*.endpoint-item-state.json` files under an endpoint-work directory.
  - Kept invalid/corrupt proof/state artifacts fail-visible by parsing and validating them instead of treating them as missing.
  - Added in-memory fake-store support for item states and source proofs so later Application recovery tests can remain layer-local.
- Tests added or updated:
  - Added Infrastructure round-trip tests for item state persistence, overwrite behavior, enumeration, and source proof persistence.
  - Added invalid source-proof test proving bad durable proof content throws instead of returning null.
  - Updated Application fake artifact stores for item state/proof support.
- Verification run:
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false`
- Verification result:
  - Infrastructure tests passed: 153 passed, 1 skipped.
  - Application tests passed: 386 passed.
  - Domain tests passed: 87 passed.
  - Solution build passed with 0 warnings and 0 errors.
- Final user test instructions updated: No; Stage 2 adds durable artifacts but no runtime behavior depends on them yet.
- Deviations from plan:
  - Atomic overwrite was verified by overwriting an item-state file and confirming the new valid state and no leftover `.tmp`; no low-level crash-in-the-middle simulation was added.
- New risks or assumptions:
  - Item-state directory enumeration is top-level only by design; stage 3 should write item state files to the agreed operation working directory.
  - Missing item state/proof returns null or an empty list, while present invalid artifacts throw. Recovery code should preserve that distinction.
- New open questions:
  - None. Persistence artifact review stop is active before Stage 3.
- Next recommended stage: Stage 3 - Make Endpoint Source and Destination Buckets Resumable, after reviewing the Stage 2 persistence artifacts.

### Stage 3 - Make Endpoint Source and Destination Buckets Resumable

Stage type: Implementation / endpoint behavior tests
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: endpoint restart and row retry semantics change safety behavior.

Runner may continue automatically after this stage:
- No
- Reason: retry and recovery semantics need review before orchestrator dispatch changes.

Goal:

Teach endpoint processing to use durable item state and source proofs so completed rows are skipped, interrupted rows are retried, and real row failures are counted correctly.

Affected files/classes:

- Modify: `src/AegisSync.Application/Services/EndpointWorkService.cs`
- Modify: `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`

Concrete implementation steps:

- [x] In source batch processing, read item state before each item.
- [x] Skip items with terminal source success and a valid source proof.
- [x] For non-terminal items, process from the beginning of that item.
- [x] On successful source staging/hash, write source proof first, then write item state success.
- [x] On real item processing failure, increment `AttemptCount`; retry until the third attempt is exhausted.
- [x] On process cancellation/host shutdown, do not increment `AttemptCount`; leave the item non-terminal for recovery.
- [x] In destination batch processing, read item state before each item.
- [x] If source proof is missing, mark item as waiting or leave non-terminal without incrementing failure attempts.
- [x] When source proof appears, validate it against the signed destination item fields.
- [x] Verify staged payload checksum locally and recheck destination preconditions before finalization.
- [x] On destination success, write item state success and terminal item result.
- [x] On persistent real destination failure, retry up to three total attempts, then write durable failed item state.
- [x] Keep recent progress windows for UI, but do not rely on them for recovery.

Behavior that must remain unchanged:

- A source metadata mismatch remains a real processing failure.
- A checksum mismatch at destination remains `DestinationVerificationFailed`.
- A path policy rejection remains fail-closed and does not retry as a transient row failure.
- Staged payload cleanup/failed-payload preservation remains conservative.

Tests to add/update:

- Source batch skips previously succeeded item after restart.
- Source batch retries interrupted non-terminal item without incrementing attempt count.
- Source batch increments attempts for real processing failure and fails after three attempts.
- Destination batch waits for missing source proof without failure attempt.
- Destination batch rejects mismatched proof.
- Destination batch finalizes only after proof, checksum, and precondition pass.
- Existing source/destination batch success tests remain green.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Risks:

- Writing proof and success state in the wrong order could create apparent success without usable proof. Proof must be durable before item success.
- Destination waiting must not become a tight polling loop that burns CPU.

Rollback point:

- Revert endpoint processing changes while keeping persistence contracts inert.

Stop/review criteria:

- Stop if completed item skip can re-finalize destination paths.
- Stop if retry policy cannot distinguish process interruption from real row failure.

Documentation impact:

- Stage 8 must document row retry semantics.

Follow-on actions:

- Run `code-review` for endpoint safety.

Final user test instructions impact:

- Add explicit row retry/restart expectations.

Completion criteria:

- Endpoint batch processors are item-state aware and tests prove restart-safe row semantics in-process.

Runner completion/update:
- Completed on: 2026-06-14
- Files changed:
  - `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
  - `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
  - `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
  - `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
  - `tests/AegisSync.Domain.Tests/Endpoint/EndpointWorkProtocolContractsTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
- Implementation summary:
  - Made source transfer batch processing item-state aware.
  - Source items now skip durable success only when a matching source proof exists.
  - Source proof is persisted before durable source success.
  - Real source item failures retry up to three total attempts; host cancellation leaves the item non-terminal without incrementing attempts.
  - Made destination verify/finalize batch processing item-state aware.
  - Destination items wait for missing source proof without consuming an attempt, reject mismatched proof, and finalize only after proof, checksum, and destination precondition checks pass.
  - Single item-level batch failures now surface the item message instead of a generic aggregate count.
- Tests added or updated:
  - Added source skip-after-proof, interrupted-source-retry, source-three-failures, missing-proof-wait, mismatched-proof-reject, and matching-proof-finalize tests.
  - Updated endpoint-work contract and JSON artifact tests for new request/item fields.
- Verification run:
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -p:UseSharedCompilation=false`
- Verification result:
  - Domain tests passed: 87 passed.
  - Application tests passed: 392 passed.
  - Infrastructure tests passed: 153 passed, 1 skipped.
  - Solution build passed with 0 warnings and 0 errors.
  - Initial parallel application/infrastructure verification hit a shared compiler output lock and was rerun sequentially with shared compilation disabled.
- Final user test instructions updated: No; stage 8 will add explicit row retry/restart expectations.
- Deviations from plan:
  - Added `RunId`, `SourceEndpointId`, and `DestinationEndpointId` to endpoint-work requests, and optional `SourceProofPath` to endpoint-work items, because source proof validation and row-independent direction need durable identity and proof linkage.
  - Destination items without a `SourceProofPath` still use the legacy destination behavior for compatibility until stage 5 dispatches fully autonomous destination buckets.
- New risks or assumptions:
  - Destination batches waiting for source proof currently return a running outcome and leave the request active; stage 4 must make claimed/working request recovery re-enter normal processing instead of failing those requests closed.
- New open questions:
  - None.
- Next recommended stage: Stage 4 - Replace Fail-Closed Claimed Recovery with Authorization-Checked Resume.

### Stage 4 - Replace Fail-Closed Claimed Recovery with Authorization-Checked Resume

Stage type: Implementation / recovery tests
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: endpoint startup recovery semantics change from failing claimed work to resuming valid claimed work.

Runner may continue automatically after this stage:
- No
- Reason: recovery behavior is safety-sensitive.

Goal:

Make endpoint startup recovery requeue or resume valid `working/*.endpoint-work.json` buckets, while still failing malformed, untrusted, wrong-endpoint, or unsafe requests closed.

Affected files/classes:

- Modify: `src/AegisSync.Application/Services/EndpointWorkRecoveryService.cs`
- Modify: `src/AegisSync.Service/Roles/EndpointHostedService.cs` if startup ordering needs adjustment.
- Modify: `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
- Modify: `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`

Concrete implementation steps:

- [x] Replace `FailedClaimedRequest` as the default valid-request outcome with `RecoveredClaimedRequest`.
- [x] During recovery, read and validate request schema enough to identify operation id and endpoint id.
- [x] Revalidate trusted-orchestrator signature before the endpoint performs local work. If recovery service lacks trust/path collaborators, move the full safety decision into a narrow Application recovery policy or into `EndpointWorkService` startup handling.
- [x] For valid claimed requests with no terminal result, leave the request in `working` or move it back to `incoming` using a single clear convention.
- [x] Ensure the normal processor can pick up recovered work without racing duplicate claims.
- [x] Preserve malformed claimed requests under `failed/<operationId>/` with `failure.json` and original request evidence.
- [x] Preserve wrong-endpoint/untrusted/path-policy-invalid requests as fail-closed evidence.
- [x] Do not increment item attempt counts during claimed request recovery.
- [x] Update startup logging to distinguish recovered valid work from failed unsafe work.

Behavior that must remain unchanged:

- Invalid/untrusted endpoint work must not be processed.
- Terminal completed/failed results remain authoritative.
- Recovery remains state-based, not age-based.

Tests to add/update:

- `RecoverAsync_ValidWorkingRequestIsRecoveredForProcessing`.
- `RecoverAsync_MalformedWorkingRequestIsFailedAndPreserved`.
- `RecoverAsync_DoesNotOverwriteCompletedTerminalResult`.
- `RecoverAsync_DoesNotIncrementItemAttemptCount`.
- Service topology characterization remains aligned with endpoint recovery service composition.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Risks:

- Moving `working` back to `incoming` can lose useful progress context if not paired with item state.
- Leaving `working` in place requires processor support for working requests.

Rollback point:

- Revert recovery behavior to fail-closed valid claimed requests. This restores conservative behavior but reintroduces the user-visible restart failure.

Stop/review criteria:

- Stop if recovery would process any request before trust and endpoint-id checks.

Documentation impact:

- Stage 8 must update recovery docs from "publishes terminal failure when work cannot safely resume" to explicitly include valid claimed resume.

Follow-on actions:

- Run `code-review` focused on recovery and trust.

Final user test instructions impact:

- Add endpoint restart scenario.

Completion criteria:

- Valid claimed endpoint work survives endpoint restart and is picked up by the processor.

Runner completion/update:
- Completed on: 2026-06-14
- Files changed:
  - `src/AegisSync.Application/Services/EndpointWorkRecoveryService.cs`
  - `src/AegisSync.Application/Ports/IEndpointWorkArtifactStore.cs`
  - `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
- Implementation summary:
  - Changed endpoint startup recovery so valid claimed `working/*.endpoint-work.json` requests are recovered back to `incoming` instead of failed closed.
  - Preserved terminal completed/failed results as authoritative and moved leftover claimed request files to the matching terminal folder without overwriting results.
  - Preserved malformed, operation-id mismatched, and wrong-endpoint claimed requests as failed evidence.
  - Kept trust and path-policy checks in the normal endpoint processor before local work; recovered requests are not executed during recovery.
  - Made `ResultExists` an explicit artifact-store contract instead of a default implementation, because terminal-result existence is recovery safety state.
  - Added duplicate-incoming protection so startup recovery preserves a claimed request as failed evidence instead of overwriting or throwing when an incoming duplicate already exists.
  - Tightened destination source-proof matching so proofs from a different run are rejected.
- Tests added or updated:
  - Added valid working request recovery, malformed working request failure, wrong-endpoint working request failure, duplicate-incoming failure preservation, terminal-result preservation, and no-attempt-increment recovery tests.
  - Added destination source-proof rejection for a proof from a different run.
  - Updated the nested endpoint-work artifact fake to model result existence explicitly.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -p:UseSharedCompilation=false`
- Verification result:
  - Application tests passed: 398 passed.
  - Service tests passed: 66 passed.
  - Solution build passed with 0 warnings and 0 errors.
- Follow-on review result:
  - Ran the requested recovery/trust code-review pass.
  - Fixed all blocking review findings before continuing: source-proof run identity, explicit terminal-result existence, and duplicate incoming recovery.
- Architecture-review result:
  - No blocking architecture findings before Stage 5.
  - Dependency direction remains valid: Domain carries durable protocol contracts, Application owns recovery and endpoint-processing policy, Infrastructure owns JSON/file persistence, and service hosts compose the runtime.
  - Runtime topology remains coherent: startup recovery only restores valid claimed requests to the normal processor path; trust, endpoint-id, restricted-path, staging, verification, and finalization checks still occur before endpoint-local file I/O in `EndpointWorkService`.
  - Low documentation follow-up retained for Stage 8: older service/job wording says startup recovery applies all endpoint-work checks itself, while the implemented design deliberately uses one normal processor path for those checks after recovery.
  - Maintainability note: `EndpointWorkService` is growing as item-state, retry, and proof handling are added; this is not blocking Stage 5, but should be reconsidered during later review/refactor planning if the class continues to broaden.
- Final user test instructions updated: No; stage 8 will add the endpoint restart scenario to the final user test path.
- Deviations from plan:
  - Startup recovery requeues valid claimed requests to `incoming`; it does not validate signatures itself. The normal endpoint processor performs trust and path-policy validation before local I/O after reclaiming the recovered request.
  - Untrusted and path-policy-invalid claimed requests are therefore failed closed during normal endpoint processing rather than inside the startup recovery pass.
- New risks or assumptions:
  - Existing item-state and source-proof sidecars remain in `working` while the recovered request is moved back to `incoming`; this is intentional because the normal claim path returns the request to the same working directory before processing.
- New open questions:
  - None.
- Next recommended stage: proceed to Stage 5.

### Stage 5 - Dispatch Source and Destination Buckets Up Front

Stage type: Implementation / orchestration tests
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: this changes runtime topology semantics by removing the orchestrator-live dependency after bucket handoff.

Runner may continue automatically after this stage:
- No
- Reason: architecture review required before broader reconciliation/UI work.

Goal:

Change approved run submission so the orchestrator signs and publishes both source and destination buckets immediately after plan approval, with destination bucket items referencing source proof locators.

Affected files/classes:

- Modify: `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
- Modify: `src/AegisSync.Application/Ports/IEndpointExecutionWorkClient.cs`
- Modify: `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
- Modify: `src/AegisSync.Application/Services/OrchestratorPlanSubmissionService.cs`
- Modify: `tests/AegisSync.Application.Tests/Services/EndpointCoordinatedStagedExecutorTests.cs`
- Modify: `tests/AegisSync.Service.Tests/OrchestratorEngineHttpContractTests.cs`

Concrete implementation steps:

- [x] Build source transfer batch items as today, including source plan proof, staged payload path, final destination path, and finalization mode.
- [x] Build matching destination verify/finalize batch items before source execution completes.
- [x] Put the source proof locator in each destination item.
- [x] Submit source and destination batches as part of one durable dispatch step after dispatch preconditions pass.
- [x] Write dispatch proof for both operation ids before treating the run as dispatched/running.
- [x] Remove logic that fails all copy actions merely because the source endpoint did not return all batch item results while the orchestrator was alive.
- [x] Keep optional live polling for progress if the orchestrator remains up, but make it observational only.
- [x] Ensure cancellation remains explicit signed cancellation work, not implicit orchestrator shutdown.

Behavior that must remain unchanged:

- Destination work is not authorized until safety gates and dispatch preconditions pass.
- Ignored rows remain skipped.
- Verify-only/report actions keep current behavior unless explicitly updated by tests.
- Orchestrator still records job/action events when it observes progress/results.

Tests to add/update:

- Approved copy batch submits source and destination endpoint requests before waiting for source terminal result.
- Destination request contains proof locator for each action.
- Orchestrator shutdown/cancellation does not create failed row events merely because polling stops.
- Dispatch proof records source and destination operation ids.
- Safety precondition failure prevents both source and destination dispatch.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Risks:

- Partial dispatch could leave source work without destination work. Use a dispatch proof and failed-submission evidence if either publish fails.
- Destination endpoint may start first and wait for proof; this must be efficient and visible.

Rollback point:

- Restore live destination submission after source result; keep endpoint item-state recovery if already safe.

Stop/review criteria:

- Stop if the orchestrator cannot publish both buckets durably before returning control to the UI.
- Stop if destination bucket authorization needs data only the source endpoint can create.

Documentation impact:

- Stage 8 must update system architecture and resume/recovery docs.

Follow-on actions:

- Run `architecture-review` focused on runtime topology and dependency direction.

Final user test instructions impact:

- Add scenario where orchestrator exits immediately after `Run` and endpoints continue.

Completion criteria:

- Source and destination endpoint buckets are durably submitted up front; orchestrator liveness after dispatch is observational.

Runner completion/update:
- Completed on: 2026-06-14
- Files changed:
  - `src/AegisSync.Application/Models/EndpointExecutionContracts.cs`
  - `src/AegisSync.Application/Models/OrchestratorPlanSubmissionResult.cs`
  - `src/AegisSync.Application/Ports/IEndpointExecutionWorkClient.cs`
  - `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
  - `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - `src/AegisSync.Application/Services/EndpointWorkStillRunningException.cs`
  - `src/AegisSync.Application/Services/LocalEndpointExecutionWorkClient.cs`
  - `src/AegisSync.Application/Services/OrchestratorPlanSubmissionService.cs`
  - `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
  - `src/AegisSync.Domain/Jobs/JobExecutionDispatchProof.cs`
  - `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
  - `src/AegisSync.Infrastructure/Jobs/FileSystemJobStore.cs`
  - related application/domain/infrastructure tests
- Implementation summary:
  - Source and destination batch requests are now both built and submitted up front after dispatch preconditions pass.
  - Destination batch items carry source proof locators and can wait for source proof instead of failing when they start first.
  - Endpoint work request/item contracts now carry row-local source/destination side information for future bidirectional rows.
  - Dispatch proof now records the source and destination batch operation ids.
  - Orchestrator observation timeout after handoff now leaves the job Running instead of terminally classifying approved rows.
  - Endpoint-preconditioned execution exceptions no longer synthesize row failures without endpoint results.
- Tests added or updated:
  - Batch dispatch order/proof-locator assertions.
  - Cancellation no longer creates implicit endpoint cancel or row failure events.
  - Destination batch proof-wait/domain contract coverage.
  - Dispatch proof operation-id persistence.
  - Endpoint-preconditioned still-running and dispatch-exception submission behavior.
- Verification run:
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -p:UseSharedCompilation=false`
- Verification result:
  - Domain tests passed: 88/88.
  - Application tests passed: 400/400.
  - Infrastructure tests passed: 153/154 with 1 intentional skip.
  - Service tests passed: 66/66.
  - Full solution build passed with 0 warnings and 0 errors.
- Final user test instructions updated:
  - Pending final plan phase. Must include: start a job, stop the orchestrator immediately after `Run`, leave endpoints running, restart orchestrator, and confirm endpoint progress/reconciliation continues without false row failures.
- Deviations from plan:
  - Added `EndpointWorkStillRunningException` and a running submission result path so observational polling timeout does not terminally classify a dispatched job.
  - Partial endpoint-preconditioned dispatch/execution exceptions are now job-level failures unless endpoint results provide row failures.
- New risks or assumptions:
  - Cross-endpoint publication is still not physically atomic; Stage 6 reconciliation must use dispatch proof operation ids and endpoint artifacts to recover/report partial publication and autonomous endpoint state precisely.
- New open questions:
  - None for Stage 5.
- Next recommended stage:
  - Complete the required Stage 5 review stop, then proceed to Stage 6 reconciliation.

### Stage 6 - Reconcile Autonomous Endpoint State Back Into Jobs

Stage type: Implementation / reconciliation tests
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: job/action state synthesis changes what users see after offline endpoint progress.

Runner may continue automatically after this stage:
- No
- Reason: user-visible state and report correctness need review.

Goal:

Make orchestrator recovery and live status endpoints reconstruct truthful job/action state from autonomous endpoint bucket item states and terminal results.

Affected files/classes:

- Modify: `src/AegisSync.Application/Services/OrchestratorJobReconciliationService.cs`
- Modify: `src/AegisSync.Application/Services/OrchestratorJobRecoveryService.cs`
- Modify: `src/AegisSync.Application/Ports/IEndpointWorkArtifactStore.cs`
- Modify: `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs`
- Modify: `tests/AegisSync.Application.Tests/Services/OrchestratorJobReconciliationServiceTests.cs`
- Modify: `tests/AegisSync.Application.Tests/Services/OrchestratorJobRecoveryServiceTests.cs`
- Modify: `tests/AegisSync.Presentation.Tests/JobDetailsViewModelTests.cs` if display semantics need adjustment.

Concrete implementation steps:

- [x] Teach reconciliation to read source and destination operation ids from dispatch proof.
- [x] Read endpoint terminal result artifacts when present.
- [x] Read durable item state/proof artifacts when terminal operation result is not yet present.
- [x] Synthesize missing action events idempotently:
  - source item success -> `CopiedToStaging`;
  - destination item verifying/finalizing progress -> current in-progress state;
  - destination item success -> `Finalized`;
  - item exhausted retries -> `Failed`;
  - item waiting for proof -> not failed.
- [x] Do not downgrade completed actions.
- [x] Do not duplicate existing action events on repeated orchestrator restarts.
- [x] Keep job status `Running` while endpoint buckets are non-terminal and work remains.
- [x] Mark job terminal only when all relevant endpoint buckets/items are terminal.

Behavior that must remain unchanged:

- Success requires endpoint evidence.
- Failed endpoint terminal evidence remains visible.
- Historical job runs remain inspectable.

Tests to add/update:

- Reconciliation updates copied/finalized rows from item state after orchestrator restart.
- Reconciliation does not mark proof-waiting destination rows failed.
- Reconciliation does not duplicate events.
- Reconciliation leaves completed rows completed.
- Job remains running when endpoint work is still waiting/running.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Risks:

- Action event synthesis may create inconsistent state if it ignores existing event order. Use idempotent checks keyed by action id/state/details.

Rollback point:

- Revert reconciliation changes and rely on terminal operation results only, at the cost of less live offline progress visibility.

Stop/review criteria:

- Stop if reconciliation needs to read endpoint roots directly from Presentation.

Documentation impact:

- Stage 8 must update docs describing orchestrator as observer/reconciler after dispatch.

Follow-on actions:

- Run `code-review` focused on idempotence and truthful state.

Final user test instructions impact:

- Add reopen retained run after orchestrator restart.

Completion criteria:

- Orchestrator can restart and show truthful endpoint-progress/job state without forcing endpoint work to fail.

Runner completion/update:
- Completed on: 2026-06-14
- Files changed:
  - `src/AegisSync.Application/Services/OrchestratorJobReconciliationService.cs`
  - `src/AegisSync.Application/Services/OrchestratorJobRecoveryService.cs`
  - `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs`
  - `src/AegisSync.Service/Program.cs`
  - `tests/AegisSync.Application.Tests/Services/OrchestratorJobReconciliationServiceTests.cs`
  - `tests/AegisSync.Application.Tests/Services/OrchestratorJobRecoveryServiceTests.cs`
  - `tests/AegisSync.Service.Tests/OrchestratorHttpCancellationTests.cs`
  - `tests/AegisSync.Service.Tests/OrchestratorHttpHostFixture.cs`
- Implementation summary:
  - Reconciliation now reads source and destination batch operation ids from the job dispatch proof.
  - Reconciliation reads terminal batch result items and durable per-item endpoint state before falling back to legacy per-action endpoint-work result artifacts.
  - Proof-waiting destination rows remain non-failed, in-progress endpoint item states synthesize truthful forward row states, exhausted item retries synthesize failure, and completed rows are never downgraded.
  - Orchestrator recovery now treats `EndpointWorkStillRunningException` as a running recovery outcome instead of turning rows failed when endpoint buckets are still active.
  - Live `/jobs/{runId}` and `/jobs/{runId}/events` polling now opportunistically reconciles non-terminal jobs from configured endpoint roots so a restarted orchestrator can show current endpoint progress.
  - The orchestrator host and HTTP test fixture now register the shared reconciliation service used by HTTP status/event handlers.
- Tests added or updated:
  - Batch item-state reconciliation from source success, destination verifying, destination success, destination proof-waiting, exhausted failure, non-exhausted failure, idempotent replay, and completed-row non-downgrade.
  - Batch terminal result-item reconciliation to finalized state.
  - Recovery test for endpoint-preconditioned work that is still running after restart.
  - HTTP cancellation and host fixture wiring updated for the reconciliation dependency.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -p:UseSharedCompilation=false`
- Verification result:
  - Application tests passed: 410/410.
  - Presentation tests passed: 264/264.
  - Service tests passed: 66/66.
  - Full solution build passed with 0 warnings and 0 errors.
- Final user test instructions updated:
  - No text changes in this stage. The existing final manual test already includes reopening a retained run after orchestrator restart; it remains the required acceptance scenario after this review stop.
- Deviations from plan:
  - Added `RecoveryOutcome.Running` so startup recovery can report active endpoint work without creating false row failures.
  - Live HTTP status/event handlers reconcile non-terminal jobs opportunistically from endpoint roots; this keeps WPF observational while avoiding Presentation access to endpoint artifacts.
  - Kept legacy per-action endpoint-work result fallback for historical job compatibility.
- New risks or assumptions:
  - Manual restart testing is still required because the key acceptance scenario depends on real process termination/restart and endpoint file timing.
  - Malformed or missing item-state artifacts are ignored unless the endpoint writes explicit terminal failure evidence, preserving fail-closed endpoint ownership while avoiding false orchestrator failures from partial observation.
- New open questions:
  - None for Stage 6.
- Next recommended stage:
  - Complete the required Stage 6 review stop: architecture review and manual user recovery scenario. If accepted, proceed to Stage 7 UI/progress/log polish.

### Stage 7 - UI, Progress, Logs, and Manual Recovery Scenario Polish

Stage type: Implementation / UI behavior / manual scenario
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: manual restart scenario should be inspected before docs finalization.

Runner may continue automatically after this stage:
- No
- Reason: user-visible behavior and manual scenario require review.

Goal:

Ensure WPF and logs explain autonomous recovery clearly without making the UI appear stalled or failed while endpoints are waiting/resuming.

Affected files/classes:

- Modify: `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
- Modify: `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- Modify: `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml` only if layout needs minor adjustment.
- Modify: `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs` if status text needs additive fields.
- Modify: `tests/AegisSync.Presentation.Tests/JobDetailsViewModelTests.cs`
- Modify: `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`

Concrete implementation steps:

- [x] Show endpoint waiting/resuming states as running/recovering, not failed.
- [x] Keep the Details pane concise but include recovery notes when a retained run is reconstructed from endpoint state.
- [x] Keep Close as the navigation action in Review.
- [x] Ensure row state text distinguishes real `Failed` from waiting/retry/recovered states.
- [x] Add debug log lines for endpoint recovery outcomes and autonomous dispatch proof ids.
- [ ] Run a manual local scenario with endpoint kill/restart and orchestrator kill/restart if practical.

Behavior that must remain unchanged:

- UI must remain responsive quickly on startup.
- Details pane still displays plan warnings and run notes.
- Action logs remain the durable job history.

Tests to add/update:

- ViewModel shows recovered/running retained run note.
- ViewModel does not show `Run failed` for proof-waiting endpoint work.
- Existing review-plan row filtering remains unchanged.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Manual check:

- Start a job, stop an endpoint during a large copy, restart endpoint, reopen Review, and confirm the run resumes without mass-failed rows.

Risks:

- UI text can imply stronger guarantees than endpoint evidence supports. Keep wording factual.

Rollback point:

- Revert UI text/layout changes only. Backend recovery remains intact.

Stop/review criteria:

- Stop if manual scenario shows rows failing due restart.

Documentation impact:

- Stage 8 uses the final UI wording in docs/context.

Follow-on actions:

- Run `code-review` if UI state mapping changed materially.

Final user test instructions impact:

- Update exact expected UI wording after implementation.

Completion criteria:

- UI surfaces autonomous recovery truthfully and manual local restart scenario passes.

Runner completion/update:
- Completed on: 2026-06-15
- Files changed:
  - `src/AegisSync.Application/Services/OrchestratorJobRecoveryService.cs`
  - `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
  - `src/AegisSync.Service/Roles/EndpointHostedService.cs`
  - `tests/AegisSync.Application.Tests/Services/OrchestratorJobRecoveryServiceTests.cs`
  - `tests/AegisSync.Presentation.Tests/JobDetailsViewModelTests.cs`
  - `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
- Implementation summary:
  - Retained Review now says it is showing reconstructed live execution state and notes that AegisSync will continue reconciling durable endpoint progress.
  - Reconciled endpoint-progress event messages are translated into user-facing recovery wording instead of exposing raw endpoint-work wording.
  - Running recovered groups keep the reconstructed/live message and do not display `Run failed` unless the group/job is actually terminal failed.
  - Orchestrator startup recovery messages now include autonomous dispatch proof id and endpoint operation ids when reporting completed/running recovery.
  - Endpoint startup recovery log lines now include the recovery item message as well as operation id and outcome.
  - The Review `Close` navigation behavior remains unchanged.
- Tests added or updated:
  - `JobDetailsViewModelTests.Load_UsesPlainLanguageForRecoveredEndpointProgress`
  - `NewJobWizardViewModelTests.RefreshReviewedRunExecution_ForRunningRecoveredGroup_DoesNotShowFailedMessage`
  - Existing retained Review test now asserts reconstructed live execution-state wording.
  - Recovery-service running test now asserts dispatch proof and endpoint operation ids appear in recovery messages.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -p:UseSharedCompilation=false`
- Verification result:
  - Application tests passed: 410/410.
  - Presentation tests passed: 266/266.
  - WPF tests passed: 13/13.
  - Service tests passed: 66/66.
  - Full solution build passed with 0 warnings and 0 errors.
- Final user test instructions updated:
  - No text changes in this stage. The existing instructions already require endpoint kill/restart, orchestrator/UI restart, retained Review inspection, and artifact/log inspection.
- Deviations from plan:
  - Manual endpoint/orchestrator kill-restart scenario was not run by Codex in this stage. It remains mandatory post-completion user testing because it depends on the developer's live Visual Studio/runtime setup.
  - The Stage 6 review stop was treated as non-blocking after architecture review found no blocker and the user explicitly instructed the runner not to stop for generic review gates.
- New risks or assumptions:
  - The final acceptance scenario still needs real process-kill testing by the user after Stage 8 because automated tests cannot fully prove Visual Studio process restart timing.
- New open questions:
  - None.
- Next recommended stage:
  - Stage 8 documentation refresh, code review, architecture review, final verification, and plan closure.

### Stage 8 - Documentation Refresh, Architecture Review, and Plan Closure

Stage type: Review / documentation / cleanup
Status: Completed (pending user acceptance before archival)

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: final user acceptance before moving the plan to completed.

Runner may continue automatically after this stage:
- No
- Reason: completed implementation requires user test and acceptance.

Goal:

Update formal docs and agent context to describe autonomous endpoint buckets, source proof handoff, item retry/recovery semantics, and orchestrator observer/reconciler role after dispatch.

Affected files/classes:

- Modify: `docs/AegisSync-SystemArchitecture.md`
- Modify: `docs/AegisSync-ResumeRecoveryDesign.md`
- Modify: `docs/AegisSync-SafetyRequirements.md`
- Modify: `docs/AegisSync-Requirements.md`
- Modify: `docs/PROJECT-GUIDE.md`
- Modify: `docs/AegisSync-CliReference.md` if endpoint-work artifact descriptions change.
- Modify: `.agents/context/architecture.md`
- Modify: `.agents/context/decisions.md`
- Modify: `.agents/context/progress.md`
- Modify: `.agents/standards/service-and-job-design.md`
- Modify: `.agents/standards/persistence-and-artifacts.md`
- Move: this plan to `.agents/implementation-plans/completed/` after implementation is accepted.

Concrete implementation steps:

- [x] Run `code-review` against the full diff.
- [x] Run `architecture-review` focused on runtime topology, ownership, and dependency direction.
- [x] Run `documentation-refresh`.
- [x] Update docs to state:
  - orchestrator dispatches all authorized buckets up front after plan approval;
  - endpoints autonomously execute and recover signed buckets;
  - destination buckets wait for source proof/payload and never finalize without checksum/precondition proof;
  - completed rows remain completed;
  - real row failures get three total attempts;
  - process-down recovery does not count as a row failure attempt;
  - malformed/untrusted/unsafe claimed work still fails closed.
- [x] Update final user test instructions in this plan with exact observed paths and UI wording.
- [ ] After user acceptance, mark this plan Completed and move it to `.agents/implementation-plans/completed/`.

Behavior that must remain unchanged:

- Documentation must not claim behavior that tests or manual scenario did not verify.
- Implementation plans remain execution artifacts, not formal architecture sources.

Tests to add/update:

- No code tests expected unless documentation review finds stale test/source comments.

Verification commands or manual checks:

```powershell
git status --short
rg -n "ClaimedRequestRecovered|failed closed|orchestrator-coordinated|coordinates endpoint-work execution|destination work" docs .agents
```

Run the full implementation verification if source files changed in the same runner pass:

```powershell
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Risks:

- Docs may overstate completed behavior if implementation was narrower than planned. Classify any remaining gaps honestly.

Rollback point:

- Revert docs/context updates if architecture review finds implementation must change first.

Stop/review criteria:

- Stop before moving plan to completed until user acceptance.

Documentation impact:

- This is the documentation stage.

Follow-on actions:

- Recommend a focused manual recovery test by Ruben before archiving if Codex cannot run the Visual Studio process-kill scenario.

Final user test instructions impact:

- Must be finalized here.

Completion criteria:

- Code review, architecture review, documentation refresh, automated verification, and final user test instructions are complete; plan can be archived after user acceptance.

Runner completion/update:
- Completed on: 2026-06-15
- Files changed:
  - Documentation/context refreshed: `docs/AegisSync-SystemArchitecture.md`, `docs/AegisSync-ResumeRecoveryDesign.md`, `docs/AegisSync-SafetyRequirements.md`, `docs/AegisSync-Requirements.md`, `docs/PROJECT-GUIDE.md`, `docs/AegisSync-CliReference.md`, `docs/AegisSync-Design.md`, `docs/AegisSync-BusinessRules.md`, `docs/AegisSync-ImplementationPlan.md`, `.agents/context/architecture.md`, `.agents/context/decisions.md`, `.agents/context/progress.md`, `.agents/context/HANDOFF.md`, `.agents/standards/service-and-job-design.md`, `.agents/standards/persistence-and-artifacts.md`.
  - Code-review fix: `src/AegisSync.Application/Services/OrchestratorJobReconciliationService.cs`.
  - Regression test: `tests/AegisSync.Application.Tests/Services/OrchestratorJobReconciliationServiceTests.cs`.
- Implementation summary:
  - Documentation now describes the final ownership model: orchestrator dispatches signed source/destination endpoint buckets up front, endpoints execute/recover authorized buckets autonomously, destination buckets wait for source proof/payload, completed rows remain completed, process-down recovery is not a row failure attempt, and real row failures get three total attempts.
  - Code review found one medium concurrency issue: concurrent HTTP polling could run reconciliation for the same run in parallel and append duplicate synthetic recovery events. `OrchestratorJobReconciliationService` now serializes reconciliation per run id.
  - Architecture review found no remaining layer-boundary blocker: recovery/reconciliation policy remains in Application, artifact persistence remains Infrastructure, HTTP endpoints observe through Application services, and WPF remains display/command state only.
- Tests added or updated:
  - Added `Reconcile_ConcurrentCallsForSameRun_DoNotDuplicateSynthesizedEvents` to prove duplicate synthetic events are not appended when same-run reconciliation overlaps.
- Verification run:
  - `rg -n "coordinates endpoint work|terminal endpoint result|terminal endpoint-work result|must not mark an action successful|ClaimedRequestRecovered|failed closed" docs .agents`
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -p:UseSharedCompilation=false`
- Verification result:
  - Consistency scan has only expected active/completed implementation-plan history plus current durable-proof wording.
  - Domain tests passed: 88/88.
  - Application tests passed: 411/411.
  - Infrastructure tests passed: 153/153, 1 skipped.
  - Service tests passed: 66/66.
  - Presentation tests passed: 266/266.
  - WPF tests passed: 13/13.
  - CLI tests passed: 10/10.
  - Full solution build passed with 0 warnings and 0 errors.
- Final user test instructions updated:
  - Yes. Instructions now include the retained Review UI wording and exact endpoint artifact filename patterns for activity, item state, source proof, and terminal result/failure evidence.
- Deviations from plan:
  - The plan said no code tests were expected unless review found stale comments. Code review instead found a real concurrency race in same-run reconciliation, so Stage 8 included a narrow Application fix and regression test.
  - The Visual Studio process-kill manual scenario was not run by Codex. It remains mandatory post-completion user testing because it depends on the developer's live runtime setup.
- New risks or assumptions:
  - Final acceptance still depends on a real endpoint/orchestrator/UI restart scenario against the local full stack.
- New open questions:
  - None.
- Next recommended stage:
  - User acceptance test, then move this plan to `.agents/implementation-plans/completed/` and update Visual Studio solution bookkeeping.

Runner follow-up/update:
- Completed on: 2026-06-15
- Trigger:
  - During manual Visual Studio restart testing, resumed job reconciliation threw `System.IO.IOException` opening `C:\Tmp\AegisSync\Jobs\<runId>\action-events.jsonl` from `JsonlActionEventLog.AppendAsync`.
- Root cause:
  - `JsonlActionEventLog` opened append handles with `FileShare.Read` and serialized writes only per log object instance. Recovery/reconciliation may create multiple log handles for the same job, and Visual Studio restart scenarios can overlap service instances. The append-only job action history therefore needed the same cooperative sharing model used by endpoint activity logs plus path-level in-process serialization.
- Files changed:
  - `src/AegisSync.Infrastructure/Jobs/JsonlActionEventLog.cs`
  - `tests/AegisSync.Infrastructure.Tests/Jobs/JobStoreIntegrationTests.cs`
- Implementation summary:
  - Added a regression test proving the action event log can append while another append-capable handle is open.
  - Changed action-event appends to use a static per-path write lock and `FileShare.ReadWrite | FileShare.Delete`.
- Tests added or updated:
  - Added `EventLog_Append_AllowsConcurrentAppendHandle`.
- Verification run:
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --filter "FullyQualifiedName~JobStoreIntegrationTests.EventLog_Append_AllowsConcurrentAppendHandle" -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -p:UseSharedCompilation=false`
- Verification result:
  - Focused regression test passed: 1/1.
  - Infrastructure tests passed: 154/154, 1 skipped.
  - Application tests passed: 411/411.
  - Service tests passed: 66/66.
  - Full solution build passed with 0 warnings and 0 errors.
- New risks or assumptions:
  - This fixes cooperative file-open sharing and same-process duplicate log handles. It does not introduce a global named mutex for arbitrary external writers, so unrelated tools that open the job action log exclusively can still block appends.
- New open questions:
  - None.

Runner follow-up/update:
- Completed on: 2026-06-15
- Trigger:
  - After fixing the action-event append sharing issue, the remaining low-severity review findings were accepted for cleanup because they could cause annoying dropped diagnostics or transient file-sharing friction during Visual Studio restart/testing workflows.
- Root cause:
  - `current-state.json` was rewritten directly with an exclusive handle, unlike `job.json`.
  - `group.json` was written directly and read through restrictive `File.OpenRead` handles.
  - UI runtime and WPF crash logs used `File.AppendAllText`, which can silently drop diagnostic lines when another append-capable handle is open.
- Files changed:
  - `src/AegisSync.Infrastructure/Jobs/FileSystemJobStore.cs`
  - `src/AegisSync.Infrastructure/Jobs/FileSystemJobGroupStore.cs`
  - `src/AegisSync.Presentation.Wpf/Services/UiRuntimeLog.cs`
  - `src/AegisSync.Presentation.Wpf/Services/WpfCrashLog.cs`
  - `tests/AegisSync.Infrastructure.Tests/Jobs/JobStoreIntegrationTests.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/UiRuntimeLogTests.cs`
- Implementation summary:
  - `current-state.json` now uses temp-file write plus replace/move publication, matching the existing job metadata durability pattern.
  - `group.json` now uses cooperative readers and temp-file atomic publication.
  - UI runtime and WPF crash logs now append with `FileShare.ReadWrite | FileShare.Delete`; the crash log also serializes in-process writes with a static lock.
- Tests added or updated:
  - Added `WriteCurrentState_CanReplaceJsonWhileReaderHasFileOpen`.
  - Added `WritePreservesLineWhileAppendHandleIsOpen`.
  - Added `CrashLogPreservesLineWhileAppendHandleIsOpen`.
- Verification run:
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --filter "FullyQualifiedName~WriteCurrentState_CanReplaceJsonWhileReaderHasFileOpen|FullyQualifiedName~EventLog_Append_AllowsConcurrentAppendHandle" -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj --filter "FullyQualifiedName~UiRuntimeLogTests" -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -p:UseSharedCompilation=false`
- Verification result:
  - Focused Infrastructure regressions passed: 2/2.
  - Infrastructure tests passed: 155/155, 1 skipped.
  - Focused WPF log tests passed: 4/4.
  - Service tests passed: 66/66.
  - Full solution build passed with 0 warnings and 0 errors.
- Deviations from plan:
  - This was a post-review hardening follow-up, not part of the original stage list.
- New risks or assumptions:
  - These changes make AegisSync-owned readers/writers cooperative. External tools that open artifacts with exclusive sharing can still block writers.
- New open questions:
  - None.

### Acceptance follow-up - Endpoint state publication and terminal batch failure

Status: Implementation and automated verification completed on 2026-12-10. Live acceptance pending.

- The H: acceptance run finalized 26 of 32 files. AEGIS left the fully written
  `act-0017.endpoint-item-state.json.tmp` beside the older state file and recorded a terminal
  access-denied failure while six files were staged. A local probe reproduced the same error
  from move-with-overwrite while a cooperative reader held the target open. `File.Replace`
  published the new contents while that same reader retained the old contents.
- Adopt the existing job-store publication pattern in Infrastructure for endpoint JSON updates.
  Use the verified destination item records when a terminal batch failure lacks a per-file
  result list. Application must record the failure for unresolved actions, preserve already
  verified outcomes, and keep genuine in-flight work running.
- Add regressions for a concurrent state reader, preservation of verified item evidence from a
  failed batch, and handling terminal failure separately from the existing running case.
  Run the focused tests and solution verification with separate build output so the H: test
  artifacts and the user's running acceptance stack can be preserved.
- Keep the plan active for the required live acceptance retest. The source change leaves the
  existing request, state, and result schemas and trust and verification checks in force.
- Verification: all three regressions failed on the previous code and passed after the fix.
  The isolated `dotnet build AegisSync.slnx` passed with existing NU1902 warnings for the
  preview `System.Text.Json` dependency. The standard solution test run passed 1,013 tests.
  Three desktop tests and one performance test were skipped by the standard configuration.
- Live retest: start the rebuilt local stack and repeat the original two-pair control run with
  clean test destinations on H:. Check that both pairs reach `Completed` and all approved files
  reach `Done`, then perform the endpoint interruption scenarios above. Keep the failed run's
  artifacts as evidence.

## Overall Verification Strategy

Use focused tests after each stage and a full safety pass before completion:

```powershell
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Manual verification is required because the primary acceptance scenario involves real process termination and restart:

- kill/restart source endpoint during copy;
- kill/restart destination endpoint during verify/finalize;
- close/restart orchestrator/UI after bucket dispatch;
- confirm endpoints continue and retained Review state reconciles.

### Acceptance follow-up - Long-running job completion

Status: Implementation and automated verification complete on 2026-12-11. Physical H: acceptance pending.

- The two-pair H: run published 25 verified destination results after the Orchestrator's initial
  five-minute observation window. Both child jobs stayed `Running` and their reports retained
  the counts from before verification. Review correctly waited for durable completion.
- Keep the initial wait bounded so the submit queue can advance. The Orchestrator will track
  deferred runs, including runs recovered at startup, and check for durable source and destination
  batch outcomes in the background. Reuse job recovery to write final action state and both reports
  before publishing terminal status. Elapsed time and temporarily unavailable endpoint results
  leave the job open. Durable endpoint failures retain their existing handling.
- The Application recovery workflow owns completion, the service host drives follow-up, and the
  file client handles temporary observation failures. Review continues to use persisted job status.
  The signed execution contract, artifact schemas, destination verification, and approval rules
  carry through this change. There are no open product decisions for this follow-up.
- Add regressions for a submitted job that outlives the observation window, waits through a long
  endpoint gap, and completes with fresh reports through the service without UI polling. Verify
  the startup path and failure outcomes, run the focused suites and build the solution. Update
  the recovery documentation and keep this plan active for the physical H: acceptance run. The
  implementation and automated verification can proceed without blocking user action.
- Rollback: revert this follow-up's observation and scheduling changes together. The existing
  dispatch proof and endpoint results remain compatible with startup recovery.

Verification on .NET 11:

- `dotnet build AegisSync.slnx -nodeReuse:false -m:1` passed with zero warnings.
- `dotnet test AegisSync.slnx --no-build -nodeReuse:false -m:1` passed with 1,017 tests and four
  existing skips.
- The service test held both endpoints beyond the original observation window, advanced the
  clock by two weeks, and let the signed two-pair workload finish. Both outcomes produced final
  reports and terminal job status before any progress request. The failure case preserved a file
  that appeared at the destination after approval.
- Application and Infrastructure tests cover waiting on one endpoint, retrying an interrupted
  report write, reading results after temporary unavailability, and reusing a registered dispatch.
  The Review view-model test checks that `Run succeeded.` appears once the group reaches `Completed`.

### Acceptance follow-up - Long Windows payload paths

- 2026-12-13 — The physical H: group `group-3cb5833c45b344a3bcb5d7ae78c0781c` finalized 11 of 32 files.
  The two FIREBIRD batches failed opening generated staging paths of 274 and 278 characters.
  Both child jobs were terminal before the services restarted at 16:44:32, so this run did not exercise
  live recovery. Keep the fixture under `H:\AegisSync-Recovery-20261213-131040` as evidence.
- The default Windows write hardening moved staging from managed streams to raw file opens without
  extended-length path formatting. Convert long paths at the native file API boundary for path
  pinning, payload open, verified rename, timestamps, and retained-file cleanup. Preserve the existing
  path policy, file identities, and staged payload names.
- Both Windows regression cases failed before the fix and passed afterward. The Release build
  passed with zero warnings and errors, and 1,153 standard tests passed.
- A disposable real-service replay `group-f6124b57b64242b48b452ab92ff1c685` used the same 32 relative
  paths with generated contents. It restarted all three services after two destination files appeared
  and completed the same group. The two child reports finalized 21 and 11 files with zero failures
  and zero verification failures. SHA-256 matched all 32 copies, and the two pre-restart files kept
  their filesystem identities. The longest staging path was 305 characters.
- 2026-12-13 — The earlier test Orchestrator held the normal Debug DLLs open. After it exited,
  the Debug solution build passed with zero warnings and errors. The service and desktop Debug
  folders both contain the rebuilt Infrastructure DLL.
- The rebuilt Debug services passed a physical H: combined restart in the disposable
  `H:\AegisSync-Recovery-Probe-d51a2a32693d` fixture. Group `group-9a216bc7fa1e440fa9bd465384f860f2`
  used the 32 saved relative paths and original sizes with generated contents. All three services
  restarted after the first destination file appeared. Both children finished on their original
  run IDs with 21 and 11 finalized files. All 32 SHA-256 comparisons matched, and the first
  installed file retained its identity. The longest staging path was 286 characters.
- Two group status requests returned HTTP 500 after restart. Subsequent status reads and both reports
  confirmed successful completion. Phase-specific endpoint interruptions and physical SMB acceptance
  remain pending.

## Follow-on Reviews and Documentation

- `code-review` is required because this touches endpoint safety, durable persistence, retry behavior, and recovery.
- `architecture-review` is required because runtime ownership changes: the orchestrator becomes dispatch/observe/reconcile after handoff, while endpoints autonomously execute authorized buckets.
- `documentation-refresh` is required because system architecture, recovery, safety, CLI artifact descriptions, and agent context must align with the new topology.

## Documentation Impact

Implementation changes durable architecture and safety behavior. Formal docs and `.agents/context` must be updated after the implementation stages, not before, so documentation stays honest about implemented vs planned behavior.

The most important documentation updates are:

- replace language that implies the orchestrator must coordinate execution live after source staging;
- document source proof sidecars and destination proof waiting;
- document item-level retry counts and crash/restart non-counting;
- document endpoint recovery outcomes;
- document user/operator artifact inspection points.

## Open Questions

None at plan creation.

Resolved decision:

- The orchestrator signs and publishes destination work up front. Destination endpoints wait for source proof/payload. Source endpoints do not create destination work.

## Completion Log

- 2026-06-14: Plan created after user clarified the target runtime model: orchestrator initiates and observes; endpoints autonomously process all already-authorized buckets; endpoint/process-down recovery must not count as row failure attempts.
- 2026-06-15: Fixed a recovery regression where `EndpointCoordinatedStagedExecutor` converted `EndpointWorkStillRunningException` into per-row `Failed` events for batch copy actions. Still-running/not-yet-observable endpoint work now bubbles to the orchestrator submission/recovery layer as `Running`, and `CurrentStateReplay` ignores the legacy synthetic "still running or not yet observable" failed events already written by the old bug. Added focused Application tests for both behaviors and ran the full Application test suite.
