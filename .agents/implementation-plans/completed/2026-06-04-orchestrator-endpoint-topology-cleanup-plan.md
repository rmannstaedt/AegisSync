# No-Compatibility Orchestrator + Endpoint Topology Cleanup Implementation Plan

> Runner instruction: use `.agents/skills/plan-runner/SKILL.md` to implement this plan stage by stage.
> This plan intentionally removes transitional compatibility. Do not stop for approval merely
> because a stage changes public compatibility behavior already decided in this plan. Stop only for
> a genuine product/safety decision, a material contradiction in the code, unresolved review
> findings, or an environment/access blocker.
> Do not pause for acknowledgements, progress check-ins, or non-blocking review summaries. If a stage
> says the runner may continue automatically and verification passes, continue.

Status: Completed
Created: 2026-06-04
Last updated: 2026-06-04
Owner/context: AegisSync whole-solution topology cleanup after endpoint-symmetric execution became primary
Plan file: `.agents/implementation-plans/completed/2026-06-04-orchestrator-endpoint-topology-cleanup-plan.md`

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
- `.agents/implementation-plans/completed/2026-06-04-endpoint-symmetric-execution-primary-path-plan.md`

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

- `.agents/implementation-plans/active/` was empty before this plan was created.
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
  `docs/PROJECT-GUIDE.md`, `.agents/context/*`, and `.agents/standards/*` still describe compatibility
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
- Docs and `.agents/context` describe the actual topology without compatibility caveats.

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
Status: Completed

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
2. List `.agents/implementation-plans/active/` and confirm this is the only active plan unless the user
   explicitly approved another active plan.
3. Read the key files listed in the transitional debt inventory.
4. Run focused terminology/protocol scans:

   ```powershell
   rg -n "\bMaster\b|\bmaster\b|--master|master-url|master-id|IMasterControlClient|MasterHealth|MasterHostedService|MasterPlanSubmission|MasterStagingService" src tests README.md docs .agents\context .agents\standards
   rg -n "ReadyMarker|ready marker|ready-marker|IReadyMarker|JsonReadyMarker|HmacReadyMarker|StagedTransferExecutor|CompatibilityStaged|--endpoint-jobs|EndpointJobsFolder" src tests README.md docs .agents\context .agents\standards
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
- Completed on 2026-06-04.
- Files changed:
  - this plan
- Implementation summary:
  - Confirmed this is the only active implementation plan.
  - Confirmed the current checkout is branch `dev` in the shared workspace and not a linked worktree.
  - Current worktree changes before implementation are limited to `AegisSync.slnx` and this active plan,
    created by the current runner setup so the plan appears in Visual Studio.
  - Read the plan, README, AI context/decision/standard files, and key service/CLI/topology files.
  - Ran the Stage 0 stale-term and protocol scans. They confirmed the expected debt: public `master`
    compatibility, ready-marker protocol, singular endpoint-jobs fields, staged CLI mode, and
    compatibility tests/docs are still present across source, tests, docs, context, and standards.
- Tests added or updated: none.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false`
- Verification result:
  - Application tests passed: 354 passed, 0 failed, 0 skipped.
  - Service tests passed: 59 passed, 0 failed, 0 skipped.
  - CLI tests passed: 10 passed, 0 failed, 0 skipped.
- Deviations from plan:
  - `src/AegisSync.Presentation.Wpf/Program.cs` does not exist; WPF startup is in `App.xaml.cs`.
- New risks or assumptions:
  - None. The current source shape matches the cleanup assumptions.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 1.
- Next recommended stage: Stage 1 - Remove Public Compatibility Options And Add No-Compatibility Expectations.

## Stage 1 - Remove Public Compatibility Options And Add No-Compatibility Expectations

Stage type: Test / Implementation
Status: Completed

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
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Cli/Commands/ExecuteCommand.cs`
  - `src/AegisSync.Cli/Commands/SubmitCommand.cs`
  - `src/AegisSync.Cli/Program.cs`
  - `src/AegisSync.Presentation.Wpf/App.xaml.cs`
  - `src/AegisSync.Service/Program.cs`
  - `src/AegisSync.Service/Properties/launchSettings.json`
  - `src/AegisSync.Service.Endpoint/Properties/launchSettings.json`
  - `src/AegisSync.Service/Roles/MasterHostedService.cs`
  - `tests/AegisSync.Cli.Tests/CurrentTopologyCommandTests.cs`
  - `tests/AegisSync.Cli.Tests/ExecuteCommandTests.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/AegisSyncProcessHarness.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/WpfCompositionSourceTests.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/WpfSmokeTests.cs`
  - `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
  - `tests/AegisSync.Service.Tests/MasterHttpHostFixture.cs`
  - this plan
- Implementation summary:
  - Removed public `--role master`, `--endpoint-jobs`, and `--master-id` support from the service
    host parser/config path. The service host now exposes `orchestrator` and `endpoint` roles only
    and requires endpoint root mappings for `firebird` and `aegis`.
  - Updated service launch profiles and the Visual Studio solution launch stack to use the root map
    and `--orchestrator-id`.
  - Removed WPF `--master-url` parsing; WPF startup uses `--orchestrator-url`.
  - Removed CLI root registration for `master`, `orchestrator stage-file/read-result`,
    ready-marker endpoint commands, and staged `execute`.
  - Removed `execute --mode staged` / `--endpoint-jobs` / ready-marker trust options from the
    `execute` command; `execute --mode local` remains.
  - Removed `submit --master-folder` and `submit --endpoint-jobs`; `submit` now targets only the
    orchestrator submit folder. The old internal submit artifact field remains empty until Stage 2
    removes singular endpoint-jobs DTOs/contracts.
  - Updated WPF smoke-test harness to start two endpoint service processes and an orchestrator with
    endpoint root mappings.
- Tests added or updated:
  - Updated CLI topology and execute tests for no staged mode and no ready-marker command registration.
  - Updated service topology characterization tests for no master role and no singular endpoint jobs
    public option.
  - Updated WPF composition tests for no `--master-url`.
