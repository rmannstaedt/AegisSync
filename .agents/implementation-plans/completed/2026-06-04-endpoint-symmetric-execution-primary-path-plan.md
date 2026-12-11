# Endpoint-Symmetric Execution Primary Path Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `.agents/skills/plan-runner/SKILL.md` to implement this plan stage by stage. Steps use stage status fields and checkbox-free stage logs for tracking.

**Goal:** Make endpoint-symmetric execution the primary orchestrator service-host path while preserving ready-marker staged execution as compatibility.

**Architecture:** The Orchestrator remains the policy, safety, job-state, recovery, and reporting owner. FIREBIRD and AEGIS Endpoints own endpoint-local source work, destination verification/finalization, trust enforcement, path policy, progress/result artifacts, and failed payload evidence through file-based endpoint work.

**Tech Stack:** .NET 10, C#, WPF MVVM, xUnit, file-based JSON/JSONL artifacts, HMAC endpoint trust, Windows filesystem semantics.

---

Status: Completed
Created: 2026-06-04
Last updated: 2026-06-04
Owner/context: AegisSync Orchestrator + two Endpoint runtime topology, endpoint-symmetric execution, recovery proof, endpoint work artifacts, service-host wiring, UI/runtime reporting, and documentation alignment
Plan file: `.agents/implementation-plans/completed/2026-06-04-endpoint-symmetric-execution-primary-path-plan.md`

Related docs:
- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-ResumeRecoveryDesign.md`
- `docs/AegisSync-CliReference.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-QualityRequirements.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/persistence-and-artifacts.md`
- `.agents/standards/ui-mechanics.md`
- `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`

Related skills:
- `plan-runner`
- `refactor-planning`
- `architecture-review`
- `code-review`
- `documentation-refresh`

Runner instructions:
- Use `.agents/skills/plan-runner/SKILL.md` to execute this plan stage by stage.
- Open questions and review stops are decision gates. When stopping, surface exactly what the user needs to decide.
- If a stage says "User input required: No", make an engineering decision locally and continue when verification passes.
- Do not run another active implementation plan at the same time without user approval.
- Check `git status --short --untracked-files=all` before editing and before every summary.
- Treat modified/untracked files as user work unless the current runner created them.
- Do not remove the compatibility ready-marker path unless a later explicit stage says so and tests prove the replacement path.

## Refactor Verdict

Justified.

The previous topology refactor moved AegisSync most of the way to:

```text
UI -> Orchestrator -> Endpoint(FIREBIRD)
                  -> Endpoint(AEGIS)
```

The remaining architectural gap is that the primary service-host submit path still composes the compatibility staged executor, and the endpoint-symmetric executor is currently opt-in and in-process/local-adapter backed. The code now has the right seams, but the default runtime path has not fully crossed from "master stages to endpoint ready markers" to "orchestrator coordinates endpoint work."

This plan finishes that slice in controlled stages.

## Goal

Make endpoint-symmetric execution the primary orchestrator service-host path while preserving the existing ready-marker staged execution path as a compatibility fallback until it can be retired by a later explicit plan.

The desired primary execution path is:

```text
1. WPF submits an approved plan to the Orchestrator.
2. Orchestrator proves suspicious-plan safety and destination-space safety.
3. Orchestrator creates a durable job and durable endpoint-dispatch proof.
4. Orchestrator dispatches source work to the source endpoint job root.
5. Source endpoint reads the source file, validates source metadata/checksum proof, writes the staged payload to destination-volume staging, and writes endpoint work progress/result artifacts.
6. Orchestrator dispatches destination verify/finalize work to the destination endpoint job root.
7. Destination endpoint validates trust/path policy/staging root, hashes the staged payload locally, rechecks destination preconditions, finalizes only after checksum success, and writes endpoint work result artifacts.
8. Orchestrator records action events, progress, reports, and terminal job status from endpoint evidence.
9. Recovery can resume or fail closed after restart without inventing missing safety proof.
```

## Non-goals

- Do not implement arbitrary remote command execution.
- Do not add endpoint HTTP/HTTPS transport.
- Do not remove `master` CLI/service/HTTP compatibility aliases.
- Do not retire ready-marker processing in this plan. Keep it as compatibility and fallback.
- Do not implement right-to-left sync, two-way sync, baseline state, quarantine, delete actions, or rename-incoming workflows.
- Do not weaken trusted-pair/HMAC authorization, optional restricted-path enforcement, destination-space proof, suspicious-plan gates, ready-marker safety, endpoint-local checksum verification, or destination precondition checks.
- Do not change compare semantics. Fast compare remains size plus modified timestamp; no filesize-only compare.
- Do not make WPF talk directly to endpoint workers.
- Do not broaden endpoint operation kinds beyond the safe enumerated work contracts already accepted.

## Durable Decisions For This Plan

- Retain the ready-marker staged executor and ready-marker endpoint service as compatibility.
- Make endpoint-symmetric execution primary only when the orchestrator has both source and destination endpoint job roots configured.
- If the new endpoint job-root mapping is incomplete, service startup may use compatibility mode only if the existing `--endpoint-jobs` compatibility setting is present. Otherwise it must fail clearly rather than silently pretending endpoint-symmetric execution is active.
- Add durable endpoint-dispatch proof before endpoint execution can become default. Recovery must not dispatch endpoint work from an old or partially created job unless the durable proof is present and valid.
- Prefer file-based endpoint work artifacts over HTTP/HTTPS. This follows the accepted firewall-avoidance decision.
- Use explicit endpoint IDs (`firebird`, `aegis`) and endpoint job-root mappings. Keep a compatibility singular `EndpointJobsFolder` field for older surfaces until documentation and UI are fully migrated.
- Preserve current user-visible workflow: named job, prepare, review, run, monitor, report.

## Assumptions

- Current active implementation plans folder is empty when this plan is created.
- The completed topology plan exists at `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`.
- Current service host still composes `StagedTransferExecutor` plus `ResumableStagedExecutor` for the primary submit path.
- `EndpointCoordinatedStagedExecutor` exists and has focused Application tests.
- `JsonEndpointWorkArtifactStore` and `HmacEndpointWorkTrustService` exist in Infrastructure.
- `AegisSync.Service.Endpoint` launch profiles already define FIREBIRD and AEGIS endpoint service processes.
- The current endpoint host drains ready markers, not endpoint-work requests.
- WPF and HTTP health still expose a singular endpoint jobs folder.

Before running Stage 1, verify these assumptions against the current code and git status.

## Current Problem

The architecture review found one linked cluster of transitional issues:

- endpoint-symmetric execution exists as an opt-in executor, but the service host still wires the compatibility executor;
- recovery calls only the generic `IStagedPlanExecutor.ExecuteAsync`, while endpoint execution requires explicit dispatch proof;
- `ResumableStagedExecutor` currently wraps the executor in a way that can hide endpoint-preconditioned semantics;
- endpoint-work request/result artifacts exist, but the endpoint host still processes ready markers as its active service loop;
- service configuration still has a singular endpoint jobs folder rather than endpoint-id-to-root routing;
- documentation and some runtime labels still overstate or obscure which path is actually primary.

This is not an architecture failure. It is the remaining 20 percent of the Orchestrator + two Endpoint implementation.

## Correct Ownership Target

- Domain owns stable job metadata shape and safe endpoint operation concepts.
- Application owns execution policy, safety preconditions, recovery behavior, endpoint work contracts, endpoint work processing rules, report/progress projection, and abstractions.
- Infrastructure owns JSON endpoint-work artifact persistence, HMAC implementation, file-system-backed endpoint work client, and job artifact serialization.
- Service host owns role-specific composition and command-line/config translation.
- Presentation owns display and commands only. It should show orchestrator/endpoint status but not coordinate endpoint work.

## Behavior-Preserving Boundary

These behaviors must remain unchanged unless a stage explicitly says otherwise:

- WPF still controls and observes through the loopback orchestrator HTTP channel.
- Existing `--role master`, `--master-url`, and `aegissync master ...` compatibility aliases still work.
- Existing staged/ready-marker CLI paths continue to work.
- Approved one-way left-to-right copy behavior remains the same from the user's perspective.
- Suspicious plans and destination-space failures still block before runnable copy work is created.
- User cancellation remains terminal `Cancelled`; host shutdown leaves recoverable `Running` jobs.
- Endpoint finalization still requires endpoint-local checksum verification.
- Failed payloads and failed endpoint work remain durable and inspectable.
- Setup cleanup remains previewed, explicit, and ownership-marker constrained.

## Files And Areas Expected To Change

Likely Application changes:
- `src/AegisSync.Application/Ports/IStagedPlanExecutor.cs`
- `src/AegisSync.Application/Ports/IJobStore.cs`
- `src/AegisSync.Application/Ports/IEndpointExecutionWorkClient.cs`
- `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
- `src/AegisSync.Application/Services/MasterPlanSubmissionService.cs`
- `src/AegisSync.Application/Services/MasterJobRecoveryService.cs`
- `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
- `src/AegisSync.Application/Services/EndpointRunner.cs`
- `src/AegisSync.Application/Services/EndpointService.cs`
- new Application service(s) for endpoint-work processing and endpoint job-root routing
- Application DTOs under `src/AegisSync.Application/Models/`

Likely Domain changes:
- `src/AegisSync.Domain/Jobs/JobMetadata.cs`
- new durable proof record under `src/AegisSync.Domain/Jobs/`

Likely Infrastructure changes:
- `src/AegisSync.Infrastructure/Jobs/FileSystemJobStore.cs`
- `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
- new file-based endpoint execution work client under `src/AegisSync.Infrastructure/Endpoint/`

