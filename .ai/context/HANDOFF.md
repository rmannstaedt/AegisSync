# AegisSync Handoff

## Current Objective

AegisSync is continuing from the active endpoint preparation pipeline plan:

`.ai/implementation-plans/active/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`

Next implementation step: use `.ai/skills/plan-runner.md` and start at **Stage 1 - Preparation
Progress Contract And Terminology**. Stage 1 is a review stop because it changes cross-layer
progress semantics and user-visible Step 1 wording.

The most recent completed implementation plan is
`.ai/implementation-plans/completed/2026-06-04-orchestrator-endpoint-topology-cleanup-plan.md`.
It completed the no-compatibility cleanup around the durable topology:

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

Current application version: **0.8 beta** (`0.8.0-beta` package metadata).

## Architecture State

- UI controls and observes through the orchestrator HTTP surface.
- Orchestrator owns policy, safety gates, durable jobs, endpoint-work scheduling, recovery,
  reconciliation, progress aggregation, setup cleanup, and reports.
- Endpoint services own endpoint-local filesystem work and write endpoint-work progress/result
  artifacts.
- Endpoint-work requests are signed by the trusted orchestrator and validated by endpoint id before
  local I/O.
- Optional restricted-path policy remains endpoint-local and fail-closed.
- Destination finalization requires destination-local checksum verification and destination
  precondition recheck.
- Active target: preparation should become folder-pair/root granular, with endpoint-owned
  per-volume scheduling. Same-volume endpoint-local work is sequential; different endpoint-local
  volumes may run concurrently. Windows volume identity is the preferred lane key when available.
- Active target: Step 1 preparation progress should distinguish metadata scanning from content
  hashing and stop using `Read` for metadata enumeration.

## Recent Completed Work

- Public service roles are `orchestrator` and `endpoint`.
- WPF uses `--orchestrator-url`.
- Orchestrator service configuration uses endpoint root maps.
- Orchestrator-named control clients, HTTP endpoints, hosted service, plan submission, recovery, and
  reconciliation types are in place.
- Endpoint role runs endpoint-work processing and recovery only.
- Setup cleanup and reports describe endpoint-work artifacts.
- Topology cleanup, code review, architecture review, integrated verification, and plan completion
  were performed before the plan was moved to `completed/`.
- Application version metadata and presentation test health fixtures were updated to `0.8 beta`.
- Recent WPF polish simplified Step 1/Step 2 labels, improved plan-review row/detail behavior, and
  moved deep verification into an endpoint-local, Step 3-style details surface.
- A new active implementation plan was created for the endpoint preparation pipeline and
  volume-lane scheduler.
- Documentation refresh recorded the active plan and current implementation gaps in `README.md`,
  `docs/`, and `.ai/context/`.

## Recent Decisions

- Endpoint services own endpoint-local preparation scheduling and resource protection.
- The orchestrator owns preparation policy: which roots to scan, when pairs are ready, which
  targeted hashes are required, and final plan assembly.
- Same endpoint-local volume work should be sequential; different endpoint-local volumes may run
  concurrently.
- Windows volume identity is the preferred work-lane key when it can be resolved; drive root,
  UNC/share root, or a conservative normalized root key are fallbacks.
- Fast compare is metadata comparison: relative path, file size, and modified timestamp. It should
  not hash content unless an explicit per-file checksum override requires it.
- Checksum compare and deep verification read file contents endpoint-locally to hash them.
- Step 1 should distinguish metadata scanning from content hashing and should not call metadata
  enumeration `Read`.

## Important Files