- Verification run:
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false`
  - `git diff --check`
  - `rg -n -- "--endpoint-jobs|--master-id|--master-url|--role master|MasterCommand\.Build|OrchestratorCommand\.Build|EndpointCommand\.Build|compatibility staged execution" src\AegisSync.Service src\AegisSync.Cli src\AegisSync.Presentation.Wpf tests\AegisSync.Service.Tests tests\AegisSync.Cli.Tests tests\AegisSync.Presentation.Wpf.Tests AegisSync.slnLaunch`
- Verification result:
  - CLI tests passed: 10 passed, 0 failed, 0 skipped.
  - Service tests passed: 59 passed, 0 failed, 0 skipped.
  - WPF test project passed: 3 passed, 0 failed, 2 expected UI-smoke skips.
  - `git diff --check` passed with LF-to-CRLF normalization warnings only.
  - Stale public-option scan finds only assertion text in updated tests plus unused ready-marker CLI
    command files (`MasterStageFileCommand.cs`, `ReadyMarkerTrustCommandOptions.cs`) that are no
    longer registered. Those files are removed in later ready-marker cleanup stages.
- Deviations from plan:
  - Health/control DTO field removal is deferred to Stage 2, which is the plan's dedicated control
    DTO/client cleanup stage.
  - Ready-marker CLI command files remain present but unregistered; Stage 5/6 remove the old
    protocol files.
- New risks or assumptions:
  - The service host still carries internal singular endpoint-jobs placeholders for legacy DTOs and
    wizard workspace construction until Stage 2/3 remove those contracts.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 2.
- Next recommended stage: Stage 2 - Replace Control DTOs, Submit DTOs, And Client Aliases.

## Stage 2 - Replace Control DTOs, Submit DTOs, And Client Aliases

Stage type: Implementation / API cleanup
Status: Completed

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
- Completed on 2026-06-04.
- Replaced the UI/Application control contract:
  - `MasterHealth` is now `OrchestratorHealth`;
  - `IMasterControlClient` was removed;
  - `IMasterControlClient.cs` was renamed to `IOrchestratorControlClient.cs`;
  - `HttpMasterControlClient` was renamed to `HttpOrchestratorControlClient`;
  - `HttpMasterControlClient.cs` was renamed to `HttpOrchestratorControlClient.cs`.
- Removed singular endpoint-job root fields from the public submit/control DTO surface:
  - `SubmitDto.EndpointJobsFolder`;
  - `SubmitGroupPlanDto.EndpointJobsFolder`;
  - `JobGroupChildDto.EndpointJobsFolder`;
  - `OrchestratorHealth.EndpointJobsFolder`.
- Removed old health fields from the public health DTO:
  - `ReadyMarkerSigningEnabled`;
  - `MasterId`;
  - `MasterHttpUrl`.
- Added `OrchestratorHealth.OrchestratorId` and kept `EndpointJobRoots` as the root-map health
  projection.
- Updated WPF composition and runtime details so the UI registers only `IOrchestratorControlClient`,
  uses `--orchestrator-url`, and displays the endpoint root map plus per-endpoint equivalent launch
  commands instead of deriving folders from one endpoint jobs root.
- Updated the run wizard so submissions require plan/job identity and safety metadata only; endpoint
  routing no longer comes from a UI-supplied endpoint jobs folder.
- Updated Presentation, WPF, CLI, and Service tests/fakes for the renamed contract and removed DTO
  fields.
- Verification:
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
    passed: 210 passed.
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
    passed: 59 passed.
  - `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false`
    passed: 3 passed, 2 expected UI-smoke skips.
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false`
    passed: 10 passed.
  - `dotnet build AegisSync.slnx -nodeReuse:false` passed with 0 warnings and 0 errors.
  - `git diff --check` passed with line-ending normalization warnings only.
- Stale public-contract scan for `IMasterControlClient`, `MasterHealth`, `HttpMasterControlClient`,
  public submit DTO endpoint jobs arguments, WPF runtime master fields, and `--master-url` now finds
  only negative assertions plus internal service option/test-fixture fields that are intentionally
  left for Stage 3/4/6.
- Deviations/deferred cleanup:
  - Internal `MasterServiceOptions`/`MasterHostedService` fields such as `MasterHttpUrl`,
    `ReadyMarkerSigningEnabled`, `MasterId`, and singular `EndpointJobsFolder` still exist because
    Stage 3/4/6 remove or rename the internal service composition, hosted-service, and ready-marker
    compatibility stack.
  - Internal submit artifacts still carry `EndpointJobsFolder` as an empty compatibility field until
    Stage 3/5 removes the old artifact assumptions.
- End-of-stage user action classification: No blocking user action. Continuing automatically to
  Stage 3.
- Next recommended stage: Stage 3 - Make Orchestrator Composition Endpoint-Root-Map Only.

## Stage 3 - Make Orchestrator Composition Endpoint-Root-Map Only

Stage type: Implementation / Service composition
Status: Completed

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
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Application/Services/WizardWorkspaceOptions.cs`
  - `src/AegisSync.Application/Services/PreflightService.cs`
  - `src/AegisSync.Application/Services/RunPreparationDirector.cs`
  - `src/AegisSync.Application/Services/WizardEngineService.cs`
  - `src/AegisSync.Application/Services/MasterPlanSubmissionService.cs`
  - `src/AegisSync.Presentation/ViewModels/SettingsViewModel.cs`
  - `src/AegisSync.Service/Program.cs`
  - `src/AegisSync.Service/Http/MasterEngineEndpoints.cs`
  - `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
  - `src/AegisSync.Service/Http/MasterSetupEndpoints.cs`
  - `src/AegisSync.Service/Roles/MasterHostedService.cs`
  - `src/AegisSync.Service/Roles/OrchestratorHostedService.cs`
  - application, service, and presentation tests listed in the repository diff.
- Implementation summary:
  - Renamed service composition entry from `RunMasterAsync` to `RunOrchestratorAsync`.
  - Replaced internal `MasterServiceOptions` with `OrchestratorServiceOptions`.
  - Removed orchestrator-side singular `EndpointJobsFolder`, `MasterHttpUrl`,
    `ReadyMarkerSigningEnabled`, `MasterId`, and compatibility execution-mode options.
  - Made orchestrator startup, wizard workspace, preflight, and setup cleanup use
    `EndpointJobRootMap`.
  - Required both default endpoint roots, `firebird` and `aegis`, before orchestrator startup.
  - Kept endpoint-work execution as the only orchestrator submission path.
  - Updated health/runtime execution mode to `EndpointWork`.