Likely Service changes:
- `src/AegisSync.Service/Program.cs`
- `src/AegisSync.Service/Roles/EndpointHostedService.cs`
- `src/AegisSync.Service/Roles/MasterHostedService.cs`
- `src/AegisSync.Service/Roles/OrchestratorHostedService.cs`
- `src/AegisSync.Service/Properties/launchSettings.json`
- `src/AegisSync.Service.Endpoint/Properties/launchSettings.json`
- HTTP health/config endpoints under `src/AegisSync.Service/Http/`

Likely Presentation changes:
- `src/AegisSync.Presentation/ViewModels/SettingsViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
- relevant WPF runtime details/configuration views only if the health/settings DTOs change visibly

Likely test changes:
- `tests/AegisSync.Application.Tests/Services/MasterPlanSubmissionServiceTests.cs`
- `tests/AegisSync.Application.Tests/Services/MasterJobRecoveryServiceTests.cs`
- `tests/AegisSync.Application.Tests/Services/ResumableStagedExecutorTests.cs`
- `tests/AegisSync.Application.Tests/Services/EndpointCoordinatedStagedExecutorTests.cs`
- new endpoint-work processor tests in `tests/AegisSync.Application.Tests/Services/`
- `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
- new file endpoint work client tests in `tests/AegisSync.Infrastructure.Tests/Endpoint/`
- `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
- service HTTP/host tests that currently assume a single endpoint jobs folder
- Presentation tests if runtime details display changes

Likely docs/context changes:
- `README.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-CliReference.md`
- `.agents/context/architecture.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`

## Risks

- Recovery could dispatch endpoint work without durable proof if the proof model is weak.
- Wrapping the endpoint executor in `ResumableStagedExecutor` could hide the preconditioned interface if not fixed first.
- Endpoint job-root routing could accidentally send source work to the destination endpoint or vice versa.
- Endpoint-work processing could duplicate ready-marker behavior but miss one of the existing safety checks.
- Existing singular endpoint jobs UI/HTTP fields could become misleading if two roots are active.
- Compatibility paths could regress if new endpoint-symmetric wiring is made unconditional too early.

## Stage 0 - Runner Intake And Baseline Verification

Stage type: Verification / Planning
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if assumptions are wrong, active plans conflict, or git status contains unrelated changes that make safe planning impossible.

Runner may continue automatically after this stage:
- Yes, if assumptions match.

Goal:

Verify the current code shape and establish the exact baseline before editing.

Concrete steps:

1. Run `git status --short --untracked-files=all`.
2. List active plans with `Get-ChildItem .agents\implementation-plans\active -Force`.
3. Inspect:
   - `src/AegisSync.Service/Program.cs`
   - `src/AegisSync.Application/Ports/IStagedPlanExecutor.cs`
   - `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
   - `src/AegisSync.Application/Services/MasterPlanSubmissionService.cs`
   - `src/AegisSync.Application/Services/MasterJobRecoveryService.cs`
   - `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
   - `src/AegisSync.Service/Roles/EndpointHostedService.cs`
   - `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
   - `src/AegisSync.Infrastructure/Endpoint/HmacEndpointWorkTrustService.cs`
4. Confirm current service host still composes `StagedTransferExecutor` plus `ResumableStagedExecutor`.
5. Confirm endpoint host still drains ready markers.
6. Confirm endpoint-symmetric executor is not the default primary submit path.

Verification:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Expected result:
- Tests pass before the refactor begins.

Rollback point:
- No code changes in this stage.

Completion log:
- Completed on 2026-06-04.
- Source files changed: none.
- Plan file updated: endpoint-symmetric primary-path plan file, now completed at
  `.agents/implementation-plans/completed/2026-06-04-endpoint-symmetric-execution-primary-path-plan.md`.