- `AGENTS.md`
- `Directory.Build.props`
- `README.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-UIBehaviour.md`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- `.ai/standards/architecture-principles.md`
- `.ai/standards/service-and-job-design.md`
- `.ai/standards/ui-design-standards.md`
- `.ai/standards/ui-mechanics.md`
- `src/AegisSync.Service/Program.cs`
- `src/AegisSync.Service/Roles/OrchestratorHostedService.cs`
- `src/AegisSync.Service/Roles/EndpointHostedService.cs`
- `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs`
- `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
- `src/AegisSync.Application/Services/EndpointWorkService.cs`
- `src/AegisSync.Application/Services/EndpointWorkRecoveryService.cs`
- `src/AegisSync.Application/Services/RunPreparationDirector.cs`
- `src/AegisSync.Application/Services/WizardTaskService.cs`
- `src/AegisSync.Application/Services/EndpointWorkRunner.cs`
- `src/AegisSync.Application/Services/OrchestratorJobReconciliationService.cs`
- `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
- `src/AegisSync.Infrastructure/Endpoint/FileEndpointRunPreparationWorker.cs`
- `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
- `src/AegisSync.Infrastructure/Endpoint/HmacEndpointWorkTrustService.cs`
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- `src/AegisSync.Presentation/ViewModels/SettingsViewModel.cs`
- `tests/AegisSync.Presentation.Wpf.Tests/AegisSyncProcessHarness.cs`
- `.ai/implementation-plans/active/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`

## Current Working Tree

At handoff generation time, `git status --short` showed documentation/context changes only:

- `.ai/context/HANDOFF.md`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- `README.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/PROJECT-GUIDE.md`

No C# source files were modified by the documentation refresh.

## Verification Already Performed

- The cleanup plan's staged source/test scans, code review, architecture review, and integrated
  verification completed before the plan was moved to `completed/`.
- For the `0.8 beta` version update:
  - `dotnet build AegisSync.slnx -nodeReuse:false -p:UseSharedCompilation=false -m:1` passed.
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false -m:1` passed.
  - Built WPF DLL version info reported `FileVersion 0.8.0.0` and `ProductVersion 0.8 beta`.
  - A tight stale-version search found no prior application-version references.
- For the recent Step 1 ETA/label polish before the documentation refresh:
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore --filter "FullyQualifiedName~WizardStepViewModelsTests" -nodeReuse:false` passed.
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore -nodeReuse:false` passed.
  - `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false` passed.
- For the documentation refresh:
  - `git status --short` was checked.
  - Consistency searches were run for stale active-plan claims, old Step labels, `Read:` references,
    and scheduler-hardening wording.
  - Referenced documentation files and the active plan path were checked for existence.
  - Build/tests were not run because the refresh was documentation-only.

## Known Risks / Gaps

- The active endpoint preparation pipeline is not implemented yet.
- Current preparation still uses broad endpoint/side batching and `Task.WhenAll`.
- Current Step 1 preparation progress still projects metadata and hashing through overloaded
  counters, and tests still expect `Read:` wording.
- The next implementation stage changes public progress DTO semantics and UI text; keep it tightly
  tested and stop for review after Stage 1.
- Do not convert endpoint-local scheduling into orchestrator policy. The endpoint owns local work
  ordering; the orchestrator owns sync decisions.

## Recommended Next Steps

1. Continue the active implementation plan with `.ai/skills/plan-runner.md`, starting at Stage 1.
2. Keep Stage 1 focused on the progress contract and terminology split before changing endpoint
   scheduling.
3. Stop at the plan's review checkpoints, especially after Stage 1, Stage 2, Stage 4, and Stage 5.
4. Run full solution tests after meaningful source or project-file changes.
5. Plan future work separately for bounded concurrent execution, delete/quarantine/rename phases,
   two-way sync, and Windows service installation/operator packaging.

## Read Next Time

Before continuing implementation, read:

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- `.ai/standards/service-and-job-design.md`
- `.ai/implementation-plans/active/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`
- `.ai/skills/plan-runner.md`

## Pitfalls

- Do not ask the user for generic approval between plan-runner stages; continue until a real
  decision, failed verification, or environment blocker appears.
- Do not reintroduce compatibility aliases or transitional artifact assumptions.
- Do not make WPF perform endpoint-local filesystem work.
- Do not let endpoints decide sync policy.
- Do not mark endpoint success without terminal endpoint-work result evidence.
- Do not describe the active preparation pipeline as implemented until the code and tests have
  actually been changed.
- Do not call metadata enumeration `Read` in new user-facing Step 1 wording.