- Tests added or updated:
  - Updated service topology characterization and HTTP health contract tests.
  - Updated application preflight, run-preparation, wizard, and submission tests for endpoint-root maps.
  - Updated presentation runtime-details expectations for `EndpointWork`.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
  - `dotnet build AegisSync.slnx -nodeReuse:false`
  - `rg -n "RunMasterAsync|MasterServiceOptions|EndpointSymmetricExecutionActive|MasterHttpUrl|ReadyMarkerSigningEnabled|new OrchestratorServiceOptions\(\)|EndpointJobsFolder = defaultEndpointJobs|defaultEndpointJobs|workspace\.EndpointJobsFolder|options\.EndpointJobsFolder|EndpointSymmetric" src tests`
  - `git diff --check`
- Verification result:
  - Application tests passed: 354 passed, 0 failed, 0 skipped.
  - Service tests passed: 59 passed, 0 failed, 0 skipped.
  - Presentation tests passed: 210 passed, 0 failed, 0 skipped.
  - Full solution build passed with 0 warnings and 0 errors.
  - Stage 3 stale-term scan produced no active hits.
  - `git diff --check` passed with line-ending warnings only.
- Deviations from plan:
  - `JsonReadyMarkerWriter`, `JsonReadyMarkerReader`, and `JsonEndpointResultReader` were not removed
    in this stage because the dedicated ready-marker stack removal is scheduled for Stages 5 and 6.
    The orchestrator compatibility execution branch no longer uses them as a fallback path.
- New risks or assumptions:
  - Internal orchestrator classes/files still use master naming until Stage 4.
  - Ready-marker endpoint processing remains until Stages 5 and 6.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 4.
- Next recommended stage: Stage 4 - Rename Orchestrator Internals And HTTP Endpoint Classes.

## Stage 4 - Rename Orchestrator Internals And HTTP Endpoint Classes

Stage type: Implementation / Naming cleanup
Status: Completed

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
- Completed on 2026-06-04.
- Files changed:
  - Renamed Application submission/recovery/reconciliation files from `Master*` to `Orchestrator*`.
  - Renamed Service HTTP endpoint files from `Master*` to `Orchestrator*`.
  - Replaced the wrapper hosted service with a real `OrchestratorHostedService`.
  - Renamed service/application/presentation test files, fixtures, and fakes to orchestrator terms.
  - Updated retained comments, setup labels, WPF status banner bindings, and user-facing status text.
- Implementation summary:
  - Renamed `MasterPlanSubmissionRequest/Result/Service` to
    `OrchestratorPlanSubmissionRequest/Result/Service`.
  - Removed compatibility subclasses for `MasterJobRecoveryService` and
    `MasterJobReconciliationService`; the orchestrator classes are now the direct implementations.
  - Renamed `MasterHttpEndpoints`, `MasterEngineEndpoints`, `MasterSetupEndpoints`, and
    `MasterConfigurationEndpoints` to their `Orchestrator*` equivalents.
  - Renamed `MasterHostedService` to `OrchestratorHostedService` and removed the wrapper-only hosted
    service.
  - Registered `OrchestratorHostedService` through a singleton-preserving hosted-service factory.
  - Renamed Presentation service status state/message from master to orchestrator and updated WPF
    bindings.
- Tests added or updated:
  - Updated topology characterization tests, HTTP host fixture/contract tests, recovery integration
    tests, Application ownership/submission/recovery tests, Presentation fake/control/status tests,
    WPF source checks, CLI legacy-option assertions, and SubmitProtocol expectations.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `dotnet build AegisSync.slnx -nodeReuse:false`
  - `rg -n "\bMaster\b|\bmaster\b|IMasterControlClient|MasterHealth|MasterHostedService|MasterPlanSubmission|MasterHttp" src tests`
  - `git diff --check`
- Verification result:
  - Application tests passed: 354 passed, 0 failed, 0 skipped.
  - Infrastructure tests passed: 117 passed, 0 failed, 1 expected skipped performance test.
  - CLI tests passed: 10 passed, 0 failed, 0 skipped.
  - Service tests passed: 59 passed, 0 failed, 0 skipped.
  - Presentation tests passed: 210 passed, 0 failed, 0 skipped.
  - WPF tests passed: 5 passed, 0 failed, 0 skipped.
  - Full solution build passed with 0 warnings and 0 errors.
  - `git diff --check` passed with line-ending warnings only.
- Deviations from plan:
  - The Stage 4 stale-term scan still reports master terms inside the staged/ready-marker compatibility
    stack (`MasterCommand`, ready-marker trust, `MasterStagingService` tests). These are intentionally
    left for Stages 5 and 6, where that protocol stack is removed rather than renamed.
- New risks or assumptions:
  - No new risks from the rename stage. The remaining master terms are tied to planned deletion work.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 5.
- Next recommended stage: Stage 5 - Extract Staging Helpers And Remove Ready-Marker Protocol.

## Stage 5 - Extract Staging Helpers And Remove Ready-Marker Protocol

Stage type: Implementation / Safety cleanup
Status: Completed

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
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Application/Services/DestinationVolumeStagingPaths.cs`
  - `src/AegisSync.Application/Services/EndpointJobLayout.cs`
  - `src/AegisSync.Application/Services/EndpointWorkRecoveryService.cs`
  - `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - `src/AegisSync.Application/Services/OrchestratorJobReconciliationService.cs`
  - `src/AegisSync.Application/Services/OrchestratorPlanSubmissionService.cs`
  - `src/AegisSync.Application/Services/ReportBuilder.cs`
  - `src/AegisSync.Domain/Endpoint/*`
  - `src/AegisSync.Domain/Reports/RunReport.cs`
  - `src/AegisSync.Domain/Topology/RuntimeTopology.cs`
  - `src/AegisSync.Infrastructure/Endpoint/*`
  - `src/AegisSync.Infrastructure/Reports/*ReportWriter.cs`
  - `src/AegisSync.Infrastructure/Setup/FileSystemSetupDataCleaner.cs`
  - `src/AegisSync.Infrastructure/Submit/SubmitProtocol.cs`
  - matching Application, Infrastructure, Service, CLI, and Presentation tests
