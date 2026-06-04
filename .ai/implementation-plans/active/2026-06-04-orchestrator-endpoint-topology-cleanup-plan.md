# No-Compatibility Orchestrator + Endpoint Topology Cleanup Implementation Plan

> Runner instruction: use `.ai/skills/plan-runner.md` to implement this plan stage by stage.
> This plan intentionally removes transitional compatibility. Do not stop for approval merely
> because a stage changes public compatibility behavior already decided in this plan. Stop only for
> a genuine product/safety decision, a material contradiction in the code, unresolved review
> findings, or an environment/access blocker.
> Do not pause for acknowledgements, progress check-ins, or non-blocking review summaries. If a stage
> says the runner may continue automatically and verification passes, continue.

Status: Active
Created: 2026-06-04
Last updated: 2026-06-04
Owner/context: AegisSync whole-solution topology cleanup after endpoint-symmetric execution became primary
Plan file: `.ai/implementation-plans/active/2026-06-04-orchestrator-endpoint-topology-cleanup-plan.md`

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
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-QualityRequirements.md`
- `docs/AegisSync-BusinessRules.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- `.ai/context/HANDOFF.md`
- `.ai/standards/architecture-principles.md`
- `.ai/standards/coding-standards.md`
- `.ai/standards/service-and-job-design.md`
- `.ai/standards/persistence-and-artifacts.md`
- `.ai/standards/ui-mechanics.md`
- `.ai/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`
- `.ai/implementation-plans/completed/2026-06-04-endpoint-symmetric-execution-primary-path-plan.md`

Related skills:
- `refactor-planning`
- `plan-runner`
- `code-review`
- `architecture-review`
- `documentation-refresh`

## Refactor Verdict

Justified.

AegisSync now has the primary architectural pieces for:

```text
UI -> Orchestrator -> Endpoint(FIREBIRD)
                  -> Endpoint(AEGIS)
```

The remaining complexity is mostly transitional debt left in place by the previous plans:

- `master` aliases and class names survive in public options, CLI commands, HTTP/client names, DTOs,
  service hosted-service names, tests, docs, and context.
- The old ready-marker staged protocol remains as a compatibility executor and endpoint processing loop.
- The orchestrator still accepts a singular endpoint job root as compatibility fallback, even though the
  real topology needs endpoint-id-to-job-root routing.
- The endpoint host still composes both endpoint-work and ready-marker processors.
- Setup cleanup, reports, health, WPF runtime display, tests, and docs still describe both the new
  endpoint-work path and the old compatibility path.

Because the user has explicitly stated that compatibility is not required and no durable old jobs,
ready-marker artifacts, master aliases, or singular endpoint-job assumptions must be preserved, this
cleanup can remove the old paths outright instead of adding more adapters.

## Goal

Simplify the entire solution around the real topology:

```text
WPF/UI
  controls and observes only
        |
        v
Orchestrator
  owns policy, profiles, preparation coordination, plan review, safety gates,
  durable jobs, endpoint coordination, recovery, progress, reports, setup cleanup
        |
        +--> Endpoint firebird
        |      owns FIREBIRD-local stats, enumeration, hashing, source proof,
        |      source staging work, endpoint-local result/progress artifacts
        |
        +--> Endpoint aegis
               owns AEGIS-local stats, enumeration, hashing, destination verification,
               finalization, failed payload evidence, endpoint-local result/progress artifacts
```

The end state should have one primary execution/preparation model:

- file-based endpoint-work requests, progress, and result artifacts;
- endpoint roots addressed by endpoint id;
- signed trusted-orchestrator endpoint-work authorization;
- endpoint-local path policy, checksum verification, finalization, failed payload handling;
- orchestrator-owned policy, safety, scheduling, job state, recovery, progress, and reporting.

## Non-goals

- Do not add endpoint HTTP/HTTPS transport.
- Do not add arbitrary remote command execution.
- Do not implement bounded concurrent execution, right-to-left sync, two-way sync, delete actions,
  quarantine/rename-incoming, baseline state, or scheduler hardening in this cleanup.
- Do not redesign WPF interaction flows beyond removing compatibility display/option debt.
- Do not change compare semantics. Fast compare remains size plus modified timestamp; checksum compare
  remains content checksum.
- Do not weaken suspicious-plan gates, destination-space gates, endpoint authorization, optional path
  restrictions, checksum verification, finalization preconditions, failed payload evidence, or recovery.
- Do not preserve compatibility with old job schemas, old ready-marker artifacts, old staged CLI flows,
  old `master` aliases, or singular orchestrator endpoint-jobs configuration.

## Durable Decisions For This Plan

These are resolved engineering/product decisions. The runner should not ask the user to confirm them.

- Remove `--role master`. The only service roles are `orchestrator` and `endpoint`.
- Remove `--master-url` from WPF. The UI uses `--orchestrator-url`.
- Remove `aegissync master ...`.
- Remove ready-marker staged execution from CLI, Application, Infrastructure, endpoint service, tests,
  docs, and setup cleanup language.
- Remove `execute --mode staged`. Keep `execute --mode local` only as an explicit single-process
  diagnostic/dev engine command if it remains useful and does not imply the production topology.
