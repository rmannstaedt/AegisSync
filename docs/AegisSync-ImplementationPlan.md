# AegisSync Implementation Plan

This document summarizes the durable product implementation path after the topology cleanup.
Detailed run-by-run implementation plans live under `.agents/implementation-plans/`.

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

Status: implemented in the managed left-to-right workflow.

The desktop app defaults new left-to-right folder pairs to **Mirror**. Complete endpoint inventories and checksum evidence feed
explicit right-side file and directory actions into Review. **Run** approves the included actions and
the associated safety assessment. FIREBIRD checks the reviewed source paths, and AEGIS verifies and
removes the approved destination items. Recycled files and permanent fallback have distinct outcomes
in the run report.

See the [safety requirements](AegisSync-SafetyRequirements.md#sr-file-006---destructive-operations-are-explicit)
and [mirror recovery design](AegisSync-ResumeRecoveryDesign.md#mirror-removal-recovery).

### Phase 11 - One-way right-to-left

Status: implemented. Live acceptance is pending.

Right-to-left treats AEGIS on the right as authoritative and applies approved changes on FIREBIRD.
It supports Keep, Mirror, destination-local checksum verification, and the same approval and recovery
workflow as left-to-right. Mixed-direction jobs use each pair's own receiver for capacity and staging.
See the [Phase 11 verification plan](../.agents/implementation-plans/active/2026-12-13-one-way-right-to-left.md).

### Phase 12 - Baseline state for two-way sync

Status: scope proposal awaiting decisions.

Goal: persist verified baseline state required for conflict-aware two-way sync. See the
[Phase 12 and 13 scope proposal](../.agents/implementation-plans/active/2026-12-14-two-way-sync.md#decisions-to-approve)
for initialization and settlement decisions.

### Phase 13 - Two-way plan generation and execution

Status: scope proposal awaiting decisions.

Goal: generate conflict-aware two-way plans and execute only reviewed actions. The same scope proposal
covers conflicts, deletion policy, and the first release surface.

### Phase 14 - Operational hardening

Status: future work.

Goal: productionize Windows service installation, operator docs, scheduler behavior, observability,
and maintenance workflows.

### Phase 15 - Diagnostics and finished-solution documentation

Status: future work.

Goal: add explicit performance diagnostic tooling and complete user/admin documentation for operating
the finished AegisSync solution.

Work:

- add CLI performance diagnostics under a deliberate command group, for example
  `aegissync perf benchmark-file`;
- support safe read-only benchmark modes for raw read throughput and hash throughput;
- include algorithm-aware hash benchmarking for supported checksum algorithms;
- define safety limits: diagnostics must be non-destructive, must not modify sync roots, must not
  submit jobs, and must not update performance history unless a future reviewed design adds an
  explicit import path;
- provide human-readable output and consider JSON output for admin troubleshooting and automation;
- document how to interpret diagnostics, including disk/network bottlenecks, hash bottlenecks,
  endpoint/root-specific performance, and the relationship between diagnostics, live ETA, and
  historical performance history;
- update `docs/AegisSync-CliReference.md` with command syntax, examples, exit codes, output fields,
  and non-destructive behavior;
- create complete user documentation for the finished solution, including profiles, folder pairs,
  review-plan workflow, run execution, progress/ETA semantics, reports, retained runs, setup cleanup,
  deep verification, and diagnostics;
- create complete admin documentation for the finished solution, including service roles,
  orchestrator/endpoint topology, pairing/trust, configuration, job/profile/report/performance-history
  artifacts, backup/restore, scheduler/maintenance, troubleshooting, and diagnostic workflows;
- add acceptance tests for command parsing, output shape, and non-destructive benchmark behavior.

## Risk register

- False success: mitigated by endpoint-local checksum verification plus durable endpoint item,
  source-proof, and terminal result evidence.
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