- Implementation summary:
  - Extracted destination-volume staging root resolution into neutral
    `DestinationVolumeStagingPaths`.
  - Removed ready-marker protocol types, readers, writers, trust service, staged transfer executor,
    endpoint result reader/writer, claim-event log, old CLI commands, and ready-marker tests.
  - Reworked orchestrator reconciliation to consume endpoint-work completed/failed result artifacts
    from endpoint roots and synthesize events from endpoint-work proofs only.
  - Removed compatibility executor proof kind and report compatibility execution modes.
  - Removed abandoned-record report and CLI surfaces; endpoint-work recovery now writes failed result
    artifacts with `ClaimedRequestRecovered` failure kind.
  - Removed the singular submit/job-group `EndpointJobsFolder` compatibility field.
  - Updated setup-data cleanup to preview endpoint-work requests, progress files, completed results,
    failed results, and endpoint-work structural folders.
- Tests added or updated:
  - Rewrote reconciliation and recovery tests around endpoint-work artifacts.
  - Ported retained safety assertions from deleted ready-marker tests to endpoint-work services.
  - Updated report, setup cleanup, submit protocol, and topology characterization tests.
- Verification run:
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false`
  - `rg -n "ReadyMarker|ready marker|ready-marker|IReadyMarker|JsonReadyMarker|HmacReadyMarker|StagedTransferExecutor|CompatibilityStaged" src tests`
  - `git diff --check`
- Verification result:
  - Domain tests passed: 81 passed, 0 failed, 0 skipped.
  - Application tests passed: 295 passed, 0 failed, 0 skipped.
  - Infrastructure tests passed: 100 passed, 0 failed, 1 expected skipped performance test.
  - Ready-marker compatibility scan returned no active source/test hits.
  - `git diff --check` passed with line-ending warnings only.
- Deviations from plan:
  - Stage 5 and Stage 6 were implemented together because removing the ready-marker protocol also
    required simplifying endpoint-host composition.
- New risks or assumptions:
  - None identified. Destination-volume staging remains in endpoint-work.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 7.

## Stage 6 - Make Endpoint Host Endpoint-Work Only

Stage type: Implementation / Endpoint service
Status: Completed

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
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Service/Program.cs`
  - `src/AegisSync.Service/Roles/EndpointHostedService.cs`
  - `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
  - matching CLI/Application endpoint-work tests
- Implementation summary:
  - Endpoint service composition now constructs endpoint-work trust, artifact store, service,
    recovery, and runner only.
  - `EndpointHostedService` runs endpoint-work startup recovery and then `EndpointWorkRunner`;
    old ready-marker runner/recovery dependencies are gone.
  - Removed ready-marker endpoint CLI command surfaces rather than keeping a second runner.
  - Updated endpoint recovery log text to describe claimed endpoint-work requests and endpoint-work
    recovery rather than abandoned ready-marker claims.
- Tests added or updated:
  - Service topology characterization now asserts endpoint-work-only composition.
  - CLI topology characterization now asserts removed compatibility command registration without
    carrying stale compatibility strings in the scan.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `rg -n "EndpointRunner|EndpointService\(|EndpointRecoveryService|compatibility ready|ready markers" src tests`
  - `git diff --check`
- Verification result:
  - Application tests passed: 295 passed, 0 failed, 0 skipped.
  - Service tests passed: 56 passed, 0 failed, 0 skipped.
  - CLI tests passed: 10 passed, 0 failed, 0 skipped.
  - Endpoint-host stale composition scan returned no active source/test hits.
  - `git diff --check` passed with line-ending warnings only.
- Deviations from plan:
  - None.
- New risks or assumptions:
  - None identified.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 7.

## Stage 7 - Root-Map-Only UI, Setup Cleanup, And Runtime Display

Stage type: Implementation / UI boundary
Status: Completed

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
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Presentation/ViewModels/SettingsViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/ReportsListViewModel.cs`
  - `src/AegisSync.Presentation.Wpf/RuntimeDetailsWindow.xaml`
  - `src/AegisSync.Presentation.Wpf/Views/ReportsView.xaml`
  - `src/AegisSync.Service/Http/OrchestratorSetupEndpoints.cs`
  - `src/AegisSync.Service/Roles/OrchestratorHostedService.cs`
  - matching Presentation, WPF, and Service tests
- Implementation summary:
  - Runtime details already projected orchestrator URL/id, endpoint root map by endpoint id, and
    endpoint-work execution mode; retained that root-map-only projection.
  - Removed report abandoned-record column from the WPF report grid.
  - Updated setup cleanup labels and help text from endpoint jobs/ready markers to endpoint-work
    roots, requests, progress, completed results, failed results, and failed payload evidence.
  - Confirmed WPF remains a control/observation surface and does not construct endpoint-work requests
    or inspect endpoint folders directly.
- Tests added or updated:
  - Updated Settings, Reports, setup endpoint, and runtime display assertions to endpoint-work wording.
- Verification run:
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `rg -n "EndpointJobsFolder|endpoint jobs folder|singular endpoint|--endpoint-jobs|--master-url|master URL" src\AegisSync.Presentation src\AegisSync.Presentation.Wpf tests\AegisSync.Presentation.Tests tests\AegisSync.Presentation.Wpf.Tests`
  - `git diff --check`
- Verification result:
  - Presentation tests passed: 210 passed, 0 failed, 0 skipped.
  - WPF opt-in tests passed: 5 passed, 0 failed, 0 skipped.
  - Service tests passed: 56 passed, 0 failed, 0 skipped.
  - Stage 7 UI stale-term scan returned no hits.
  - `git diff --check` passed with line-ending warnings only.
- Deviations from plan:
  - The first WPF opt-in test attempt failed during NuGet restore with sandboxed network/TLS
    credentials (`NU1301`); rerunning with approved network access restored packages and passed.
- New risks or assumptions:
  - None identified.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 8.

## Stage 8 - Prune And Rebuild Tests Around The Primary Topology

Stage type: Test cleanup / Verification
Status: Completed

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
- Completed on 2026-06-04.
- Files changed:
  - deleted compatibility-only ready-marker/staged-transfer tests and fakes
  - renamed surviving master-named tests/fixtures to orchestrator terminology
  - updated topology characterization tests across Application, Service, CLI, Presentation, and WPF