- Remove singular orchestrator `--endpoint-jobs` / `EndpointJobsFolder` fallback. The orchestrator uses
  endpoint-id mappings such as `--endpoint-job-root firebird=<path>` and
  `--endpoint-job-root aegis=<path>`.
- Keep endpoint role `--jobs <folder>` because each endpoint process has one local endpoint-work root.
- Rename `--master-id` / `MasterId` to `--orchestrator-id` / `OrchestratorId`. In endpoint role, the same
  option means the trusted orchestrator identity. Remove ready-marker-specific `ReadyMarkerSigningEnabled`.
- Remove old artifact compatibility/migration tests. Bumping schemas or dropping old fields is allowed.
- Preserve destination-volume staging. Only the ready-marker compatibility protocol is removed; staging
  remains a safety mechanism for endpoint-work execution.
- Prefer clear Orchestrator and Endpoint terminology in source, docs, tests, context, and standards.

## Assumptions Verified During Planning

- `.ai/implementation-plans/active/` was empty before this plan was created.
- `git status --short --untracked-files=all` was clean before this plan file was added.
- `AegisSync.Service` still accepts `--role master` and composes a compatibility staged executor when
  singular endpoint jobs are configured.
- `AegisSync.Service` composes both ready-marker endpoint processing and endpoint-work processing.
- `IMasterControlClient.cs` contains the real `IOrchestratorControlClient`, a compatibility
  `IMasterControlClient`, `MasterHealth`, singular `EndpointJobsFolder`, `MasterHttpUrl`, and
  submit DTOs that still carry `EndpointJobsFolder`.
- `MasterPlanSubmissionService` and `MasterHostedService` are still master-named even though they own
  orchestrator behavior.
- `MasterStagingService.ResolveStagingRoot(...)` is still used by endpoint-work code as a destination
  staging-root helper, so that helper must be renamed/extracted before deleting the ready-marker staging
  service.
- The completed topology and endpoint-symmetric primary-path plans intentionally retained compatibility;
  this plan is the explicit follow-up that removes it.

## Current Transitional Debt Inventory

### Public/service naming debt

- `src/AegisSync.Service/Program.cs`
  - usage text includes `--role master`;
  - `role switch` routes `"orchestrator" or "master"` to `RunMasterAsync`;
  - options include `--endpoint-jobs`, `--master-id`, master wording, and ready-marker signing text;
  - unknown-role message lists `master`;
  - `ServiceHostConfig` has `EndpointJobs` and `MasterId`;
  - health/config/service command-line fields still expose master compatibility values.
- `src/AegisSync.Service/Roles/OrchestratorHostedService.cs`
  - wraps `MasterHostedService` and stores a `CompatibilityRole`.
- `src/AegisSync.Service/Roles/MasterHostedService.cs`
  - owns orchestrator submit processing but logs as master and carries compatibility execution-mode logic.
- `src/AegisSync.Service/Http/Master*.cs`
  - HTTP endpoint classes are master-named even though the routes are UI-to-orchestrator control routes.

### Application contract debt

- `src/AegisSync.Application/Ports/IMasterControlClient.cs`
  - keeps `IMasterControlClient`;
  - `MasterHealth` should become `OrchestratorHealth`;
  - health fields include `ReadyMarkerSigningEnabled`, `MasterId`, `MasterHttpUrl`,
    `EndpointJobsFolder`;
  - submit/group DTOs carry singular endpoint job folders.
- `src/AegisSync.Application/Models/MasterPlanSubmissionRequest.cs`
- `src/AegisSync.Application/Models/MasterPlanSubmissionResult.cs`
- `src/AegisSync.Application/Services/MasterPlanSubmissionService.cs`
- `src/AegisSync.Application/Services/MasterJobRecoveryService.cs`
- `src/AegisSync.Application/Services/MasterJobReconciliationService.cs`
- `src/AegisSync.Application/Services/MasterStagingService.cs`
- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- `src/AegisSync.Application/Services/StagedTransferExecutorOptions.cs`
- `src/AegisSync.Application/Services/ReadyMarkerTrust.cs`

### Ready-marker compatibility stack

- `src/AegisSync.Domain/Endpoint/ReadyMarker.cs`
- `src/AegisSync.Application/Ports/IReadyMarkerReader.cs`
- `src/AegisSync.Application/Ports/IReadyMarkerWriter.cs`
- ready-marker trust interfaces/services;
- `EndpointService`, `EndpointRunner`, and `EndpointRecoveryService`;
- `JsonReadyMarkerReader`, `JsonReadyMarkerWriter`, `HmacReadyMarkerTrustService`;
- ready-marker CLI commands and tests;
- docs and standards that still treat ready markers as active protocol.

### Endpoint-work path to preserve

- `EndpointWorkContracts`
- `EndpointWorkService`
- `EndpointWorkRunner`
- `EndpointWorkRecoveryService`
- `EndpointWorkTrust`
- `IEndpointWorkArtifactStore`
- `IEndpointExecutionWorkClient`
- `JsonEndpointWorkArtifactStore`
- `FileEndpointExecutionWorkClient`
- `HmacEndpointWorkTrustService`
- `EndpointCoordinatedStagedExecutor` or its renamed equivalent
- `EndpointJobRootMap`

These are the primary path. They may be renamed/refined, but they must not be deleted as compatibility.

### CLI debt