- Baseline summary: `git status --short --untracked-files=all` reported no unrelated work; this was the only active plan. Source inspection confirmed the service host still composes `StagedTransferExecutor` plus `ResumableStagedExecutor`, the endpoint host still drains ready-marker jobs, and `EndpointCoordinatedStagedExecutor` is not yet the default primary submit path.
- Verification: `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false` passed with 59 tests. `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` initially hit a build-output file lock when run concurrently with the Service suite, then passed when rerun alone with 333 tests.
- Deviations: Stage 0 verification commands were rerun sequentially after the concurrent build lock.
- New risks or open questions: none.
- Next recommended stage: Stage 1 - Durable Dispatch Proof And Preconditioned Recovery.

## Stage 1 - Durable Dispatch Proof And Preconditioned Recovery

Stage type: Implementation / Verification
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: This stage changes durable job metadata and recovery semantics. Review before changing endpoint service behavior.

Runner may continue automatically after this stage:
- No. Stop and summarize proof storage, recovery behavior, and test results.

Goal:

Make endpoint dispatch proof durable and make recovery use that proof before invoking endpoint-preconditioned execution.

Concrete implementation steps:

1. Add a durable proof model.
   - Preferred file: `src/AegisSync.Domain/Jobs/JobExecutionDispatchProof.cs`
   - Fields:
     - `ProofId`
     - `CreatedAt`
     - `DestinationSpaceProofSatisfied`
     - `PlanSafetyProofSatisfied`
     - optional `ExecutorKind`
   - Add validation that both proof booleans must be true for endpoint execution.
2. Add optional `ExecutionDispatchProof` to `JobMetadata`.
   - Keep old `job.json` files readable when proof is absent.
   - Bump schema only if the project pattern requires it; if bumped, document the compatibility choice in comments/tests.
3. Extend `IJobStore` with a narrow method such as:
   - `Task UpdateExecutionDispatchProofAsync(JobHandle job, JobExecutionDispatchProof proof, CancellationToken cancellationToken = default);`
4. Update `FileSystemJobStore` to write/read the proof in `job.json` atomically.
5. Update in-memory/fake job stores used by tests.
6. Update `MasterPlanSubmissionService`:
   - Create job.
   - Write dispatch proof immediately after job creation and before setting status `Running`.
   - Then call the executor.
7. Update `ResumableStagedExecutor` so it implements `IEndpointPreconditionedStagedPlanExecutor`.
   - When the inner executor implements `IEndpointPreconditionedStagedPlanExecutor`, forward proof to the inner proof overload.
   - When the inner executor is compatibility-only, ignore proof and call the generic inner method.
   - Keep the existing generic overload for compatibility.
8. Update `OrchestratorJobRecoveryService`:
   - If the configured executor is endpoint-preconditioned, require durable proof on the loaded job.
   - If proof is missing or invalid, fail closed without dispatching endpoint work.
   - Write current state and reports when possible.
   - Mark the job `Failed` for deterministic missing/invalid proof rather than leaving it to fail forever on every service restart.
   - If proof is valid, pass it to the endpoint-preconditioned executor.
   - If the executor is compatibility-only, preserve existing recovery behavior.

Tests to add/update:

- `ResumableStagedExecutorTests`
  - proof overload forwards to a preconditioned inner executor;
  - proof overload falls back safely for compatibility inner executor;
  - generic overload remains compatible.
- `MasterPlanSubmissionServiceTests`
  - dispatch proof is persisted before endpoint-preconditioned execution;
  - proof is not persisted when suspicious-plan guard blocks before job execution;
  - proof is not persisted when destination-space proof fails before job execution.
- `MasterJobRecoveryServiceTests`
  - recovery with preconditioned executor and valid durable proof passes proof to executor;
  - recovery with preconditioned executor and missing durable proof does not dispatch and marks job failed;
  - recovery with compatibility executor preserves current behavior.
- Infrastructure job-store tests
  - `job.json` round-trips proof fields;
  - old metadata without proof still loads.

Behavior-preserving outcome:
- Current compatibility executor still works.
- Current submit/recovery behavior remains unchanged for compatibility execution.
- Endpoint-preconditioned execution can now survive a service restart without losing the reason it is safe to dispatch.