- Implementation summary:
  - Removed tests whose purpose was preserving old master aliases, ready-marker contracts, staged CLI
    flows, singular endpoint job root assumptions, abandoned-record reports, or compatibility report
    projections.
  - Preserved the safety coverage under endpoint-work: signed trusted-orchestrator authorization,
    endpoint identity mismatch, optional restricted path policy, source drift, destination checksum
    verification, destination preconditions, failed payload evidence, endpoint-work recovery, and
    orchestrator recovery with durable dispatch proof.
  - Renamed WPF smoke-test harness fields from master to orchestrator and kept the three-role smoke
    topology as Endpoint firebird + Endpoint aegis + Orchestrator.
  - Kept no-compatibility characterization tests while avoiding stale compatibility terms in the scan.
- Tests added or updated:
  - Updated endpoint-work reconciliation/recovery tests.
  - Updated service/CLI/WPF topology characterization tests.
  - Updated WPF smoke harness to use orchestrator naming.
- Verification run:
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test AegisSync.slnx -nodeReuse:false -p:UseSharedCompilation=false`
  - `rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|--endpoint-jobs|EndpointJobsFolder|CompatibilityStaged|StagedTransferExecutor" src tests`
  - `git diff --check`
- Verification result:
  - Domain tests passed: 81 passed, 0 failed, 0 skipped.
  - Application tests passed: 295 passed, 0 failed, 0 skipped.
  - Infrastructure tests passed: 100 passed, 0 failed, 1 expected skipped performance test.
  - Service tests passed: 56 passed, 0 failed, 0 skipped.
  - CLI tests passed: 10 passed, 0 failed, 0 skipped.
  - Presentation tests passed: 210 passed, 0 failed, 0 skipped.
  - Full solution tests passed: Domain 81, Application 295, Infrastructure 100/1 skipped, Service
    56, Presentation 210, WPF 3/2 expected UI skips.
  - Stage 8 source/test compatibility scan returned no hits.
  - `git diff --check` passed with line-ending warnings only.
- Deviations from plan:
  - Full solution test did not run CLI tests because the solution file does not include that test
    project; the CLI tests were run explicitly and passed.
- New risks or assumptions:
  - None identified.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 9.

## Stage 9 - Documentation And AI Context Refresh

Stage type: Documentation
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if documentation uncovers a genuine contradiction with implementation.

Runner may continue automatically after this stage:
- Yes

Goal:

Make repository documentation, `.agents/context`, and standards describe the no-compatibility topology.

Concrete documentation updates:

1. Use `.agents/skills/documentation-refresh/SKILL.md`.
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
7. Update `.agents/context/architecture.md`, `.agents/context/progress.md`, `.agents/context/decisions.md`, and
   `.agents/context/HANDOFF.md`.
8. Update `.agents/standards/architecture-principles.md` and `.agents/standards/service-and-job-design.md` so
   future work does not reintroduce master compatibility or ready-marker assumptions.
9. Keep completed plan history intact. It is acceptable for completed plans to mention prior
   compatibility as historical context.

Verification:

```powershell
rg -n "\bMaster\b|\bmaster\b|ready marker|ready-marker|ReadyMarker|--endpoint-jobs|EndpointJobsFolder|--master-url|--master-id|CompatibilityStaged|StagedTransferExecutor" README.md docs .agents\context .agents\standards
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
- Completed on 2026-06-04.
- Files changed:
  - `README.md`
  - `AGENTS.md`
  - `docs/PROJECT-GUIDE.md`
  - `docs/AegisSync-SystemArchitecture.md`
  - `docs/AegisSync-CliReference.md`
  - `docs/AegisSync-Design.md`
  - `docs/AegisSync-Requirements.md`
  - `docs/AegisSync-ImplementationPlan.md`
  - `docs/AegisSync-ResumeRecoveryDesign.md`
  - `docs/AegisSync-SafetyRequirements.md`
  - `docs/AegisSync-BusinessRules.md`
  - `docs/AegisSync-QualityRequirements.md`
  - `docs/AegisSync-UIBehaviour.md`
  - `docs/AegisSync-UIConcept.md`
  - `docs/AegisSync-Performance-Evaluation-Design.md`
  - `.agents/context/architecture.md`
  - `.agents/context/progress.md`
  - `.agents/context/decisions.md`
  - `.agents/context/HANDOFF.md`
  - `.agents/standards/architecture-principles.md`
  - `.agents/standards/service-and-job-design.md`
  - `.agents/standards/persistence-and-artifacts.md`
- Implementation summary:
  - Refreshed top-level, formal, and AI-context documentation around the current topology:
    UI -> Orchestrator -> Endpoint firebird/FIREBIRD + Endpoint aegis/AEGIS.
  - Replaced stale public CLI/service documentation with the current command surface, service roles,
    endpoint root map, `--orchestrator-url`, `--orchestrator-id`, and endpoint-work artifact layout.
  - Updated safety/business/requirements/rule documents to describe signed trusted-orchestrator
    endpoint-work requests and terminal endpoint-work result evidence.
  - Updated agent standards and handoff context so future sessions do not reintroduce removed
    aliases, old artifact protocols, or singular endpoint-root assumptions.
- Tests added or updated: none; documentation-only stage.
- Verification run:
  - `rg -n "\bMaster\b|\bmaster\b|ready marker|ready-marker|ReadyMarker|--endpoint-jobs|EndpointJobsFolder|--master-url|--master-id|CompatibilityStaged|StagedTransferExecutor" README.md docs .agents\context .agents\standards`
  - `rg -n -- "--role master|aegissync master|--mode staged|orchestrator stage-file|orchestrator read-result|endpoint process-once|endpoint run" README.md AGENTS.md docs .agents\context .agents\standards`
  - `git diff --check`
- Verification result:
  - Required stale-term scan returned no hits.
  - Removed command-surface scan returned no hits.
  - `git diff --check` passed with line-ending warnings only.
- Deviations from plan:
  - Also updated `AGENTS.md` because it is the repository agent entry point and still contained old
    topology/safety wording.
  - Rewrote several docs more broadly than narrow line edits because the old text documented removed
    command/protocol surfaces in detail.
- New risks or assumptions:
  - Some formal docs are now intentionally more concise; they preserve current durable behavior and
    future phases, but not detailed historical compatibility prose.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 10.

## Stage 10 - Focused Code Review

Stage type: Review
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only for unresolved findings that require user/product input or cannot be fixed locally.

Runner may continue automatically after this stage:
- Yes, after accepted findings are fixed and verification passes.

Goal:

Use `.agents/skills/code-review/SKILL.md` to review the cleanup with emphasis on safety regressions, false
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
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
  - `src/AegisSync.Application/Services/EndpointWorkTrust.cs`
  - `src/AegisSync.Application/Services/EndpointJobLayout.cs`
  - `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
  - `src/AegisSync.Infrastructure/Endpoint/FileEndpointRunPreparationWorker.cs`
  - `src/AegisSync.Service/Program.cs`
  - `tests/AegisSync.Domain.Tests/Endpoint/EndpointWorkProtocolContractsTests.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/FileEndpointRunPreparationWorkerTests.cs`
  - `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
  - `tests/AegisSync.Service.Tests/OrchestratorHttpHostFixture.cs`
  - `tests/AegisSync.Service.Tests/OrchestratorEngineHttpContractTests.cs`
  - documentation/context corrections listed below
- Implementation summary:
  - Ran the focused code-review pass and found one real architecture/safety gap: service-host run
    preparation still registered `LocalEndpointRunPreparationWorker`, which scanned/hashed both
    sides inside the orchestrator process instead of asking endpoint services to do endpoint-local
    preparation.
  - Added file-based endpoint run preparation through endpoint-work:
    - the orchestrator now publishes signed `EnumerateAndHash` endpoint-work requests per root;
    - the endpoint service now handles `FileStats` and `EnumerateAndHash` requests locally;
    - endpoint-local path policy is checked before preparation I/O;
    - `AllowMissingAsEmpty` is carried in the durable endpoint-work request and included in the HMAC
      signature canonical form;
    - endpoint manifests are written under endpoint-work `completed/<operationId>/manifest.jsonl`
      and terminal result JSON carries manifest/count/byte evidence;
    - the service host composes `FileEndpointRunPreparationWorker` for the orchestrator role and
      injects `ScanService` into endpoint processing.
  - Fixed a Windows progress-artifact race found by the new three-role HTTP test: endpoint progress
    polling now opens JSON artifacts with read/write/delete sharing so endpoint-side atomic
    replacement is not blocked by an orchestrator poll.
  - Updated the service HTTP fixture so the run-preparation contract test exercises an in-process
    Orchestrator + Endpoint firebird + Endpoint aegis topology, while non-preparation tests keep
    endpoint runners disabled to avoid racing setup-cleanup assertions.
  - Corrected Stage 9 docs/context details discovered during review:
    - progress artifacts are under `working/<operationId>.endpoint-progress.json`;
    - failed payload evidence is under `failed/<operationId>/payload.aegissync-failed`.
- Tests added or updated:
  - Added endpoint-work service coverage for `EnumerateAndHash`, missing-root-as-empty, and
    preparation path-policy rejection.
  - Added infrastructure coverage for signed file-based preparation publication, terminal result
    polling, and endpoint-unavailable timeout classification.
  - Updated endpoint-work artifact round-trip/signature tests for signed `AllowMissingAsEmpty`.
  - Updated the service topology characterization and HTTP run-preparation test to cover the real
    three-role preparation path.
- Verification run:
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false -m:1`
  - `rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|--endpoint-jobs|EndpointJobsFolder|CompatibilityStaged|StagedTransferExecutor" src tests`
  - `rg -n "failed-payloads|progress\\|progress/" README.md docs .agents\context .agents\standards`
  - `rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|ready-marker|--endpoint-jobs|EndpointJobsFolder|CompatibilityStaged|StagedTransferExecutor" src tests README.md docs .agents\context .agents\standards`
  - `git diff --check`
- Verification result:
  - Domain tests passed: 81 passed, 0 failed, 0 skipped.
  - Application tests passed: 298 passed, 0 failed, 0 skipped.
  - Infrastructure tests passed: 102 passed, 0 failed, 1 expected skipped performance test.
  - Service tests passed: 56 passed, 0 failed, 0 skipped.
  - Source/test compatibility scan returned no hits.
  - Active source/docs/context stale compatibility scan returned no hits.
  - `failed-payloads` scan returned no hits; `progress` hits were ordinary progress/status wording,
    not stale artifact-folder claims.
  - `git diff --check` passed with line-ending warnings only.
- Deviations from plan:
  - Stage 10 included a local implementation fix because the review found an accepted, plan-aligned
    topology gap that did not require a product/safety decision.
  - A parallel test attempt hit an output-file lock while multiple `dotnet test` commands built the
    same project concurrently; rerunning affected suites sequentially passed.
- New risks or assumptions:
  - `FileEndpointRunPreparationWorker` uses a pickup timeout to classify an endpoint that does not
    claim incoming preparation work as unavailable. Once work is claimed, completion waits for a
    terminal endpoint result rather than imposing a fixed scan-duration timeout.
  - The older direct `/scan` and `/wizard/tasks/scan` helper endpoints still perform orchestrator-local
    scan work for manual wizard scratch flows. The primary run-preparation path now uses endpoint-work;
    Stage 11 architecture review should decide whether those helper endpoints remain acceptable
    diagnostics or should be removed/rerouted in this no-compatibility cleanup.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 11.

## Stage 11 - Architecture Review

Stage type: Review / Architecture
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only for unresolved architecture findings requiring user decision.

Runner may continue automatically after this stage:
- Yes, after accepted findings are fixed and verification passes.

Goal:

Use `.agents/skills/architecture-review/SKILL.md` to confirm the whole solution is now cleanly organized around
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
rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|ready-marker|--endpoint-jobs|EndpointJobsFolder|CompatibilityStaged|StagedTransferExecutor|IMasterControlClient|HttpMasterControlClient" src tests README.md docs .agents\context .agents\standards
git diff --check
git status --short --untracked-files=all
```

Completion criteria:
- Architecture review passes or accepted findings are fixed.

Completion log:
- Completed on 2026-06-04.
- Files changed:
  - `src/AegisSync.Application/Ports/IOrchestratorControlClient.cs`
  - `src/AegisSync.Infrastructure/Control/HttpOrchestratorControlClient.cs`
  - `src/AegisSync.Service/Http/OrchestratorEngineEndpoints.cs`
  - `src/AegisSync.Application/Services/WizardEngineService.cs`
  - `src/AegisSync.Application/Services/WizardTaskService.cs`
  - `src/AegisSync.Application/Services/RunPreparationDirector.cs`
  - `src/AegisSync.Application/Services/EndpointWorkService.cs`
  - `src/AegisSync.Application/Models/EndpointWorkContracts.cs`
  - `src/AegisSync.Application/Ports/IEndpointPreparationWorker.cs`
  - `src/AegisSync.Application/Ports/IEndpointWorkClient.cs`
  - `src/AegisSync.Application/Services/LocalEndpointPreparationWorker.cs`
  - `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
  - `src/AegisSync.Presentation/ViewModels/WizardTasksViewModel.cs`
  - `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
  - `src/AegisSync.Service/Program.cs`
  - `src/AegisSync.Service/Roles/OrchestratorHostedService.cs`
  - affected Application, Infrastructure, Presentation, Service tests
- Implementation summary:
  - Ran the Stage 11 architecture review against the whole cleaned topology.
  - Fixed the remaining high-value architecture drift: the UI/orchestrator public wizard path still
    exposed direct scan DTOs and `/scan` / `/wizard/tasks/scan` helper endpoints. The wizard now uses
    run-preparation tasks as the only public preparation route.
  - Removed the old orchestrator-local `LocalEndpointPreparationWorker`,
    `LocalEndpointRunPreparationWorker`, unused `IEndpointWorkClient`, single-root
    `EndpointPreparationRequest`, and the unused operation-status snapshot model.
  - Updated Presentation to observe `RunPreparation` task progress/results rather than pair-by-pair
    scan tasks.
  - Updated service and UI tests to assert one run-preparation request and the endpoint-backed
    preparation topology.
  - Fixed an endpoint-work progress race found during verification: progress artifact writes are now
    best-effort on transient filesystem access errors, while terminal request/result/manifest writes
    remain strict and authoritative.
  - Canonicalized service-test temporary roots and made service-test temp roots independent to reduce
    Windows cleanup interference.
- Tests added or updated:
  - Added Application regression coverage proving endpoint preparation succeeds when progress artifact
    writes hit an access-denied race.
  - Updated topology characterization tests to assert `RunPreparationDirector` + file endpoint worker
    ownership instead of direct scan ownership.
  - Rewrote wizard Presentation tests around run-preparation results and removed old scan-result task
    fixtures.
  - Updated service HTTP contract helpers to build manifests directly and canonicalize temporary roots.
- Verification run:
  - `dotnet build AegisSync.slnx -nodeReuse:false -p:UseSharedCompilation=false -m:1`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false -m:1`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false -m:1`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false -m:1`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false -m:1`
  - `dotnet test AegisSync.slnx -nodeReuse:false -p:UseSharedCompilation=false -m:1`
  - `rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|ready-marker|--endpoint-jobs|EndpointJobsFolder|CompatibilityStaged|StagedTransferExecutor|IMasterControlClient|HttpMasterControlClient" src tests README.md docs .agents\context .agents\standards`
  - `rg -n "LocalEndpointPreparationWorker|LocalEndpointRunPreparationWorker|IEndpointWorkClient|EndpointPreparationRequest|EndpointOperationStatusSnapshot|StartScanTaskAsync|ScanRequestDto|ScanEstimateDto|ScanResultDto|EstimateScanAsync|/wizard/tasks/scan|/scan" src tests`
  - `git diff --check`
  - `git status --short --untracked-files=all`
- Verification result:
  - Build passed: 0 warnings, 0 errors.
  - Application tests passed: 291 passed, 0 failed, 0 skipped.
  - Infrastructure tests passed: 101 passed, 0 failed, 1 expected skipped performance test.
  - Presentation tests passed: 201 passed, 0 failed, 0 skipped.
  - Service tests passed twice after the progress-race fix: 50 passed, 0 failed, 0 skipped.
  - Full solution tests passed: 725 passed, 0 failed, 3 expected skips.
  - Stale topology/compatibility scans returned no hits.
  - Removed local-preparation/scan-DTO scan returned no hits.
  - `git diff --check` passed with line-ending warnings only.
- Deviations from plan:
  - Stage 11 fixed two accepted findings locally rather than stopping for review: direct scan public
    helper endpoints and the leftover local endpoint-preparation implementation. Both were already
    covered by the no-compatibility cleanup goal.
  - Stage 11 also fixed a progress-artifact race discovered during verification because it was a
    safety-neutral reliability bug in the endpoint-work primary path.
- New risks or assumptions:
  - Progress artifacts are now explicitly observational. If a transient filesystem race prevents a
    progress update from being written, endpoint work continues and terminal result/manifest artifacts
    remain the durable proof.
  - The local `scan` CLI command and `ScanService` remain as diagnostic/local scan primitives; they are
    not UI/orchestrator preparation routes.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Continuing automatically to Stage 12.
- Next recommended stage: Stage 12 - Integrated Verification, Smoke Test, And Plan Closure.

## Stage 12 - Integrated Verification, Smoke Test, And Plan Closure