- `src/AegisSync.Cli/Program.cs` still wires ready-marker reader/writer/result store, staged executor,
  `OrchestratorCommand`, `MasterCommand`, and endpoint ready-marker commands.
- `src/AegisSync.Cli/Commands/MasterCommand.cs`
- `src/AegisSync.Cli/Commands/MasterStageFileCommand.cs`
- `src/AegisSync.Cli/Commands/MasterReadResultCommand.cs`
- `src/AegisSync.Cli/Commands/OrchestratorCommand.cs` currently hosts old ready-marker stage/read helpers.
- `src/AegisSync.Cli/Commands/ReadyMarkerTrustCommandOptions.cs`

### Documentation/context debt

- `README.md`, `docs/AegisSync-CliReference.md`, `docs/AegisSync-SystemArchitecture.md`,
  `docs/PROJECT-GUIDE.md`, `.ai/context/*`, and `.ai/standards/*` still describe compatibility
  aliases, ready markers, singular endpoint jobs, or master-named compatibility surfaces.

### Test debt

- Tests preserve master compatibility, ready-marker contracts, old staged CLI flows, singular endpoint
  jobs, and compatibility report projections. These tests should be removed or rewritten around the
  no-compatibility topology.

## Desired End State

- No user-facing `master` role, command, option, WPF startup alias, or docs guidance.
- No source-level `IMasterControlClient`, `MasterHealth`, `MasterHostedService`,
  `MasterPlanSubmissionService`, `MasterPlanSubmissionRequest`, or `MasterPlanSubmissionResult`.
- No ready-marker protocol types, readers, writers, trust service, endpoint runner, endpoint recovery, CLI
  helper, staged executor, or tests.
- No orchestrator-side singular endpoint job root in submit DTOs, health DTOs, job group DTOs, service
  config, WPF runtime display, setup cleanup preview, or docs.
- Orchestrator startup either has valid endpoint job roots for `firebird` and `aegis` or fails clearly.
- Endpoint service startup drains endpoint-work only.
- Endpoint-work trust uses orchestrator identity naming.
- Same-volume staging remains under a neutral helper such as `DestinationVolumeStagingPaths` or
  `EndpointStagingPathResolver`.
- Setup cleanup previews and clears endpoint-work roots and orchestrator job/scratch/submit/profile data
  without referring to ready markers.
- Docs and `.ai/context` describe the actual topology without compatibility caveats.

## Safety Invariants To Preserve

- UI controls and observes; it does not perform backend file I/O, hashing, transfer, verification, or
  finalization.
- Orchestrator owns sync policy, safety gates, durable jobs, endpoint coordination, recovery, progress,
  and reports.
- Endpoints own endpoint-local filesystem operations and must verify signed trusted-orchestrator
  endpoint-work authorization before local I/O.
- Optional restricted-path policy fails closed before endpoint-local source or destination I/O.
- Destination-space and suspicious-plan gates run before runnable copy work is created.
- Copy completion is not success.
- Destination finalization requires destination-local checksum match and destination precondition checks.
- Failed payloads and failed endpoint operations write durable evidence.
- Recovery must not invent endpoint success without endpoint-work result proof.
- Endpoint services must not execute arbitrary remote commands.
- Source/destination roots are never setup cleanup targets.

## Runner Decision Policy

No open user decision is known at plan creation.

The runner should decide local implementation details itself, including exact class names, file
organization, and test factoring, as long as the cleanup goal and safety invariants are preserved.

Stop and surface a decision only if:

- implementation evidence shows the no-compatibility choice would remove a currently required safety
  proof with no endpoint-work replacement;
- a user-visible behavior not covered by this plan must be removed or substantially redesigned;
- a stage cannot be verified due to environment, credentials, service account, locked files, sandbox, or
  missing SDK issues;
- code review or architecture review finds unresolved high-severity data loss, false-success,
  authorization, recovery, or layer-boundary problems.

Do not stop for:

- ordinary implementation choices such as class names, test factoring, file organization, exact helper
  names, or deletion order;
- compatibility removals already authorized by this plan;
- stage summaries where verification passed and no user decision is required;
- review stages whose findings can be fixed locally without changing product/safety policy.

When stopping, clearly state exactly what the user must decide or provide.

## Stage 0 - Runner Intake And Baseline Characterization

Stage type: Verification / Planning
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if the active plan set conflicts, the worktree has unrelated changes that affect
  this plan, or baseline assumptions are materially wrong.

Runner may continue automatically after this stage:
- Yes

Goal:

Confirm the exact current topology debt before editing source.

Concrete steps:

1. Run `git status --short --untracked-files=all`.
2. List `.ai/implementation-plans/active/` and confirm this is the only active plan unless the user
   explicitly approved another active plan.
3. Read the key files listed in the transitional debt inventory.
4. Run focused terminology/protocol scans:

   ```powershell
   rg -n "\bMaster\b|\bmaster\b|--master|master-url|master-id|IMasterControlClient|MasterHealth|MasterHostedService|MasterPlanSubmission|MasterStagingService" src tests README.md docs .ai\context .ai\standards
   rg -n "ReadyMarker|ready marker|ready-marker|IReadyMarker|JsonReadyMarker|HmacReadyMarker|StagedTransferExecutor|CompatibilityStaged|--endpoint-jobs|EndpointJobsFolder" src tests README.md docs .ai\context .ai\standards
   ```