Verification:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
git diff --check
```

Risks:
- Changing `IJobStore` touches many tests and fakes.
- Incorrect missing-proof handling could mark jobs failed too aggressively.

Rollback point:
- Revert Stage 1 files only. Compatibility runtime should be unchanged before Stage 2.

Completion log:
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Domain/Jobs/JobExecutionDispatchProof.cs`
  - `src/AegisSync.Domain/Jobs/JobMetadata.cs`
  - `src/AegisSync.Application/Ports/IJobStore.cs`
  - `src/AegisSync.Application/Services/MasterPlanSubmissionService.cs`
  - `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
  - `src/AegisSync.Application/Services/MasterJobRecoveryService.cs`
  - `src/AegisSync.Infrastructure/Jobs/FileSystemJobStore.cs`
  - `src/AegisSync.Service/Program.cs`
  - related Application, Infrastructure, Service, and CLI test fakes/fixtures.
- Implementation summary: added durable `JobExecutionDispatchProof` metadata, persisted it in `job.json`, preserved it across status updates, wrote proof during master submission before `Running`, made `ResumableStagedExecutor` preserve proof overloads, and made recovery fail closed for endpoint-preconditioned execution when durable proof is missing or invalid.
- TDD evidence: focused tests were added first and initially failed at compile time because `JobExecutionDispatchProof`, `ExecutionDispatchProof`, and `UpdateExecutionDispatchProofAsync` did not exist.
- Verification:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed with 337 tests.
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false` passed with 110 tests and 1 skipped performance test.
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false` passed with 59 tests.
  - `dotnet build AegisSync.slnx -nodeReuse:false` passed with 0 warnings and 0 errors.
  - `git diff --check` passed; it emitted only CRLF normalization warnings for modified files.
- Deviations: added the full solution build because `IJobStore` is shared beyond the three stage verification projects.
- New risks or open questions: running jobs created before this proof metadata existed will fail closed during preconditioned recovery rather than being redispatched without proof. This matches the stage safety intent but is an operator-visible recovery behavior change.
- Next recommended stage: Stage 2 - Endpoint Job-Root Routing, after user review/approval of the durable proof and recovery behavior change.

## Stage 2 - Endpoint Job-Root Routing

Stage type: Implementation / Configuration
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if compatibility `--endpoint-jobs` still works and new endpoint-root routing is tested.

Runner may continue automatically after this stage:
- Yes, if verification passes.

Goal:

Give the orchestrator an explicit endpoint-id-to-job-root map so source work can be sent to FIREBIRD and destination work can be sent to AEGIS.

Concrete implementation steps:

1. Add an Application model for endpoint job-root routing.
   - Suggested name: `EndpointJobRootMap`, `EndpointJobRoot`, or `EndpointJobRoutingOptions`.
   - It should validate endpoint IDs with `EndpointIdentity.Parse`.
   - It should normalize or require already-normalized job-root paths at the service boundary.
   - It should expose lookup by `EndpointIdentity`.
2. Add service-host command-line/config support.
   - Preferred new option: repeatable `--endpoint-job-root <endpointId=path>`.
   - Keep `--endpoint-jobs <path>` as compatibility for the existing destination/AEGIS path.
   - Add `ServiceHostConfig.EndpointJobRoots` as a JSON object or list that maps endpoint ID to path.
3. Update launch profiles:
   - Orchestrator profile should use:
     - `--endpoint-job-root firebird=C:\Tmp\AegisSync\FirebirdEndpointJobs`
     - `--endpoint-job-root aegis=C:\Tmp\AegisSync\AegisEndpointJobs`
   - Keep the master compatibility profile unchanged unless tests require explicit compatibility coverage.
4. Update `MasterServiceOptions` or introduce `OrchestratorServiceOptions` fields for:
   - compatibility singular endpoint jobs folder;
   - endpoint job-root map.
5. Update health/runtime DTOs to expose both:
   - compatibility `EndpointJobsFolder`;
   - endpoint job roots map/list for the new topology.
6. Update setup-data ownership marker creation so all configured endpoint job roots get ownership markers.
7. Update setup cleanup preview to include all configured endpoint job roots, without deleting source/destination folders.

Tests to add/update:

- Service topology characterization:
  - new option is present;
  - orchestrator launch profile contains both endpoint roots;
  - compatibility `--endpoint-jobs` remains present.
- Config tests:
  - JSON service config reads endpoint job-root map;
  - invalid `endpointId=path` fails clearly;
  - missing both endpoint map and compatibility endpoint jobs path fails or stays compatibility-only as designed.
- Presentation/service HTTP tests:
  - health exposes endpoint roots when configured;
  - existing consumers using singular `EndpointJobsFolder` still pass.
- Setup cleanup tests:
  - preview includes both endpoint job roots;
  - cleanup remains conservative and ownership-marker constrained.

Behavior-preserving outcome:
- Existing single endpoint-jobs compatibility path remains usable.
- New orchestrator profile can know both endpoint roots.
- WPF does not directly command endpoints.

Verification:

```powershell
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
git diff --check
```

Risks:
- Singular endpoint folder assumptions may be scattered in WPF and service tests.
- Mapping syntax must be simple enough for launch profiles and JSON config.

Rollback point:
- Revert routing additions while keeping Stage 1 proof changes.

Completion log:
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Application/Models/EndpointJobRootMap.cs`
  - `src/AegisSync.Application/Ports/IMasterControlClient.cs`
  - `src/AegisSync.Service/Program.cs`
  - `src/AegisSync.Service/Roles/MasterHostedService.cs`
  - `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
  - `src/AegisSync.Service/Http/MasterSetupEndpoints.cs`
  - `src/AegisSync.Service/Properties/launchSettings.json`
  - related Application and Service tests/fixtures.
- Implementation summary: added validated endpoint-id-to-job-root routing, repeatable `--endpoint-job-root endpointId=path` command-line support, JSON `ServiceHostConfig.EndpointJobRoots`, health exposure via `MasterHealth.EndpointJobRoots`, launch-profile endpoint roots for FIREBIRD and AEGIS, ownership-marker creation for every configured endpoint root, and setup cleanup/preview inclusion for all configured endpoint job roots. The singular `--endpoint-jobs` compatibility path remains intact.
- TDD evidence: Stage 2 tests were added first and initially failed because the endpoint-root map, service config field, health DTO field, and fixture endpoint roots did not exist.
- Verification:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed with 342 tests.
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false` passed with 59 tests.
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false` initially hit a shared build-output lock when run concurrently with WPF tests, then passed when rerun alone with 210 tests.
  - `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false` passed with 3 tests and 2 skipped UI smoke tests.
  - `dotnet build AegisSync.slnx -nodeReuse:false` passed with 0 warnings and 0 errors.
  - `git diff --check` passed; it emitted only CRLF normalization warnings for modified files.
- Deviations: added the Application test project and a full solution build because Stage 2 introduced a new Application model and service contract field.
- New risks or open questions: none. Endpoint-root routing is now available to later stages, but primary execution is still compatibility staged execution until Stage 3/4 wiring.
- Next recommended stage: Stage 3 - File-Based Endpoint Execution Work Client.

## Stage 3 - File-Based Endpoint Execution Work Client

Stage type: Implementation / Infrastructure
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: This stage introduces the durable file-based transport that replaces the local execution adapter for primary service-host execution.

Runner may continue automatically after this stage:
- No. Stop and summarize artifact names, routing, trust, and failure behavior.

Goal:

Implement a file-based `IEndpointExecutionWorkClient` that writes endpoint work requests to the correct endpoint job root, signs them, polls progress/results, and cancels through durable endpoint artifacts.

Concrete implementation steps:

1. Create Infrastructure client.
   - Suggested file: `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
   - Implements `IEndpointExecutionWorkClient`.
   - Depends on:
     - endpoint job-root map;
     - `JsonEndpointWorkArtifactStore`;
     - `IEndpointWorkTrustService`;
     - `IClock`;
     - filesystem abstraction or direct Infrastructure file APIs according to existing Infrastructure patterns.
2. Request publishing:
   - Convert `EndpointSourcePushRequest` to `EndpointWorkRequest` with `OperationKind = SourceTransfer`.
   - Convert `EndpointDestinationVerifyFinalizeRequest` to `EndpointWorkRequest` with `OperationKind = DestinationVerifyFinalize`.
   - Sign with `IEndpointWorkTrustService`.
   - Write to a temp file first.
   - Move atomically into the endpoint's `incoming` folder using `EndpointJobLayout.EndpointWorkRequestFileName`.
3. Result/progress polling:
   - Read progress from `EndpointJobLayout.EndpointWorkProgressFileName`.
   - Read terminal result from `CompletedEndpointWorkResultPath` and `FailedEndpointWorkFailurePath`.
   - Map terminal endpoint work results to `EndpointExecutionStatusSnapshot`.
   - Missing result while operation is in flight returns the latest known queued/running status.
4. Cancellation:
   - Submit `CancelOperation` work or write a cancellation request artifact using the existing endpoint operation contract.
   - If cancellation cannot be delivered, return best-effort cancelled snapshot only if the orchestrator has local evidence that cancellation was requested.
   - Do not delete endpoint work artifacts as cancellation.
5. Keep `LocalEndpointExecutionWorkClient` for tests and compatibility only.
6. Update `EndpointCoordinatedStagedExecutor` tests to run against both local and file-based clients where practical.

Tests to add/update:

- Infrastructure endpoint client tests:
  - source push writes signed request into the source endpoint incoming folder;
  - destination verify/finalize writes signed request into destination endpoint incoming folder;
  - wrong/missing endpoint root fails before writing;
  - completed result maps to succeeded execution snapshot;
  - failed result maps to failed/rejected/verification-failed snapshot;
  - cancellation writes an inspectable cancellation artifact or returns explicit best-effort failure.
- Existing endpoint-work artifact tests:
  - signed request round-trips through JSON store;
  - unsupported schema fails closed.

Behavior-preserving outcome:
- No endpoint service behavior changes yet.
- The orchestrator can produce durable endpoint work artifacts instead of invoking the local adapter.

Verification:

```powershell
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
git diff --check
```

Risks:
- Polling result paths must not conflict with ready-marker completed/failed paths.
- Endpoint identity mapping must be exact and case-stable.

Rollback point:
- Revert the new file client and related tests. Stage 1 and 2 can remain.

Completion log:
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
  - `src/AegisSync.Infrastructure/Endpoint/HmacEndpointWorkTrustService.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/FileEndpointExecutionWorkClientTests.cs`
- Implementation summary: added a durable file-based `IEndpointExecutionWorkClient` that publishes signed source-transfer, destination-verify/finalize, and cancel endpoint-work requests into endpoint-specific `incoming` folders, reads completed/failed/progress artifacts, maps endpoint-work terminal results to execution snapshots, and fails missing endpoint-root routing before writing. HMAC signing now uses the request target endpoint id so one orchestrator-side signer can sign work for both configured endpoints while endpoint-side validation still checks the local endpoint id.
- TDD evidence: Infrastructure tests were added first and initially failed because `FileEndpointExecutionWorkClient` did not exist.
- Verification:
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false` passed with 116 tests and 1 skipped performance test.
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed with 342 tests.
  - `dotnet build AegisSync.slnx -nodeReuse:false` passed with 0 warnings and 0 errors.
  - `git diff --check` passed; it emitted only CRLF normalization warnings for modified files.
- Deviations: added a full solution build because endpoint work trust signing is shared infrastructure behavior.
- New risks or open questions: the file client keeps an in-memory submission index to map durable endpoint-work results back to execution snapshots with run/action/source/destination context; the current endpoint-work result artifact does not independently carry that full execution context.
- Next recommended stage: Stage 4 - Endpoint Work Processor And Runner.

## Stage 4 - Endpoint Work Processor And Runner

Stage type: Implementation / Endpoint Runtime
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: This is the endpoint service safety boundary. Review endpoint authorization, path policy, verification, finalization, and recovery before enabling it as primary.

Runner may continue automatically after this stage:
- No.

Goal:

Teach the endpoint service host to process durable endpoint-work requests in addition to compatibility ready markers.

Concrete implementation steps:

1. Add an Application endpoint-work processor.
   - Suggested name: `EndpointWorkService`.
   - It should process one endpoint-work request at a time from `incoming`.
   - It should validate schema, operation ID, endpoint ID, operation kind, and trust before local endpoint I/O.
   - It should move claimed requests to `working` or otherwise create explicit ownership before processing.
2. Implement safe operation handling.
   - `SourceTransfer`:
     - validate endpoint identity;
     - validate source path against endpoint policy if source allowlist applies;
     - validate source metadata from plan proof;
     - copy source to supplied destination staged payload path;
     - compute source hash during streaming;
     - fail if source metadata/checksum differs from approved proof;
     - write durable result.
   - `DestinationVerifyFinalize`:
     - validate endpoint identity;
     - enforce restricted path policy on final destination;
     - enforce expected staging-root policy;
     - hash staged payload locally;
     - compare checksum and size;
     - recheck destination preconditions;
     - finalize only after success;
     - write durable result or failure.
   - `CancelOperation`:
     - mark active operation cancellation where possible;
     - write terminal or progress artifact as the contract requires.
3. Add endpoint-work progress writes.
   - Write running/progress artifacts with monotonically increasing sequence numbers.
   - Include discovered/processed/bytes fields where available.
   - Keep progress inspectable JSON.
4. Add endpoint-work recovery.
   - On startup, classify working endpoint-work requests that are not active.
   - Preserve malformed/untrusted/unsafe artifacts in failed or abandoned areas.
   - Do not time-classify stale payloads.
   - Do not delete untrusted requests without a durable failure/abandoned artifact.
5. Update `EndpointRunner` or add `EndpointWorkRunner`.
   - The endpoint host should drain endpoint-work requests and compatibility ready markers.
   - Endpoint-work requests should be considered the primary path for new orchestrator execution.
   - Ready markers remain supported.
6. Update `EndpointHostedService` startup output to say it processes endpoint work and compatibility ready markers.

Tests to add/update:

- Application endpoint-work service tests:
  - unsigned request rejected before local I/O;
  - wrong endpoint ID rejected;
  - source metadata drift fails before destination work;
  - source checksum mismatch fails and removes or records staged payload according to policy;
  - destination staged payload outside staging root rejected;
  - destination hash mismatch fails and preserves failed payload evidence;
  - destination precondition drift fails before finalization;
  - successful destination verify/finalize moves payload to final path and writes result;
  - malformed request becomes durable failed/abandoned artifact.
- Endpoint recovery tests:
  - working endpoint-work request after restart is abandoned or recovered according to the documented decision table;
  - completed/failed endpoint-work result survives restart.
- Service endpoint host tests:
  - endpoint role composes endpoint-work runner plus ready-marker compatibility runner.

Behavior-preserving outcome:
- Existing ready-marker endpoint processing still works.
- New endpoint-work processing is safe, authorized, durable, and inspectable.

Verification:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
git diff --check
```

Risks:
- This stage touches the most safety-sensitive endpoint behavior.
- Duplicating ready-marker finalization logic could introduce divergence; prefer shared local validation/finalization helpers where it reduces real duplication.

Rollback point:
- Revert Stage 4 changes. Previous stages do not require endpoint host behavior changes.

Completion log:
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
  - `src/AegisSync.Application/Ports/IEndpointWorkArtifactStore.cs`
  - `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - `src/AegisSync.Application/Services/EndpointWorkRecoveryService.cs`
  - `src/AegisSync.Application/Services/EndpointWorkRunner.cs`
  - `src/AegisSync.Application/Services/EndpointWorkTrust.cs`
  - `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
  - `src/AegisSync.Service/Program.cs`
  - `src/AegisSync.Service/Roles/EndpointHostedService.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
  - `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