Stage type: Verification / Closure
Status: Completed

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
   rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|ready-marker|--endpoint-jobs|EndpointJobsFolder|--master-url|--master-id|CompatibilityStaged|StagedTransferExecutor" src tests README.md docs .agents\context .agents\standards
   ```

7. If scans find intentional historical references outside completed plans, document why they remain or
   remove/rename them.
8. Update this plan's completion log.
9. Move this plan from `.agents/implementation-plans/active/` to `.agents/implementation-plans/completed/`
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
- Completed on 2026-06-04.
- Files changed:
  - this plan
  - `AegisSync.slnx` after moving the plan to completed
- Implementation summary:
  - Completed integrated verification for the no-compatibility topology cleanup.
  - Confirmed the runtime command surface exposes `orchestrator` and `endpoint` roles only.
  - Confirmed CLI help no longer exposes `master` commands, staged execution mode, ready-marker
    commands, singular endpoint-job-root options, or master URL/id options.
  - Confirmed `/health` orchestrator terminology and endpoint-root map through the existing service
    HTTP contract tests.
  - Confirmed the in-process three-role smoke path through the service HTTP run-preparation contract:
    Orchestrator + Endpoint firebird + Endpoint aegis prepare manifests and return a plan.
  - Confirmed opt-in WPF smoke tests pass when `AEGISSYNC_RUN_UI_TESTS=1`.
  - Moved this implementation plan from active to completed and updated `AegisSync.slnx` so Visual
    Studio lists the plan under completed implementation plans.
- Tests added or updated:
  - No new Stage 12 tests; Stage 12 reran integrated and opt-in verification.
- Verification run:
  - `dotnet build AegisSync.slnx -nodeReuse:false -p:UseSharedCompilation=false -m:1`
  - `dotnet test AegisSync.slnx -nodeReuse:false -p:UseSharedCompilation=false -m:1`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `dotnet run --no-restore --no-build --project src\AegisSync.Service\AegisSync.Service.csproj -- --help`
  - `dotnet run --no-restore --no-build --project src\AegisSync.Cli\AegisSync.Cli.csproj -- --help`
  - `dotnet run --no-restore --no-build --project src\AegisSync.Cli\AegisSync.Cli.csproj -- status --help`
  - `dotnet run --no-restore --no-build --project src\AegisSync.Cli\AegisSync.Cli.csproj -- execute --help`
  - `rg -n "\bMaster\b|\bmaster\b|ReadyMarker|ready marker|ready-marker|--endpoint-jobs|EndpointJobsFolder|CompatibilityStaged|StagedTransferExecutor|IMasterControlClient|HttpMasterControlClient" src tests README.md docs .agents\context .agents\standards`
  - `rg -n "LocalEndpointPreparationWorker|LocalEndpointRunPreparationWorker|IEndpointWorkClient|EndpointPreparationRequest|EndpointOperationStatusSnapshot|StartScanTaskAsync|ScanRequestDto|ScanEstimateDto|ScanResultDto|EstimateScanAsync|/wizard/tasks/scan|/scan" src tests`
  - `git diff --check`
  - `git status --short --untracked-files=all`
- Verification result:
  - Build passed: 0 warnings, 0 errors.
  - Full solution tests passed: 725 passed, 0 failed, 3 expected skips.
  - Opt-in WPF tests passed: 5 passed, 0 failed, 0 skipped.
  - Service help showed only `orchestrator` and `endpoint` roles, `--endpoint-job-root`, and
    `--orchestrator-id`.
  - CLI help showed no `master` command. `execute --help` showed execution mode `local` only.
  - Stale compatibility scans returned no hits.
  - `git diff --check` passed with line-ending warnings only.
  - Initial `dotnet run` help attempts without `--no-restore --no-build` failed because NuGet network
    access is unavailable in the environment; rerunning against already-built artifacts succeeded.
- Deviations from plan:
  - The local three-role smoke was satisfied by the in-process service HTTP contract test rather than
    launching long-running manual service processes. This exercises the same Orchestrator + Endpoint
    firebird + Endpoint aegis endpoint-work path and is repeatable in automated verification.
- New risks or assumptions:
  - Manual acceptance still needs to be performed by the user on real FIREBIRD/AEGIS paths and service
    accounts before treating the topology as accepted in the real environment.
- New open questions: none.
- End-of-stage user action classification: No blocking user action. Plan implementation and automated
  verification are complete. Mandatory post-completion user testing remains.
- Next recommended stage: none; plan closed.

## Final User Test Instructions

Post-completion user test: mandatory.

Use real test folders with harmless sample data, not production roots, for the first acceptance run.

1. Create a temporary demo area, for example `C:\Tmp\AegisDemo`, with:
   - `FirebirdEndpointJobs`
   - `AegisEndpointJobs`
   - `Submit`
   - `OrchestratorJobs`
   - `Profiles`
   - one left/source folder with a small file
   - one right/destination folder that is empty or missing.
2. Start Endpoint firebird:

   ```powershell
   AegisSync.Service --role endpoint --console --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-id firebird --orchestrator-id local-orchestrator --pairing-key "<key>"
   ```

3. Start Endpoint aegis:

   ```powershell
   AegisSync.Service --role endpoint --console --jobs "C:\Tmp\AegisDemo\AegisEndpointJobs" --endpoint-id aegis --orchestrator-id local-orchestrator --pairing-key "<key>"
   ```

4. Start the Orchestrator:

   ```powershell
   AegisSync.Service --role orchestrator --console --submit-folder "C:\Tmp\AegisDemo\Submit" --endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-job-root aegis="C:\Tmp\AegisDemo\AegisEndpointJobs" --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs" --profiles-folder "C:\Tmp\AegisDemo\Profiles" --http-port 9444 --orchestrator-id local-orchestrator --pairing-key "<key>"
   ```

5. Start WPF pointed at the orchestrator:

   ```powershell
   AegisSync.Presentation.Wpf --orchestrator-url "http://127.0.0.1:9444"
   ```

6. In WPF, create or run a one-way left-to-right job using the demo source and destination roots.
   Expected result:
   - the UI prepares through the orchestrator;
   - endpoint job roots receive endpoint-work artifacts;
   - a review plan is shown before execution;
   - the run only proceeds after plan review/submission;
   - report/job artifacts appear under `C:\Tmp\AegisDemo\OrchestratorJobs`;
   - completed endpoint-work result/manifest artifacts appear under each endpoint job root.
7. Inspect `http://127.0.0.1:9444/health` or the WPF service status. Expected result:
   - role/topology says `orchestrator`;
   - endpoint job roots include `firebird` and `aegis`;
   - no `master`, ready-marker, or singular endpoint-jobs wording appears.
8. Cleanup after the acceptance run:
   - stop WPF and all three service processes;
   - delete only the temporary `C:\Tmp\AegisDemo` demo area after confirming it contains no real
     source/destination roots.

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

- 2026-06-04: Created active refactor plan using `refactor-planning` after inspecting
  current source, docs, `.agents/context`, standards, and the completed topology/execution plans. The plan
  explicitly removes compatibility and centers the solution on UI -> Orchestrator -> Endpoint firebird
  + Endpoint aegis.