5. Identify any user/unrelated work in files the runner must touch.
6. Run baseline tests if practical:

   ```powershell
   dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
   dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
   dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
   ```

Expected result:
- Baseline assumptions are confirmed, or deviations are recorded before implementation starts.

Rollback point:
- No source changes in this stage.

Completion log:
- Pending.

## Stage 1 - Remove Public Compatibility Options And Add No-Compatibility Expectations

Stage type: Test / Implementation
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if removing a public compatibility option exposes an unplanned product behavior.

Runner may continue automatically after this stage:
- Yes

Goal:

Make the public service, CLI, WPF startup, and health/config contracts reject compatibility naming and
require endpoint-root mappings.

Concrete implementation steps:

1. Add or update tests first where practical:
   - service parser rejects `--role master`;
   - service parser rejects/does not define orchestrator `--endpoint-jobs`;
   - service parser uses `--orchestrator-id`, not `--master-id`;
   - orchestrator startup requires endpoint roots for `firebird` and `aegis`;
   - WPF startup accepts `--orchestrator-url` and no longer accepts `--master-url`;
   - CLI root no longer exposes `master`, `orchestrator stage-file`, `orchestrator read-result`, or
     `execute --mode staged`;
   - health/config DTOs no longer expose `MasterId`, `MasterHttpUrl`,
     `ReadyMarkerSigningEnabled`, or singular `EndpointJobsFolder`.
2. Update `AegisSync.Service/Program.cs` option definitions:
   - supported roles: `orchestrator`, `endpoint`;
   - orchestrator options: `--submit-folder`, `--endpoint-job-root`, `--jobs-root`, `--http-port`,
     `--profiles-folder`, `--scratch-folder`, `--pairing-key`, `--orchestrator-id`, `--key-id`;
   - endpoint options: `--jobs`, `--endpoint-id`, `--allowlist`, `--pairing-key`,
     `--orchestrator-id`, `--key-id`;
   - remove `--endpoint-jobs`, `--master-id`, and master wording.
3. Update `ServiceHostConfig`:
   - remove `EndpointJobs` and `MasterId`;
   - add or keep `EndpointJobRoots`;
   - add `OrchestratorId`;
   - fail closed on missing required endpoint roots for orchestrator execution.
4. Update WPF command-line composition/startup option parsing and tests to remove `--master-url`.
5. Update CLI command registration to remove `master`, ready-marker orchestrator helpers, and staged mode.
6. Update public error messages and launch profiles to use Orchestrator/Endpoint terminology.

Verification:

```powershell
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
git diff --check
```

Risks:
- Parser and launch-profile changes can break service smoke tests before the internal composition is
  fully cleaned up. Keep this stage focused on public option behavior and obvious compile fixes.

Rollback point:
- Revert public parser/CLI/WPF option changes.

Completion log:
- Pending.

## Stage 2 - Replace Control DTOs, Submit DTOs, And Client Aliases

Stage type: Implementation / API cleanup
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- No

Runner may continue automatically after this stage:
- Yes

Goal:

Remove master-named Application control contracts and the singular endpoint-jobs submit surface.

Concrete implementation steps:

1. Rename `MasterHealth` to `OrchestratorHealth`.
2. Delete `IMasterControlClient`; keep only `IOrchestratorControlClient`.
3. Rename `HttpMasterControlClient` to `HttpOrchestratorControlClient`.
4. Remove singular endpoint job root fields from DTOs:
   - `SubmitDto.EndpointJobsFolder`;
   - `SubmitGroupPlanDto.EndpointJobsFolder`;
   - `JobGroupChildDto.EndpointJobsFolder`;
   - `MasterHealth.EndpointJobsFolder`;
   - any WPF/runtime details fields that project that singular root.
5. Ensure submits carry only plan/job identity, safety override, folder-pair display metadata, and
   approved plan references. Endpoint routing comes from orchestrator configuration and plan endpoint
   identities, not from the submit request.
6. Replace health fields:
   - `MasterId` -> `OrchestratorId`;
   - remove `MasterHttpUrl`;
   - remove `ReadyMarkerSigningEnabled`;
   - keep `EndpointJobRoots`;
   - keep `ExecutionMode` only if it reports a single primary value such as `EndpointWork`.
7. Update Presentation, WPF composition, tests, fakes, and service HTTP responses to the renamed
   contract.

