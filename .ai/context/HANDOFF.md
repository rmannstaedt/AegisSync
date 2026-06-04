# AegisSync Handoff

## Current objective

The current active plan is
`.ai/implementation-plans/active/2026-06-04-orchestrator-endpoint-topology-cleanup-plan.md`.
It is being executed with `.ai/skills/plan-runner.md`.

The cleanup goal is a no-compatibility topology:

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

The user has explicitly decided that old jobs, old artifacts from transitional protocols, old role
aliases, and singular endpoint-root assumptions do not need to be preserved.

## Architecture state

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

## Work completed in the active cleanup

- Public service roles are `orchestrator` and `endpoint`.
- WPF uses `--orchestrator-url`.
- Orchestrator service configuration uses endpoint root maps.
- Orchestrator-named control clients, HTTP endpoints, hosted service, plan submission, recovery, and
  reconciliation types are in place.
- Endpoint role runs endpoint-work processing and recovery only.
- Setup cleanup and reports describe endpoint-work artifacts.
- Tests were rewritten around the primary topology and all Stage 8 source/test scans were clean.

## Current stage

Stage 9 is refreshing documentation, `.ai/context`, and `.ai/standards` so they describe the actual
current topology and do not reintroduce transitional assumptions.

## Important files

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

## Verification already performed before this handoff

- Domain, Application, Infrastructure, Service, CLI, Presentation, WPF opt-in, and full solution
  tests passed during earlier stages of the active plan.
- Source/test stale compatibility scans were clean after Stage 8.
- `git diff --check` passed with line-ending warnings only.

## Next steps

1. Finish documentation/context refresh and run the Stage 9 stale-term scan.
2. Update the active plan completion log for Stage 9.
3. Run `.ai/skills/code-review.md` for Stage 10.
4. Run `.ai/skills/architecture-review.md` for Stage 11.
5. Run integrated verification, smoke checks, update final user test instructions, and move the plan
   to `completed/` in Stage 12.

## Pitfalls

- Do not ask the user for generic approval between stages. The plan-runner should continue until a
  real decision, failed verification, or environment blocker appears.
- Do not reintroduce compatibility aliases or transitional artifact assumptions.
- Do not make WPF perform endpoint-local filesystem work.
- Do not let endpoints decide sync policy.
- Do not mark endpoint success without terminal endpoint-work result evidence.
