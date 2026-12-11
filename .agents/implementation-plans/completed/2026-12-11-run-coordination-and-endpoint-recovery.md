# Run Coordination and Endpoint Recovery

Status: Completed
Created: 2026-12-11
Last updated: 2026-12-11
Plan file: `.agents/implementation-plans/completed/2026-12-11-run-coordination-and-endpoint-recovery.md`

## Goal

Resolve the four follow-up findings on run conflicts, source staging outages, preparation
cancellation, and control delivery. Use the existing Orchestrator, endpoint, and WPF boundaries.

## Decisions and boundaries

- The first authorized dispatch acquires the path reservation. An overlapping submission is
  rejected before endpoint work is published. Shared reads and disjoint writes can proceed.
  Reservations apply to all submit channels and last through paused and deferred execution.
- The persisted approved job and dispatch proof are the reservation. Check and create it under
  the shared setup work gate. Final job publication releases the reservation.
- A transient source staging storage failure waits with a durable retry time. Keep completed
  proofs and the remaining row retry budget. Permanent file failures retain the existing checks.
- Preparation and deep-verification cancellation is durable. Track actual endpoint operations
  before publication. Keep the wizard task pending until the endpoint work settles.
- Dispatch signed controls independently per endpoint. Aggregate acknowledgment remains tied to
  the effective run or task revision. Existing pause and resume semantics apply to submitted runs.
- Large-plan Review and report memory are outside this implementation. Record a backlog
  measurement in project progress. Physical H: acceptance remains in the endpoint recovery plan.

No material decision needs user input before implementation.

## Related guidance

[System Architecture](../../../docs/AegisSync-SystemArchitecture.md) ·
[Resume and Recovery](../../../docs/AegisSync-ResumeRecoveryDesign.md) ·
[Safety Requirements](../../../docs/AegisSync-SafetyRequirements.md) ·
[UI Behavior](../../../docs/AegisSync-UIBehaviour.md)

## Stages

### Stage 1 — Cross-run path reservations

- [x] Reuse approved target overlap rules at the common execution admission boundary.
- [x] Serialize the active path check and durable dispatch claim before publishing endpoint work.
- [x] Verify conflicting or recoverable work and disjoint concurrency.

Review Application policy and submission/recovery ownership. Keep job-event writer locks per run.
Focused verification covers submission tests and the persisted job store.

### Stage 2 — Source staging storage recovery

- [x] Classify storage interruptions without weakening source, trust, or checksum checks.
- [x] Record and respect a resumable retry delay. Skip completed source proofs and preserve
  the row retry budget.
- [x] Verify a temporary staging exception, prior successful rows, retry after service restart,
  and correct handling of permanent failures.

Use the existing endpoint runner and signed request. Verify endpoint state and source/destination settlement.

### Stage 3 — Independent control delivery

- [x] Give each endpoint an independent, bounded control-delivery loop.
- [x] Acknowledge a run revision only after the required endpoint evidence for that revision.
- [x] Verify a stalled peer, a later command to the healthy endpoint, and superseded acknowledgments.

Use one signed control protocol. Keep transport delivery independent of Orchestrator status reads
and preserve the existing durable intent as the authoritative operator decision.

### Stage 4 — Preparation and deep-verification cancellation

- [x] Persist endpoint operation registrations and cancellation intent for wizard tasks.
- [x] Stop queued and in-flight preparation with signed endpoint cancellation and settle
  cancellation across Orchestrator and endpoint restarts.
- [x] Keep cancelled status and cleanup eligibility aligned with durable endpoint evidence.
- [x] Verify cancellation during real endpoint hashing, reconnect, and races with publication.

The Orchestrator owns wizard task status and the endpoints own local I/O and terminal evidence.
Use the independent delivery loops established in Stage 3.

### Stage 5 — Integrated verification and documentation

- [x] Review the changes at each ownership boundary and refresh the relevant docs.
- [x] Build and test the solution and check plan/source references.
- [x] Record the large-run memory backlog test and archive this plan with its solution entry.

## Final User Test Instructions