- Implementation summary: added endpoint-local durable endpoint-work processing for source transfer, destination verify/finalize, cancellation, progress/result artifacts, failed payload evidence, failed-closed startup recovery for claimed endpoint-work, and an endpoint-work runner. The endpoint host now composes endpoint-work processing plus compatibility ready-marker processing. Endpoint-work request JSON and HMAC canonicalization now include source metadata proof and destination finalization/precondition fields.
- TDD evidence: endpoint-work processor and recovery tests were added before production code and initially failed until `EndpointWorkService` and `EndpointWorkRecoveryService` were implemented. Service topology tests were updated to require endpoint-work runner composition.
- Verification:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed with 353 tests.
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false` passed with 116 tests and 1 skipped performance test.
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false` passed with 59 tests.
  - `dotnet build AegisSync.slnx -nodeReuse:false` passed with 0 warnings and 0 errors.
  - `git diff --check` passed; it emitted only CRLF normalization warnings for modified files.
- Deviations: endpoint-work request schema gained additional optional fields for source mtime proof and destination finalization/precondition proof because the existing request contract did not safely carry enough information to perform endpoint-local validation.
- New risks or open questions: no user-input questions. Endpoint-work progress currently records running progress and terminal results, but it does not yet stream fine-grained byte progress during the source copy or destination hash.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 5 because verification passed and there is no concrete decision point.
- Next recommended stage: Stage 5 - Make Endpoint-Symmetric Execution Primary In The Orchestrator Service.

## Stage 5 - Make Endpoint-Symmetric Execution Primary In The Orchestrator Service

Stage type: Implementation / Runtime Topology
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: This flips the primary service-host execution path. Stop for review and test evidence before documentation claims it is default.

Runner may continue automatically after this stage:
- No.

Goal:

Wire the orchestrator service to use `EndpointCoordinatedStagedExecutor` with the file-based endpoint execution client when both FIREBIRD and AEGIS endpoint job roots are configured.

Concrete implementation steps:

1. Update service composition in `src/AegisSync.Service/Program.cs`.
   - If endpoint job-root map contains both source and destination endpoint roots, compose:
     - `FileEndpointExecutionWorkClient`;
     - `EndpointCoordinatedStagedExecutor`;
     - `ResumableStagedExecutor`.
   - Ensure the final registered executor still exposes endpoint-preconditioned execution through the wrapper.
   - If only compatibility `--endpoint-jobs` is configured, compose the existing `StagedTransferExecutor` path.
   - Print a clear startup line:
     - endpoint-symmetric primary execution active; or
     - compatibility staged execution active.
2. Update `MasterPlanSubmissionService` wiring only as needed.
   - It should not know which executor is primary beyond the existing `IEndpointPreconditionedStagedPlanExecutor` check.
3. Update recovery wiring.
   - When endpoint-symmetric execution is active, recovery uses the endpoint job-root map for reconciliation and endpoint dispatch.
   - Preserve single-root compatibility recovery for old staged execution.
4. Update service characterization tests.
   - Assert endpoint-symmetric executor is composed when both roots are configured.
   - Assert compatibility executor is still composed when only `--endpoint-jobs` is configured.
5. Add an integration-style service test if practical:
   - start or compose orchestrator plus fake endpoint work roots;
   - submit a simple copy plan;
   - simulate endpoint work processing or run endpoint-work service directly;
   - assert report topology is endpoint-coordinated.

Behavior-preserving outcome:
- Existing compatibility mode remains available.
- Default local full-stack launch becomes endpoint-symmetric.
- Submit path still blocks before execution when safety proof fails.

Verification:

```powershell
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -nodeReuse:false
git diff --check
```

Risks:
- The primary path can hang if endpoint-work result polling and endpoint runner naming do not line up exactly.
- Recovery can be wrong if endpoint job-root map differs between submit and restart.

Rollback point:
- Switch service composition back to compatibility executor while keeping endpoint-work implementation available.

Completion log:
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
  - `src/AegisSync.Service/Program.cs`
  - `src/AegisSync.Service/Roles/MasterHostedService.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/FileEndpointExecutionWorkClientTests.cs`
  - `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
- Implementation summary: the orchestrator/master service now composes `FileEndpointExecutionWorkClient` plus `EndpointCoordinatedStagedExecutor` as the primary executor when both configured endpoint roots (`firebird` and `aegis`) exist. If that mapping is incomplete, the service keeps compatibility staged execution only when the legacy `--endpoint-jobs` root exists; otherwise startup fails with a clear configuration error. Master startup now prints the execution mode and recovery reconciles across configured endpoint roots. The file endpoint work client now treats existing incoming, working, completed, and failed endpoint-work artifacts as durable evidence and avoids overwriting/requeueing deterministic operation IDs after restart.
- TDD evidence: an Infrastructure regression test first proved duplicate endpoint-work submission could overwrite an existing terminal result, then production publishing was made idempotent. Service topology tests were updated to require endpoint-symmetric primary composition and compatibility staged execution to remain present.
- Verification:
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false` passed with 59 tests.
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed with 353 tests.
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false` passed with 117 tests and 1 skipped performance test.
  - `dotnet build AegisSync.slnx -nodeReuse:false` passed with 0 warnings and 0 errors.
  - `git diff --check` passed; it emitted only CRLF normalization warnings for modified files.
- Deviations: added idempotent publish behavior in the file endpoint work client because deterministic endpoint operation IDs are reused during recovery and must not create duplicate endpoint work after restart.
- New risks or open questions: no user-input questions. The legacy singular `EndpointJobsFolder` still exists and may point at a compatibility placeholder when endpoint-symmetric execution is active; Stage 6 will make health/UI reporting more explicit.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 6 because verification passed and there is no concrete decision point.
- Next recommended stage: Stage 6 - UI, Health, Progress, Reports, And Setup Display Alignment.

## Stage 6 - UI, Health, Progress, Reports, And Setup Display Alignment

Stage type: Implementation / UI Boundary
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue automatically if wording is factual, restrained, and tests pass. Stop if UI needs a product decision.

Runner may continue automatically after this stage:
- Yes, if no product wording decision is needed.

Goal:

Make the observable runtime surfaces honestly show endpoint-symmetric execution without making the UI own backend work.

Concrete implementation steps:

1. Update health DTOs and HTTP responses to include endpoint job-root mapping and execution mode.
2. Update `SettingsViewModel` and runtime details display:
   - show orchestrator execution mode;
   - show FIREBIRD endpoint jobs root;
   - show AEGIS endpoint jobs root;
   - keep compatibility endpoint jobs display if compatibility mode is active.
3. Update setup cleanup display to list both endpoint job roots when configured.
4. Update report topology projection only if needed.
   - Endpoint-coordinated reports should identify source and destination endpoint IDs from action event details.
   - Compatibility reports should remain distinguishable.
5. Confirm WPF does not infer throughput by parsing endpoint messages.

Tests to add/update:

- Service HTTP contract tests for health fields.
- Presentation tests for runtime details mapping.
- ReportBuilder tests for endpoint-coordinated versus compatibility topology.
- WPF tests only if bindings or visual surfaces change.

Behavior-preserving outcome:
- UI remains a control/observation surface.
- Users can tell whether endpoint-symmetric or compatibility execution is active.

Verification:

```powershell
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
git diff --check
```

Risks:
- UI wording can accidentally imply that endpoints are commanded directly by WPF.
- Compatibility-mode users still need useful runtime details.

Rollback point:
- Revert display changes; service execution remains controlled by Stage 5.

Completion log:
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Application/Ports/IMasterControlClient.cs`
  - `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
  - `src/AegisSync.Presentation/ViewModels/SettingsViewModel.cs`
  - `src/AegisSync.Presentation.Wpf/RuntimeDetailsWindow.xaml`
  - `tests/AegisSync.Service.Tests/MasterHttpContractTests.cs`
  - `tests/AegisSync.Service.Tests/MasterHttpHostFixture.cs`
  - `tests/AegisSync.Presentation.Tests/SettingsViewModelTests.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/AegisSyncProcessHarness.cs`
- Implementation summary: health now reports an explicit `ExecutionMode` (`EndpointSymmetric` or `CompatibilityStaged`) alongside the endpoint job-root map. Settings/runtime details display a formatted execution mode and root map, and the endpoint equivalent launch command lists one endpoint service command per configured endpoint root. The WPF smoke-test harness now launches the service host from the service project output so full UI smoke tests can run against the service with its own dependency set.
- TDD evidence: Service health and Settings ViewModel tests were updated to require execution mode and endpoint root display before verification. The WPF smoke test exposed a harness packaging issue, which was fixed by using the service project output for service process startup.
- Verification:
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false` passed with 59 tests.
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false` passed with 210 tests.
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS` passed with 5 tests.
  - `dotnet build AegisSync.slnx -nodeReuse:false` passed with 0 warnings and 0 errors.
  - `git diff --check` passed; it emitted only CRLF normalization warnings for modified files.