Verification:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
git diff --check
```

Risks:
- Broad DTO renaming can cause noisy test updates. Keep semantic changes limited to removing the
  compatibility fields.

Rollback point:
- Revert contract renames and DTO field removals.

Completion log:
- Pending.

## Stage 3 - Make Orchestrator Composition Endpoint-Root-Map Only

Stage type: Implementation / Service composition
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if endpoint-root-map-only composition cannot preserve endpoint authorization,
  destination-space proof, or recovery.

Runner may continue automatically after this stage:
- Yes

Goal:

Remove the compatibility execution branch and compose endpoint-work execution as the only orchestrator
submit path.

Concrete implementation steps:

1. Rename `RunMasterAsync` to `RunOrchestratorAsync`.
2. Replace `MasterServiceOptions` with `OrchestratorServiceOptions` carrying:
   - `SubmitFolder`;
   - `JobsRoot`;
   - `EndpointJobRoots`;
   - `ServiceConfigPath`;
   - `ServiceCommandLine`;
   - `OrchestratorHttpUrl` if needed;
   - `ProfilesFolder`;
   - `ScratchFolder`;
   - `OrchestratorId`;
   - `KeyId`.
3. Remove `EndpointSymmetricExecutionActive`, `EndpointJobsFolder`, and compatibility execution-mode
   calculation.
4. Require `EndpointJobRootMap` to contain both default endpoint identities used by the executor
   (`firebird` and `aegis`) before startup can process jobs.
5. Compose only:
   - `FileEndpointExecutionWorkClient`;
   - `JsonEndpointWorkArtifactStore`;
   - `HmacEndpointWorkTrustService`;
   - endpoint-coordinated plan executor;
   - `ResumableStagedExecutor` only if still useful and terminology is clarified.
6. Remove `JsonReadyMarkerWriter`, `JsonReadyMarkerReader`, `JsonEndpointResultReader` if they are only
   used by the compatibility branch.
7. Ensure destination-space proof and suspicious-plan proof are still written before endpoint work is
   dispatched.
8. Update setup-data ownership marker creation to mark each endpoint-work root from the endpoint root
   map; do not create a singular compatibility endpoint-jobs root.
9. Update launch settings and service endpoint helper launch profiles to start:
   - orchestrator;
   - endpoint `firebird`;
   - endpoint `aegis`.

Verification:

```powershell
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -nodeReuse:false
git diff --check
```

Risks:
- Removing the fallback can expose hidden tests that relied on singular endpoint jobs. Update them to
  endpoint root maps rather than adding an adapter.

Rollback point:
- Reintroduce endpoint-root-map-only composition from the previous commit boundary, not the old
  compatibility fallback.

Completion log:
- Pending.

## Stage 4 - Rename Orchestrator Internals And HTTP Endpoint Classes

Stage type: Implementation / Naming cleanup
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- No

Runner may continue automatically after this stage:
- Yes

Goal:

Remove master terminology from the orchestrator implementation where the behavior is still needed.

Concrete implementation steps:

1. Rename Application models:
   - `MasterPlanSubmissionRequest` -> `OrchestratorPlanSubmissionRequest`;
   - `MasterPlanSubmissionResult` -> `OrchestratorPlanSubmissionResult`.
2. Rename Application services:
   - `MasterPlanSubmissionService` -> `OrchestratorPlanSubmissionService`;
   - `MasterJobRecoveryService` / current orchestrator recovery naming to one consistent
     `OrchestratorJobRecoveryService`;
   - `MasterJobReconciliationService` / current orchestrator reconciliation naming to one consistent
     `OrchestratorJobReconciliationService`;
   - remove or rename `MasterStagingService` after extracting the staging-root helper in Stage 5.
3. Rename service hosted-service classes:
   - `MasterHostedService` -> a clear orchestrator name such as `OrchestratorSubmitHostedService` or
     `OrchestratorJobHostedService`;
   - delete the wrapper-only `OrchestratorHostedService` if it no longer adds value.
4. Rename HTTP endpoint classes:
   - `MasterHttpEndpoints` -> `OrchestratorHttpEndpoints`;
   - `MasterEngineEndpoints` -> `OrchestratorEngineEndpoints`;
   - `MasterSetupEndpoints` -> `OrchestratorSetupEndpoints`;
   - `MasterConfigurationEndpoints` -> `OrchestratorConfigurationEndpoints`.
   Public HTTP route paths such as `/jobs`, `/health`, `/scan`, `/plan`, `/profiles`, and
   `/wizard/tasks` can remain unchanged because they are not master-specific.
5. Rename tests, fixtures, and fakes from master to orchestrator where the tested behavior remains.
6. Update log prefixes from `[master]` to `[orchestrator]`.

Verification:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
rg -n "\bMaster\b|\bmaster\b|IMasterControlClient|MasterHealth|MasterHostedService|MasterPlanSubmission|MasterHttp" src tests
git diff --check
```

Expected scan result:
- No master terms in active source/tests except historical comments that the runner intentionally keeps
  and documents. Prefer removing or rewriting historical comments in this cleanup.

Risks:
- Large renames can mask behavior changes. Keep each rename mechanical and verify frequently.

Rollback point:
- Revert the mechanical rename stage.

Completion log:
- Pending.

## Stage 5 - Extract Staging Helpers And Remove Ready-Marker Protocol

Stage type: Implementation / Safety cleanup
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if ready-marker removal would leave endpoint-work without required staging-root or
  checksum/finalization safety.

Runner may continue automatically after this stage:
- Yes

Goal:

Delete the old ready-marker staged protocol while preserving destination-volume staging safety for
endpoint-work.

Concrete implementation steps:

1. Extract/rename `MasterStagingService.ResolveStagingRoot(...)` to a neutral Application-owned helper,
   for example:
   - `DestinationVolumeStagingPaths.ResolveStagingRoot(string finalDestinationPath)`;
   - or `EndpointStagingPathResolver.ResolveStagingRoot(...)`.
