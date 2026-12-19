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

Saved left-to-right pairs propose removal of right-only items. Complete endpoint inventories and file metadata feed
explicit right-side file and directory actions into Review. **Run** approves the included actions and
the associated safety assessment. FIREBIRD checks the reviewed source paths, and AEGIS verifies and
removes the approved destination items. Recycled files and permanent fallback have distinct outcomes
in the run report.

See the [safety requirements](AegisSync-SafetyRequirements.md#sr-file-006---destructive-operations-are-explicit)
and [mirror recovery design](AegisSync-ResumeRecoveryDesign.md#mirror-removal-recovery).

### Phase 11 - One-way right-to-left

Status: implemented. Live acceptance is pending.

Right-to-left defaults to using the version on AEGIS and applying changes on FIREBIRD.
It supports reviewed destination-only removals, destination-local checksum verification of transfers, and the same approval and recovery
workflow as left-to-right. Mixed-direction jobs use each pair's own receiver for capacity and staging.
See the [Phase 11 verification plan](../.agents/implementation-plans/active/2026-12-13-one-way-right-to-left.md).

### Phase 12 - Baseline state for two-way sync

**Status** Implemented. Live two-host acceptance is pending.

The first comparison captures both sides of a two-way pair using the run's Fast or Checksum selection.
Review shows differences, supports choices at folder and file level, and offers **Refresh**. All conflicts
must be resolved before the run can start. Switching a Fast pair to Checksum without a valid checksum
baseline starts a fresh comparison of equal-size counterparts. Other files use recorded metadata. See the
[Phase 12 and 13 decisions](../.agents/implementation-plans/completed/2026-12-14-two-way-sync.md#recorded-decisions).

### Phase 13 - Two-way plan generation and execution

**Status** Implemented. Live two-host acceptance is pending.

AegisSync compares both sides against their recorded baseline. Operators can choose either
direction for conflicts or apply the baseline comparison again to the selection. A confirmed
deletion propagates when the surviving item is unchanged.
An explicit direction from a missing side likewise plans a deletion. Use the Recycle Bin with permanent
fallback. A missing drive requires operator intervention. A folder confirmed missing on a reachable
drive enters deletion comparison, including the counterpart configured root when its tree qualifies
for removal. Review lists file deletions individually and lets the operator change a deletion to a copy
back to the missing side. Preserve folders with surviving files. Retain the saved pair when the approved
run leaves both folders absent. If either folder reappears, plan creation of its missing counterpart for
approval. Renames appear as deletion and addition in the first release. Successful copies, removals,
and directory changes update the selection inventories to form the next baseline. At completion
the endpoints check the roots without scanning the trees again.
See the [live acceptance instructions](../.agents/implementation-plans/completed/2026-12-14-two-way-sync.md#final-user-test-instructions).

### Phase 14 - Operational hardening

**Status** Implementation and local checks complete. Windows installation, service lifecycle
and separate-host acceptance remain pending on FIREBIRD and AEGIS.

- [14A](../.agents/implementation-plans/active/2026-12-14-acceptance-installer.md) provides one
  Windows x64 installation set for the desktop, CLI, Orchestrator and endpoint roles.
  Every selection includes the illustrated installation, user and administrator guides.
- [14B–D](../.agents/implementation-plans/completed/2026-12-14-operational-hardening.md)
  adds fair turns for queue and observation work, cached health observations, CLI maintenance
  checks, read-only cleanup previews and the [operator guide](AegisSync-Operations.md).
  Calendar-based job submission remains in the backlog.

### Phase 15 - Architecture and safety hardening

[Implementation and acceptance checks](../.agents/implementation-plans/completed/2026-12-14-architecture-and-safety-hardening.md).
Local implementation covers strict storage admission, endpoint writer approval, recreated root
identity, recovery of inactive claims, bounded observation, release of completed batch state,
receiver-aware progress, validated reports, historical identity and fresh Review.

### Phase 15B - Code review remediation and recovery hardening

[Implementation and acceptance checks](../.agents/implementation-plans/completed/2026-12-14-phase-15b-code-review-remediation.md).
Phase 15B covers the 13 review findings. It checks endpoint evidence, recovery after publication,
two-way root continuity, selection changes during job control and cleanup identity. It preserves
failed submissions and verification details and streams final reports from a single journal pass.
Use the same Phase 15B build on both machines. Installed-service and separate-machine acceptance are pending.

The [Review direction override follow-up](../.agents/implementation-plans/completed/2026-12-14-review-direction-overrides.md)
lets the operator select either direction or baseline comparison for files and folders.
The job's configured direction supplies the defaults for other rows.

The [Review simplification follow-up](../.agents/implementation-plans/completed/2026-12-14-review-direction-simplification.md)
covers Refresh retries, filtered folders, matching content, and route-specific ETA history.
Implementation and local verification are complete. Attended and separate-machine acceptance
of these changes are pending.

### Scan efficiency and progress accuracy

**Status** Implemented and verified locally. Attended installed-service and two-host acceptance remain pending.
The [completed plan](../.agents/implementation-plans/completed/2026-12-17-scan-efficiency-and-progress-accuracy.md)
records one fewer recursive walk for each affected hash request. The preparation summary counts
confirmed hashes and their bytes separately from inventory totals. Drift checks and root-only
two-way settlement are preserved. Admission and history costs were measured for future work.

### Phase 16 - Arbitrary endpoints and endpoint-based licensing

**Status** Planned. [Implementation stages and decisions](../.agents/implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md).
The current build still binds FIREBIRD to the left and AEGIS to the right. The
[Community and Professional licenses](../LICENSE) are in place. Endpoint registration,
capacity tracking and certificate checks remain planned.

Let operators register any number of named endpoints and choose two per folder pair.
For example, one job can synchronize A with B and B with C. The same B endpoint counts
once. Every approved action must retain its exact endpoint identities through restart.

- **16A–B** Characterize current deployments and add secure endpoint registration, generic
  service installation, retirement and replacement.
- **16C–D** Bind profiles, Review, verified history, signed work, controls and recovery to
  the chosen pair. Provide a checked upgrade path for FIREBIRD and AEGIS.
- **16E** Add endpoint selection and management to the desktop and CLI.
- **16F–G** Implement offline entitlement checks and endpoint assignments. The Professional
  base includes three endpoints. Community-only endpoints are exempt. Count a mixed-use
  endpoint once. The desktop, CLI and Orchestrator are free.
- **16H** Verify upgrades, multi-host operation and licensing independently of storefront
  selection. Follow the [acceptance walkthrough](../.agents/implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md#final-user-test-instructions).

### Phase 17 - Diagnostics and finished-solution documentation

The [User Manual](AegisSync-UserManual.md), [Installation Guide](AegisSync-InstallationGuide.md)
and [Administrator's Guide](AegisSync-AdministratorsGuide.md) cover 0.98 beta. Performance
diagnostics and revisions for the finished solution remain future work.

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
- revise the User Manual for the finished solution, including profiles, folder pairs,
  review-plan workflow, run execution, progress/ETA semantics, reports, retained runs, setup cleanup,
  deep verification, and diagnostics;
- update the Installation Guide for the final kit, endpoint registration and license management;
- revise the Administrator's Guide for the finished solution, including service roles,
  orchestrator/endpoint topology, pairing/trust, configuration, job/profile/report/performance-history
  artifacts, backup/restore, scheduler/maintenance, troubleshooting, and diagnostic workflows;
- add acceptance tests for command parsing, output shape, and non-destructive benchmark behavior.

## Job scheduling decision · implemented locally

The current release target allows only one active job per Orchestrator and one active job
per endpoint. Separate endpoints do not allow a second job on the same Orchestrator.
An active preparation or Review session also blocks a competing start until it finishes
or the Orchestrator establishes abandonment. Log confirmed abandonment and clean up only
the session's unreferenced temporary files. Protect outstanding endpoint work separately.
Independent files within the same job may continue while a file is locked.
See the [whole-solution remediation plan](../.agents/implementation-plans/completed/2026-12-18-whole-solution-remediation.md).

## Backlog

- Allow several jobs to use the same endpoint concurrently. Define safe ownership,
  resource limits and restart behavior before relaxing endpoint exclusivity.
- Allow one Orchestrator to run several jobs concurrently, including jobs using distinct
  endpoints. Define scheduling, admission and recovery before relaxing Orchestrator exclusivity.

- Add two right-click actions for files in the Review pane, using the side clicked (left or right).
  - **Open file** opens the file in its default application.
  - **Open File Explorer to filepath** opens the containing folder with the file selected.
- Revisit whether independent, approved changes can run while other conflicts remain unresolved.
- Add positive and negative file lists with wildcard patterns. With a positive list configured, sync
  only matching files. Always exclude files that match the negative list.
- Detect and propagate true file and folder renames as rename actions.
- Add scheduled jobs.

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