- Deviations: fixed the WPF smoke-test harness service path after the full smoke tests failed before UI execution because the service apphost was launched from an incomplete test output folder.
- New risks or open questions: no user-input questions. The New Job wizard still submits the singular endpoint jobs folder for compatibility; endpoint-symmetric routing is determined by the orchestrator service composition.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 7 because verification passed and there is no concrete decision point.
- Next recommended stage: Stage 7 - Documentation Refresh.

## Stage 7 - Documentation Refresh

Stage type: Documentation
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if docs uncover a contradiction requiring a product/architecture decision.

Runner may continue automatically after this stage:
- Yes, if docs align with implemented behavior.

Goal:

Bring formal docs and AI context into agreement with the actual endpoint-symmetric primary path.

Concrete documentation updates:

1. `README.md`
   - Fix current-status wording so it no longer overstates or understates endpoint-symmetric execution.
   - Say clearly when compatibility staged execution remains available.
2. `docs/PROJECT-GUIDE.md`
   - Update "Still not implemented" list.
   - Update runtime topology and local launch guidance.
3. `docs/AegisSync-SystemArchitecture.md`
   - Update transfer lifecycle to describe endpoint-work primary path and ready-marker compatibility path.
   - Include durable dispatch proof in recovery description.
4. `docs/AegisSync-CliReference.md`
   - Document new service options/config for endpoint job-root mapping.
   - Keep existing compatibility command descriptions.
5. `.agents/context/architecture.md`
   - Update current topology implementation notes.
6. `.agents/context/progress.md`
   - Move endpoint-symmetric execution integration out of "not yet implemented" once Stage 5 is verified.
7. `.agents/context/HANDOFF.md`
   - Update next recommended focus and must-read files.

Verification:

```powershell
rg -n "endpoint-symmetric|compatibility staged|ready marker|endpoint job-root|EndpointJobsFolder|master compatibility" README.md docs .agents\context
git diff --check
```

Behavior-preserving outcome:
- Docs describe the real implementation, not aspirational architecture.

Risks:
- Docs may accidentally claim ready-marker compatibility is removed.

Rollback point:
- Revert docs only.

Completion log:
- Completed on 2026-06-04.
- Files changed:
  - `README.md`
  - `docs/PROJECT-GUIDE.md`
  - `docs/AegisSync-SystemArchitecture.md`
  - `docs/AegisSync-CliReference.md`
  - `docs/AegisSync-Design.md`
  - `docs/AegisSync-Requirements.md`
  - `docs/AegisSync-SafetyRequirements.md`
  - `docs/AegisSync-BusinessRules.md`
  - `docs/AegisSync-ImplementationPlan.md`
  - `.agents/context/architecture.md`
  - `.agents/context/decisions.md`
  - `.agents/context/progress.md`
  - `.agents/context/HANDOFF.md`
- Documentation summary: updated current-status, topology, safety, CLI, and AI-context wording so endpoint-symmetric service-host execution is described as primary when both `firebird` and `aegis` endpoint job roots are configured, while ready-marker staged execution remains a compatibility path. Documentation now distinguishes compatibility ready-marker authorization from signed endpoint-work authorization and result evidence.
- Verification:
  - `rg -n "service host still composes|primary submit path still|Full default use|still composes the compatibility|still uses the compatibility|currently retains the compatibility|not implemented.*endpoint-symmetric|Endpoint-symmetric execution contracts and focused tests exist|Staged payloads are not trusted until|process staged payloads without ready markers" README.md docs .agents\context` returned no matches.
  - `rg -n "endpoint-symmetric|compatibility staged|ready marker|endpoint job-root|EndpointJobsFolder|master compatibility" README.md docs .agents\context` returned expected current, compatibility, and historical references.
  - `git diff --check` passed; it emitted only CRLF normalization warnings for modified files.
- Deviations: refreshed additional formal docs and context files beyond the minimum list because the terminology updates touched safety and requirements language.
- New risks or open questions: no user-input questions.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 8 because docs align with implemented behavior and there is no concrete decision point.
- Next recommended stage: Stage 8 - Focused Code Review.

## Stage 8 - Focused Code Review

Stage type: Review
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: Safety-sensitive endpoint execution and recovery changes require review before closing the plan.

Runner may continue automatically after this stage:
- No.

Goal:

Run `.agents/skills/code-review/SKILL.md` over the completed implementation, prioritizing data loss, false verification, endpoint trust, recovery, and compatibility regressions.

Review focus:

- Endpoint work authorization happens before endpoint-local I/O.
- Restricted path policy applies before destination I/O.
- Source work cannot stage from drifted source metadata/checksum.
- Destination finalization cannot occur before checksum verification succeeds.
- Failed or mismatched payloads produce durable evidence.
- Recovery cannot dispatch endpoint work without durable proof.
- Compatibility ready-marker execution still works.
- WPF does not perform backend execution.
- No dependency-direction regression.

Verification recommended before review:

```powershell
dotnet test AegisSync.slnx -nodeReuse:false
git diff --check
```