2. Update endpoint-work source and destination processors to use the neutral helper.
3. Delete or retire:
   - `MasterStagingService`;
   - `StagedTransferExecutor`;
   - `StagedTransferExecutorOptions`;
   - `ReadyMarkerTrust`;
   - `IReadyMarkerReader`;
   - `IReadyMarkerWriter`;
   - `ReadyMarker`;
   - `JsonReadyMarkerReader`;
   - `JsonReadyMarkerWriter`;
   - `HmacReadyMarkerTrustService`;
   - any ready-marker-specific endpoint result reader/writer that is no longer used by endpoint-work.
4. Remove ready-marker trust options, ready-marker signature status, and ready-marker documentation from
   active code paths.
5. Remove `JobExecutionDispatchProof.CompatibilityExecutorKind` or equivalent compatibility executor
   values if they no longer have a valid use.
6. Update `ReportBuilder` and report projections to remove `CompatibilityStaged` executor/report modes.
   Endpoint-work reports should identify source/destination endpoint IDs from endpoint-work action event
   details.
7. Update setup-data cleanup preview/clear logic to recognize endpoint-work artifacts, not ready markers.
   Old ready-marker artifacts do not require migration or preservation.

Verification:

```powershell
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
rg -n "ReadyMarker|ready marker|ready-marker|IReadyMarker|JsonReadyMarker|HmacReadyMarker|StagedTransferExecutor|CompatibilityStaged" src tests
git diff --check
```

Expected scan result:
- No ready-marker compatibility stack remains in active source/tests.

Risks:
- Some old tests may have been valuable safety tests. Port the relevant safety assertion to endpoint-work
  before deleting the old ready-marker test.

Rollback point:
- Revert this stage if endpoint-work safety tests cannot be made equivalent.

Completion log:
- Pending.

## Stage 6 - Make Endpoint Host Endpoint-Work Only

Stage type: Implementation / Endpoint service
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if endpoint-work-only recovery cannot truthfully handle incoming/working artifacts.

Runner may continue automatically after this stage:
- Yes

Goal:

Make endpoint services symmetric endpoint-work processors with no ready-marker runner.

Concrete implementation steps:

1. Remove `EndpointService`, `EndpointRunner`, and `EndpointRecoveryService` from service DI and hosted
   service constructor dependencies.
2. Update `EndpointHostedService` to:
   - create path policy;
   - parse local `EndpointIdentity`;
   - run endpoint-work startup recovery;
   - run `EndpointWorkRunner` only.
3. Update console/log text:
   - "Waiting for endpoint work ..." only;
   - no "compatibility ready markers";
   - no trusted-master wording.
4. Update endpoint CLI commands:
   - either rewrite `endpoint process-once` / `endpoint run` to endpoint-work only, or remove them if
     the service host is the only intended endpoint runner;
   - if kept, use endpoint-work trust and endpoint-work artifact store.
5. Ensure endpoint-work cancellation, invalid target endpoint, untrusted request, path-policy rejection,
   source drift, checksum mismatch, destination precondition failure, failed payload move, and recovery
   behavior remain covered by tests.

Verification:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
rg -n "EndpointRunner|EndpointService\(|EndpointRecoveryService|compatibility ready|ready markers" src tests
git diff --check
```

Risks:
- Endpoint CLI tests may currently be ready-marker-specific. Replace them with endpoint-work tests only
  where the CLI surface remains useful.

Rollback point:
- Revert endpoint-host changes without reintroducing orchestrator compatibility branches.

Completion log:
- Pending.

## Stage 7 - Root-Map-Only UI, Setup Cleanup, And Runtime Display

Stage type: Implementation / UI boundary
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if a runtime display wording/product decision is genuinely needed.

Runner may continue automatically after this stage:
- Yes

Goal:

Remove singular endpoint-jobs assumptions from Presentation/WPF and setup cleanup while keeping WPF a
control/observation surface only.

Concrete implementation steps:

1. Update Settings/Runtime Details ViewModels and views to display:
   - orchestrator URL;
   - orchestrator id;
   - endpoint job roots by endpoint id;
   - execution mode as endpoint-work only, if still displayed.
2. Remove singular endpoint jobs fields from:
   - new job wizard submit flows;
   - runtime details;
   - setup cleanup preview labels;
   - equivalent launch-command generation.
3. Ensure WPF does not construct endpoint work requests, inspect endpoint folders directly, infer
   throughput from files, or own backend behavior.
4. Update setup cleanup target descriptions:
   - submit queue;
   - orchestrator jobs;
   - wizard scratch;
   - endpoint-work roots by endpoint id;
   - profiles;
   - deep verification reports.
5. Update tests for display text/projection while keeping wording factual and restrained.

Verification:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
rg -n "EndpointJobsFolder|endpoint jobs folder|singular endpoint|--endpoint-jobs|--master-url|master URL" src\AegisSync.Presentation src\AegisSync.Presentation.Wpf tests\AegisSync.Presentation.Tests tests\AegisSync.Presentation.Wpf.Tests
git diff --check
```

Risks:
- UI wording can accidentally imply that WPF commands endpoints directly. Keep the wording centered on
  orchestrator-observed endpoint roots/status.

Rollback point:
- Revert UI projection/display changes.

Completion log:
- Pending.

## Stage 8 - Prune And Rebuild Tests Around The Primary Topology

Stage type: Test cleanup / Verification
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- No

Runner may continue automatically after this stage:
- Yes

Goal:

Remove tests that preserve compatibility debt and keep/replace the safety assertions under the
endpoint-work topology.

