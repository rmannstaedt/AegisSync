# AegisSync Handoff

## Current Objective

AegisSync has completed implementation stages 1-6 of the endpoint preparation pipeline plan:

`.ai/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`

Post-completion user testing found progress and scheduling regressions. The current implementation
has been corrected so metadata progress without explicit totals stays partial, and metadata-only
endpoint preparation uses a distinct priority lane that does not wait behind same-volume content
hashing.

Current application version: **0.8 beta** (`0.8.0-beta` package metadata).

## Architecture State

- UI controls and observes through the orchestrator HTTP surface.
- Orchestrator owns policy, safety gates, durable jobs, endpoint routing, preparation
  coordination, recovery, reconciliation, progress aggregation, setup cleanup, and reports.
- Endpoint services own endpoint-local filesystem work and write endpoint-work progress/result
  artifacts.
- Endpoint-work requests are signed by the trusted orchestrator and validated by endpoint id before
  local I/O.
- Optional restricted-path policy remains endpoint-local and fail-closed.
- Destination finalization requires destination-local checksum verification and destination
  precondition recheck.
- Run preparation is now folder-pair/root granular. Endpoints schedule scan/hash work through
  endpoint-owned volume lanes. Metadata enumeration uses a distinct priority lane and does not wait
  behind content hashing for the same endpoint-local volume; heavier content-hash, transfer, and
  verification work remains bounded through endpoint I/O lanes.
- Windows volume identity is the preferred lane key when available; drive root, UNC/share root, or
  a conservative normalized root key are fallbacks.
- The orchestrator owns preparation policy: which roots to scan, when pairs are ready, which
  targeted hashes are required, skipped-pair reporting, and final plan assembly.
- Step 1 preparation progress distinguishes metadata scanning from content hashing and avoids
  `Read` for metadata enumeration.

## Recent Completed Work

- Public service roles are `orchestrator` and `endpoint`.
- WPF uses `--orchestrator-url`.
- Orchestrator service configuration uses endpoint root maps.
- Endpoint role runs endpoint-work processing and recovery only.
- Setup cleanup and reports describe endpoint-work artifacts.
- Application version metadata and presentation test health fixtures were updated to `0.8 beta`.
- Recent WPF polish simplified Step 1/Step 2 labels, improved plan-review row/detail behavior, and
  moved deep verification into an endpoint-local, Step 3-style details surface.
- Endpoint preparation pipeline stages 1-5 were implemented:
  - explicit metadata-scan/content-hash progress contract;
  - endpoint-owned per-volume preparation scheduling;
  - root-granular endpoint preparation requests;
  - pair-level orchestrator preparation pipelining;
  - skipped failed-pair results that are shown before Plan review and omitted from submitted
    actions;
  - Step 1 wording and ETA projection that no longer labels metadata enumeration as `Read`.

## Important Files

- `AGENTS.md`
- `README.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-UIBehaviour.md`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- `.ai/standards/service-and-job-design.md`
- `.ai/standards/ui-mechanics.md`
- `.ai/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`
- `src/AegisSync.Application/Services/EndpointVolumeWorkScheduler.cs`
- `src/AegisSync.Application/Services/EndpointWorkRunner.cs`
- `src/AegisSync.Application/Services/EndpointWorkService.cs`
- `src/AegisSync.Application/Services/RunPreparationDirector.cs`
- `src/AegisSync.Application/Services/WizardTaskService.cs`
- `src/AegisSync.Infrastructure/FileSystem/WindowsVolumeIdentityResolver.cs`
- `src/AegisSync.Infrastructure/Endpoint/FileEndpointRunPreparationWorker.cs`
- `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- `tests/AegisSync.Application.Tests/Services/EndpointVolumeWorkSchedulerTests.cs`
- `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
- `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
- `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
- `tests/AegisSync.Presentation.Wpf.Tests/RunPreparationViewModelSmokeTests.cs`
- `tests/AegisSync.Service.Tests/OrchestratorEngineHttpContractTests.cs`

## Verification Already Performed

For Stage 6:

- `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6Application\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  passed: 335 passed, 0 skipped.
- `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6Infrastructure\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  passed: 129 passed, 1 skipped.
- `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6Presentation\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  passed: 242 passed, 0 skipped.
- `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj --no-restore -p:OutDir="D:\Visual Studio\AegisSync\.tmp\AegisSyncStage6Service\" -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  passed: 52 passed, 0 skipped.
- Opt-in WPF smoke initially had one transient timeout in the full suite after job submission, then
  the isolated failing test passed and the full suite rerun passed: 8 passed, 0 skipped.
- `dotnet build AegisSync.slnx --no-restore -p:OutDir=C:\Tmp\AegisSyncBuild\ -p:UseSharedCompilation=false -m:1 -nodeReuse:false`
  passed with 0 warnings and 0 errors.

## Known Risks / Gaps

- The WPF smoke suite had one transient timeout waiting for a submitted job to reach `Completed`;
  it passed on immediate isolated and full reruns. Treat this as a UI smoke stability caveat, not a
  known product regression.
- The Step 1 ETA uses endpoint preparation lanes exposed by current DTOs. A future UI that needs
  raw volume-lane display would require additional service telemetry.
- Bounded concurrent endpoint-coordinated execution remains future work.
- Delete/quarantine/rename action phases remain future work.
- Two-way sync with baseline state remains future work.

## Recommended Next Steps

1. Finish Stage 6 by updating the active plan's runner completion block and final user test
   instructions.
2. Run documentation consistency checks and `git diff --check`.
3. Ask Ruben to approve moving the active plan to `completed/`.
4. After approval, move the plan from `active/` to `completed/` and update solution/documentation
   bookkeeping if needed.

## Pitfalls

- Do not reintroduce compatibility aliases or transitional artifact assumptions.
- Do not make WPF perform endpoint-local filesystem work.
- Do not let endpoints decide sync policy.
- Do not mark endpoint success without terminal endpoint-work result evidence.
- Do not call metadata enumeration `Read` in user-facing Step 1 wording.
