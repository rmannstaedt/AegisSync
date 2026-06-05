# AegisSync Implementation Plan

This document summarizes the durable product implementation path after the topology cleanup.
Detailed run-by-run implementation plans live under `.ai/implementation-plans/`.

## Current architecture target

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

## Completed foundation

Implemented for the current product surface:

- scan, compare, plan, local execute, report, and deep verification;
- named profiles and multiple folder pairs;
- combined run-level WPF plan review;
- fail-closed parsing of safety-affecting values;
- terminal `Completed`, `Failed`, and `Cancelled` job states;
- durable job folders and action event logs;
- orchestrator service role;
- endpoint service role;
- endpoint-id-rooted file-based endpoint-work protocol;
- signed trusted-orchestrator endpoint-work requests;
- endpoint-local hashing, source proof, destination verification, and finalization;
- failed endpoint result and failed payload evidence;
- destination-space proof for copy actions;
- suspicious-plan guards;
- setup cleanup preview/clear for owned artifacts;
- Visual Studio launch profiles for Orchestrator plus a local endpoint-pair helper that hosts both
  Endpoint.Firebird and Endpoint.Aegis in one endpoint console.

## Guiding strategy

- Preserve Clean/Layered Architecture.
- Keep UI as control/observation only.
- Keep policy and safety gates in Application/orchestrator workflows.
- Keep endpoint services local, narrow, authorized, and fail-closed.
- Prefer inspectable JSON/JSONL/Markdown/HTML artifacts.
- Add abstractions only when they clarify ownership or protect safety.

## Remaining product phases

### Phase 9.2 - Destination-space ordering polish

Status: partly implemented for copy-action safety.

Goal: make destination-space proof and reviewed action ordering easier to understand for plans where
space-releasing actions may make later copy actions safe.

Work:

- keep current hard blocking when safety cannot be proved;
- add clearer report/UI explanation for action-order space blockers;
- revisit ordering only when the user can review and approve the changed order.

### Phase 9.3 - Bounded concurrent endpoint-coordinated execution

Status: future work.

Goal: overlap safe endpoint-coordinated work without losing ordering, progress truthfulness, or
verification guarantees.

Work:

- define bounded scheduler owned by the orchestrator;
- preserve per-action ordering requirements;
- keep endpoint progress and system progress truthful;
- ensure recovery can reconstruct in-flight operations.

### Phase 10 - Quarantine and rename-incoming policies

Status: future work.

Goal: support explicit keep-both and quarantine flows for conflicting or unsafe destination changes.

Work:

- first-class plan actions;
- reviewed UI presentation;
- endpoint-local implementation;
- traceable reports.

### Phase 10.5 - Mirror left-to-right

Status: future work.

Goal: make removal of destination extras explicit and reviewable.

Work:

- identify extras;
- generate delete/quarantine actions;
- require explicit operator approval;
- preserve suspicious-batch guards.

### Phase 11 - One-way right-to-left

Status: future work.

Goal: support the inverse one-way direction with the same safety model.

### Phase 12 - Baseline state for two-way sync

Status: future work.

Goal: persist verified baseline state required for conflict-aware two-way sync.

### Phase 13 - Two-way plan generation and execution

Status: future work.

Goal: generate conflict-aware two-way plans and execute only reviewed actions.

### Phase 14 - Operational hardening

Status: future work.

Goal: productionize Windows service installation, operator docs, scheduler behavior, observability,
and maintenance workflows.

## Risk register

- False success: mitigated by endpoint-local checksum verification and terminal endpoint results.
- Unauthorized endpoint work: mitigated by signed trusted-orchestrator requests and endpoint-id checks.
- Source drift: mitigated by source proof where endpoint-source work is used.
- Destination precondition drift: mitigated by recheck before finalization.
- Space exhaustion: mitigated by destination-space proof before copy actions.
- Suspicious mass propagation: mitigated by suspicious-plan guards.
- Cleanup mistakes: mitigated by explicit preview and owned-root boundaries.

## Testing approach

Use focused tests for each layer and full solution verification before accepting broad changes:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
```

Run opt-in WPF tests for service/UI topology changes:

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = "1"
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```