Concrete implementation steps:

1. Delete or rewrite tests whose only purpose is old compatibility:
   - master role alias;
   - `--master-url`;
   - `aegissync master`;
   - ready-marker reader/writer/trust;
   - `StagedTransferExecutor`;
   - endpoint ready-marker runner/recovery;
   - singular `EndpointJobsFolder`;
   - compatibility report projections.
2. Rename surviving tests and fixtures from master to orchestrator.
3. Preserve endpoint safety coverage under endpoint-work:
   - signed trusted-orchestrator authorization before I/O;
   - endpoint identity mismatch rejection;
   - optional restricted path policy;
   - source metadata/checksum proof;
   - destination staged hash verification;
   - destination precondition recheck;
   - failed payload movement/evidence;
   - endpoint-work recovery;
   - orchestrator recovery with durable dispatch proof;
   - setup cleanup preview boundaries.
4. Add one or more topology characterization tests asserting the only accepted runtime shape:

   ```text
   UI -> Orchestrator -> Endpoint firebird + Endpoint aegis
   ```

5. Run a full source/test scan and make intentional exceptions explicit.

Verification:

```powershell
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|--endpoint-jobs|EndpointJobsFolder|CompatibilityStaged|StagedTransferExecutor" src tests
git diff --check
```

Risks:
- Test deletion can hide regressions. Before deleting a compatibility test, identify whether it asserted
  an invariant that must be ported to endpoint-work.

Rollback point:
- Restore a deleted test only if it covers an invariant not yet represented in endpoint-work tests.

Completion log:
- Pending.

## Stage 9 - Documentation And AI Context Refresh

Stage type: Documentation
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if documentation uncovers a genuine contradiction with implementation.

Runner may continue automatically after this stage:
- Yes

Goal:

Make repository documentation, `.ai/context`, and standards describe the no-compatibility topology.

Concrete documentation updates:

1. Use `.ai/skills/documentation-refresh.md`.
2. Update `README.md`:
   - current status;
   - service startup commands;
   - WPF startup command;
   - CLI surface;
   - no master aliases or ready-marker compatibility.
3. Update `docs/PROJECT-GUIDE.md`.
4. Update `docs/AegisSync-SystemArchitecture.md`:
   - remove ready-marker protocol as active architecture;
   - describe endpoint-work transfer lifecycle only;
   - update recovery/failure/setup cleanup sections.
5. Update `docs/AegisSync-CliReference.md`:
   - remove `master`, `orchestrator stage-file/read-result`, `execute --mode staged`,
     `--endpoint-jobs`, `--master-id`, `--master-url`;
   - document endpoint-root map and orchestrator id.
6. Update design/requirements/rules where they mention master compatibility or ready markers as active.
7. Update `.ai/context/architecture.md`, `.ai/context/progress.md`, `.ai/context/decisions.md`, and
   `.ai/context/HANDOFF.md`.
8. Update `.ai/standards/architecture-principles.md` and `.ai/standards/service-and-job-design.md` so
   future work does not reintroduce master compatibility or ready-marker assumptions.
9. Keep completed plan history intact. It is acceptable for completed plans to mention prior
   compatibility as historical context.

Verification:

```powershell
rg -n "\bMaster\b|\bmaster\b|ready marker|ready-marker|ReadyMarker|--endpoint-jobs|EndpointJobsFolder|--master-url|--master-id|CompatibilityStaged|StagedTransferExecutor" README.md docs .ai\context .ai\standards
git diff --check
```

Expected scan result:
- No active docs/context/standards claim master aliases, ready markers, or singular endpoint jobs are
  current behavior. Historical mentions in completed plans are allowed and do not need edits.

Risks:
- Docs can overstate future endpoint-preparation transport. Keep them precise: describe what the
  implementation actually does after the cleanup.

Rollback point:
- Revert inaccurate documentation edits.

Completion log:
- Pending.

## Stage 10 - Focused Code Review

Stage type: Review
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only for unresolved findings that require user/product input or cannot be fixed locally.

Runner may continue automatically after this stage:
- Yes, after accepted findings are fixed and verification passes.

Goal:

Use `.ai/skills/code-review.md` to review the cleanup with emphasis on safety regressions, false
success, authorization, recovery, and behavior lost during compatibility removal.

Review focus:

- Endpoint-work authorization occurs before endpoint-local I/O.
- Optional restricted path policy applies before local source/destination I/O.
- Source work cannot stage from drifted source metadata/checksum.
- Destination finalization cannot occur before checksum verification succeeds.
- Destination preconditions are rechecked before finalization.
- Failed or mismatched payloads produce durable evidence.
- Recovery does not dispatch or mark success without durable dispatch proof and endpoint-work result proof.
- Orchestrator still owns suspicious-plan and destination-space gates.
- WPF does not perform backend execution or direct endpoint coordination.
- Compatibility removal did not delete a safety invariant without replacing it under endpoint-work.
- Layer dependency direction remains correct.

Recommended verification before review:

```powershell
dotnet test AegisSync.slnx -nodeReuse:false
git diff --check
```

Completion criteria:
- No unresolved high-severity code-review findings remain.

Completion log:
- Pending.

## Stage 11 - Architecture Review

Stage type: Review / Architecture
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only for unresolved architecture findings requiring user decision.