Use PowerShell and the .NET 11 SDK from the repository root.

```powershell
Set-Location -LiteralPath 'D:\Visual Studio\AegisSync'
dotnet build AegisSync.slnx -m:1 -nodeReuse:false -p:UseSharedCompilation=false --nologo
dotnet test AegisSync.slnx --no-build -m:1 -nodeReuse:false --nologo
```

The automated checks use disposable paths. They exercise overlapping submissions, reservation
recovery and release, staged-proof reuse after a storage interruption, independence of endpoint
controls, cancellation during hashing, and cancellation settlement after a spool reconnect.
For the state and results, see the tests
[SeparateSubmissions_CannotDispatchOverlappingWorkAndRecoverTheReservationFromDisk](../../../tests/AegisSync.Service.Tests/OrchestratorHttpContractTests.cs),
[EndpointWorkServiceTests](../../../tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs),
[OrchestratorControlDeliveryTests](../../../tests/AegisSync.Service.Tests/OrchestratorControlDeliveryTests.cs),
and [Wizard task HTTP cancellation tests](../../../tests/AegisSync.Service.Tests/OrchestratorEngineHttpContractTests.cs).

Physical acceptance is pending. Use the same build for all three roles in the
[isolated two-pair stack on H:](../../../docs/PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h).

1. Prepare and review two disposable jobs where one job writes into the other's source. Start
   the source-reading job, then submit the writer while the first run is active. The second job
   should record a conflict in its final reports under the dated test root's `Jobs` directory.
2. Cancel a checksum preparation or deep-verification task during hashing. Check that the task
   shows **Cancelling** until it has stopped and then **Cancelled**. The test `Scratch` directory
   contains the wizard task state. The endpoint folders hold the completed results and control tickets.
3. Keep the dated root and service logs until the outcomes have been recorded. Close the test app
   and the three test consoles when finished. Follow the
   [physical recovery plan](../active/2026-06-14-endpoint-autonomous-restore-recovery-plan.md)
   for the transfer interruption and restart sequence.

## Runner state

Next stage: None. Implementation and automated verification are complete.

## Completion log

- 2026-12-11 Preflight confirmed the current approval, resume, and operator-control rules.
- 2026-12-11 Stage 1 passed 78 submission and Orchestrator contract tests. A simultaneous
  conflicting submit lost the reservation. A fresh processor honored the recorded reservation,
  dispatched disjoint work, and dispatched the previously conflicting work after release.
- 2026-12-11 Stage 2 passed 83 endpoint and reconciliation tests. A transient staging
  interruption left a durable retry schedule, preserved a completed source proof, and resumed
  after restart without consuming a file failure attempt. The artifact round-trip test is included
  in the integrated run.
- 2026-12-11 Stage 3 passed five focused tests, including delivery of a newer cancel revision to
  FIREBIRD while an earlier delivery to AEGIS was stalled, persisted partial acknowledgments, and
  the storage retry artifact round trip.
- 2026-12-11 Stage 4 exercised signed control of a queued preparation, active hashing in both
  run preparation and deep verification, persisted per-endpoint receipts after a task-store reopen,
  and cancellation while the AEGIS spool was unavailable. FIREBIRD stopped before reconnect,
  and the task stayed **Cancelling** until the remaining endpoint was reachable.
- 2026-12-11 Stage 5 passed the solution build with zero warnings and errors and the full default
  suite with 1,119 passing tests. The sandboxed run denied temporary junction, hard-link, and
  named pipe creation. The rerun with those resources available passed all three checks.
  The opt-in deep-verification performance check and three WPF smoke tests were skipped in that
  run. The separate `RunPreparationViewModelSmokeTests` run with
  `AEGISSYNC_RUN_UI_TESTS=1` passed against isolated services. Two interactive WPF checks and
  physical H: acceptance remain pending.
- 2026-12-11 The UI review traced **Cancelling** through the preparation polling loop and the
  deep-verification details. The architecture, recovery, and UI docs now describe the durable
  states. The [500,000-action memory measurement](../../context/progress.md#known-future-work)
  remains a backlog test.
