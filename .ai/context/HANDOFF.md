# AegisSync Handoff

## Current Objective

AegisSync is in a post-cleanup verification and continuation state. There are currently no active
implementation plans under `.ai/implementation-plans/active/`.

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

## Important Files

- `Directory.Build.props`
- `README.md`
- `docs/PROJECT-GUIDE.md`
- `src/AegisSync.Service/Program.cs`
- `src/AegisSync.Service/Roles/OrchestratorHostedService.cs`
- `src/AegisSync.Service/Roles/EndpointHostedService.cs`
- `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs`
- `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
- `src/AegisSync.Application/Services/EndpointWorkService.cs`
- `src/AegisSync.Application/Services/EndpointWorkRecoveryService.cs`
- `src/AegisSync.Application/Services/OrchestratorJobReconciliationService.cs`
- `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
- `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
- `src/AegisSync.Infrastructure/Endpoint/HmacEndpointWorkTrustService.cs`
- `src/AegisSync.Presentation/ViewModels/SettingsViewModel.cs`
- `tests/AegisSync.Presentation.Wpf.Tests/AegisSyncProcessHarness.cs`

## Verification Already Performed

- The cleanup plan's staged source/test scans, code review, architecture review, and integrated
  verification completed before the plan was moved to `completed/`.
- For the `0.8 beta` version update:
  - `dotnet build AegisSync.slnx -nodeReuse:false -p:UseSharedCompilation=false -m:1` passed.
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false -m:1` passed.
  - Built WPF DLL version info reported `FileVersion 0.8.0.0` and `ProductVersion 0.8 beta`.
  - A tight stale-version search found no prior application-version references.

## Recommended Next Steps

1. Run full solution tests after any further meaningful source or project-file changes.
2. Consider a focused documentation/architecture review when new endpoint execution phases are
   added.
3. Plan future work separately for bounded concurrent execution, delete/quarantine/rename phases,
   two-way sync, scheduler hardening, and Windows service installation/operator packaging.

## Pitfalls

- Do not ask the user for generic approval between plan-runner stages; continue until a real
  decision, failed verification, or environment blocker appears.
- Do not reintroduce compatibility aliases or transitional artifact assumptions.
- Do not make WPF perform endpoint-local filesystem work.
- Do not let endpoints decide sync policy.
- Do not mark endpoint success without terminal endpoint-work result evidence.