Completion log:
- Completed on 2026-06-04.
- Files changed during review fixes:
  - `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
  - `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/StagedTransferEndToEndTests.cs`
- Review summary: focused code review covered endpoint-work authorization, endpoint-local path checks, source metadata/checksum proof, destination checksum/finalization gates, failed payload evidence, durable dispatch proof recovery, compatibility ready-marker behavior, WPF boundary preservation, and changed tests.
- Findings and fixes:
  - Fixed a source-transfer endpoint-work safety gap: source work validated the source path but did not require/validate that the staged payload path lived under the destination-volume staging root derived from the final destination. Source-transfer endpoint-work requests now require `DestinationPath`, and `EndpointWorkService` rejects staged payload paths outside that expected staging root before copying.
  - Fixed a flaky compatibility staged-transfer test: the test corrupted a staged payload after the ready marker had already been published while an endpoint runner was draining concurrently, so the endpoint could finalize before corruption. The test now processes exactly one marker synchronously after the corruption hook, preserving the intended ordering.
- Verification:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false` passed with 354 tests.
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false` passed with 81 tests.
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --filter "FullyQualifiedName~StagedTransferEndToEndTests.RealFS_PartialFailure_HashMismatchAndAllowlistRejection_Contained" -nodeReuse:false` passed with 1 test.
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false` passed with 117 tests and 1 skipped performance test.
  - `dotnet test AegisSync.slnx -nodeReuse:false` passed with Domain 81, Application 354, Infrastructure 117 plus 1 skipped performance test, Presentation 210, WPF 3 plus 2 skipped UI-smoke tests, and Service 59.
  - `git diff --check` passed; it emitted only CRLF normalization warnings for modified files.
- Deviations: entered narrow fix mode during code review because the review found a concrete safety invariant violation and the user had asked the runner to continue until a real decision point.
- New risks or open questions: no user-input questions. Future bounded/parallel execution should revisit the file endpoint work client's in-memory operation map and synchronization assumptions.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 9 because review findings were fixed and verification passed.
- Next recommended stage: Stage 9 - Architecture Review And Plan Closure.

## Stage 9 - Architecture Review And Plan Closure

Stage type: Review / Closure
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: This is plan closure.

Runner may continue automatically after this stage:
- No.

Goal:

Run `.agents/skills/architecture-review/SKILL.md` on the final topology and decide whether the plan can move to completed.

Review focus:

- Project references and layer boundaries remain correct.
- Orchestrator is the primary policy/control role.
- Endpoints own endpoint-local work only.
- File-based endpoint work artifacts are coherent and inspectable.
- Ready-marker path is clearly compatibility, not confused with the primary path.
- Master names remain only where they are accepted compatibility aliases or explicitly deferred naming debt.
- Documentation and code agree about current runtime topology.

Verification:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
git status --short --untracked-files=all
```

Closure steps:

1. If review passes, update this plan completion log.
2. Move this file from `.agents/implementation-plans/active/` to `.agents/implementation-plans/completed/`.
3. Summarize remaining follow-up work, if any.

Completion log:
- Completed on 2026-06-04.
- Architecture verdict: Pass. The solution is now architecturally coherent for the intended Orchestrator + two Endpoint primary path.
- Architecture strengths:
  - Project references still preserve the intended dependency direction: Domain has no project dependencies, Application depends on Domain, Infrastructure depends on Application + Domain, Presentation depends on Application + Domain, and executable hosts compose the concrete implementations.
  - Service-host composition now makes endpoint-symmetric execution primary when both endpoint roots are configured, while compatibility ready-marker execution remains explicit and bounded.
  - The Orchestrator owns policy, safety gates, durable job state, recovery, and reporting; endpoint services own endpoint-local authorization, path checks, source work, destination verification/finalization, failed payload evidence, and endpoint-work result artifacts.
  - Durable endpoint-work requests/results and dispatch proof are inspectable JSON artifacts, and recovery fails closed rather than inventing missing endpoint proof.
  - WPF remains a control and observation surface through Application/HTTP contracts; it does not coordinate endpoint execution directly.
  - Documentation and AI context now agree with the implemented runtime topology.
- Findings:
  - No blocking architecture findings.
  - Non-blocking follow-up: future bounded/parallel endpoint execution should revisit `FileEndpointExecutionWorkClient`'s in-memory operation map and synchronization assumptions before multiple actions can run concurrently.
  - Non-blocking follow-up: `master` names remain in accepted compatibility aliases and class names. This is documented debt, not a current boundary violation.
  - Non-blocking follow-up: the New Job wizard still carries the singular compatibility endpoint jobs folder in its submit surface while service composition determines endpoint-symmetric routing. Runtime display now makes the active mode clear; a later UI/config cleanup can remove the compatibility bias when aliases are retired.
- Verification:
  - `rg -n "<ProjectReference|<TargetFramework|<UseWPF|<Nullable" src tests -g "*.csproj"` confirmed project-reference direction matches the layered architecture rules.
  - `rg -n "using AegisSync\.Infrastructure|using AegisSync\.Presentation|using System\.Text\.Json|File\.|Directory\.|Path\.|Json|Wpf|Windows" src\AegisSync.Domain src\AegisSync.Application` found no Domain infrastructure/UI dependencies; Application path usage remains in Application-owned path policy, staging, and artifact-layout abstractions.
  - `dotnet build AegisSync.slnx -nodeReuse:false` passed with 0 warnings and 0 errors.
  - `dotnet test AegisSync.slnx -nodeReuse:false` passed with Domain 81, Application 354, Infrastructure 117 plus 1 skipped performance test, Presentation 210, WPF 3 plus 2 skipped UI-smoke tests, and Service 59.
  - `git diff --check` passed; it emitted only CRLF normalization warnings for modified files.
- Deviations: during Stage 8 review, fixed one endpoint-work safety invariant and one compatibility test race before Stage 9 closure.
- New risks or open questions: no user-input questions.
- End-of-stage user action classification: No blocking user action. Plan is ready to move from active to completed.

## Overall Verification Strategy

Run focused tests after each stage and full solution tests before closure:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
dotnet test AegisSync.slnx -nodeReuse:false
git diff --check
```

If UI tests are skipped because the app/service process or environment is unavailable, record that explicitly.

## Open Questions

None requiring user input before implementation.

The plan makes these engineering choices:

- keep ready-marker staged execution as compatibility;
- use file-based endpoint work artifacts for the new primary path;
- require durable endpoint-dispatch proof for recovery;
- expose endpoint job roots by endpoint ID;
- continue preserving `master` aliases until a later cleanup plan.

If implementation reveals a concrete contradiction in these choices, stop and surface the decision point.

## Completion Log

- 2026-06-04: Plan created from architecture-review findings after completing the Orchestrator + two Endpoint topology refactor. Active folder was empty at creation time.