Runner may continue automatically after this stage:
- Yes, after accepted findings are fixed and verification passes.

Goal:

Use `.ai/skills/architecture-review.md` to confirm the whole solution is now cleanly organized around
Orchestrator + two Endpoints with no transitional topology debt.

Review focus:

- Dependency direction:
  - Domain has no infrastructure/UI/transport dependencies;
  - Application depends only on Domain;
  - Infrastructure depends on Application + Domain;
  - Presentation depends on Application + Domain;
  - executable hosts compose.
- Orchestrator owns policy, safety, job state, endpoint coordination, recovery, reports, and progress.
- Endpoints own endpoint-local safe work only.
- UI controls/observes and does not execute.
- File-based endpoint-work artifacts are bounded, inspectable, authorized, and fail-closed.
- No ready-marker compatibility path remains.
- No master aliases remain in active source, tests, docs, or context.
- No singular orchestrator endpoint-jobs root remains.
- Setup cleanup remains conservative and reportable.
- The codebase is simpler rather than merely renamed.

Verification:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|ready-marker|--endpoint-jobs|EndpointJobsFolder|CompatibilityStaged|StagedTransferExecutor|IMasterControlClient|HttpMasterControlClient" src tests README.md docs .ai\context .ai\standards
git diff --check
git status --short --untracked-files=all
```

Completion criteria:
- Architecture review passes or accepted findings are fixed.

Completion log:
- Pending.

## Stage 12 - Integrated Verification, Smoke Test, And Plan Closure

Stage type: Verification / Closure
Status: Pending

User input required before this stage:
- Conditional. Ask only if local smoke testing requires real machine-specific paths, service accounts,
  credentials, process permissions, or sandbox/network permissions the runner cannot obtain.

Review stop after this stage:
- Yes
- Reason: This is the final plan closure stage.

Runner may continue automatically after this stage:
- No. Close the plan and report final status.

Goal:

Verify the cleaned topology end to end and close the plan.

Concrete steps:

1. Run full automated verification:

   ```powershell
   dotnet build AegisSync.slnx -nodeReuse:false
   dotnet test AegisSync.slnx -nodeReuse:false
   $env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
   git diff --check
   ```

2. Run or document a local three-role smoke test using temporary roots when practical:
   - endpoint `firebird`;
   - endpoint `aegis`;
   - orchestrator with `--endpoint-job-root firebird=<path>` and
     `--endpoint-job-root aegis=<path>`;
   - WPF or HTTP health pointed at `--orchestrator-url`.
3. Confirm `/health` shows orchestrator terminology and endpoint root map only.
4. Confirm service command-line help no longer lists compatibility options.
5. Confirm CLI help no longer lists removed commands/modes.
6. Run final stale-term scans:

   ```powershell
   rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|ready-marker|--endpoint-jobs|EndpointJobsFolder|--master-url|--master-id|CompatibilityStaged|StagedTransferExecutor" src tests README.md docs .ai\context .ai\standards
   ```

7. If scans find intentional historical references outside completed plans, document why they remain or
   remove/rename them.
8. Update this plan's completion log.
9. Move this plan from `.ai/implementation-plans/active/` to `.ai/implementation-plans/completed/`
   after implementation and verification are complete.

Final user smoke commands to refresh during this stage:

```powershell
AegisSync.Service --role endpoint --console --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-id firebird --orchestrator-id local-orchestrator --pairing-key "<key>"
AegisSync.Service --role endpoint --console --jobs "C:\Tmp\AegisDemo\AegisEndpointJobs" --endpoint-id aegis --orchestrator-id local-orchestrator --pairing-key "<key>"
AegisSync.Service --role orchestrator --console --submit-folder "C:\Tmp\AegisDemo\Submit" --endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-job-root aegis="C:\Tmp\AegisDemo\AegisEndpointJobs" --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs" --profiles-folder "C:\Tmp\AegisDemo\Profiles" --http-port 9444 --orchestrator-id local-orchestrator --pairing-key "<key>"
AegisSync.Presentation.Wpf --orchestrator-url "http://127.0.0.1:9444"
```

Completion criteria:
- Build passes.
- Full test suite passes or any skipped tests are expected and documented.
- Opt-in WPF tests pass or an environment blocker is documented.
- Smoke test passes or a concrete environment blocker is documented.
- Stale compatibility scans have no active-source/doc findings.
- No unresolved code-review or architecture-review findings remain.
- Plan moved to completed.

Completion log:
- Pending.

## Overall Verification Strategy

Run focused tests after each implementation stage and the full suite before review/closure:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
dotnet test AegisSync.slnx -nodeReuse:false
git diff --check
```

If WPF or service tests fail due to locked output files, use a temporary output directory and sequential
execution rather than weakening tests:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -m:1
```

## Open Questions

None.

The user has already decided that compatibility is not required and that old jobs, old ready-marker
artifacts, old master aliases, and old singular endpoint-jobs assumptions may be removed.

## Completion Log

- 2026-06-04: Created active refactor plan using `.ai/skills/refactor-planning.md` after inspecting
  current source, docs, `.ai/context`, standards, and the completed topology/execution plans. The plan
  explicitly removes compatibility and centers the solution on UI -> Orchestrator -> Endpoint firebird
  + Endpoint aegis.
