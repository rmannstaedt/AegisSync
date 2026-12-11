# Phase 9.1 Architecture Review - Live Execution Progress and ETA

Archived: focused review artifact from the Phase 9.1 work. Current progress behavior belongs in
`docs/PROJECT-GUIDE.md`, `docs/AegisSync-ImplementationPlan.md`, and `.agents/context/progress.md`.

Date: 2026-05-29

Scope: focused review for Phase 9.1 live execution progress, current/rolling MB/s, and ETA. This is not a full-system architecture review.

## Overall Verdict

Phase 9.1 is architecturally sound if implemented as master/Application-owned observability.

The live progress feature should measure work inside the existing service-owned execution path, expose a UI-neutral progress snapshot through the master control surface, and let WPF display that snapshot. It should not move transfer, hashing, verification, finalization, ETA calculation, or log replay ownership into Presentation.

The most important boundary is this:

```text
Execution and progress calculation: Application/master service
Filesystem and streaming mechanics: Infrastructure behind Application ports
Display and polling: Presentation/WPF
Durable correctness state: existing action/event/job artifacts
High-frequency live samples: throttled side channel, not action-event spam
```

## Strengths

- The current topology already matches the feature: WPF observes the master over `IMasterControlClient`, while the master service owns execution and durable job state.
- The existing plan model already knows actions, expected file sizes, action types, approvals, and folder-pair context. That gives the estimator useful planned work before execution starts.
- `StagedTransferExecutor` already has explicit copy, staged, destination-verifying, finalized, skipped, failed, and verification-failed state transitions.
- `SystemFileSystem.CopyWithHashAsync` already streams in fixed-size buffers and tracks `totalWritten`, so live copy sampling can be added without changing the core copy model.
- `StreamingSha256HashCalculator.ComputeAsync` already streams endpoint verification reads, so verification sampling has an obvious future hook.
- `ActionEvent.Details` gives durable state transitions structured fields, while still allowing progress samples to remain separate from the append-only state log.
- The WPF job details surface already polls the master and displays one live row per file. Phase 9.1 can extend that display without making WPF perform backend work.

## Risks And Drift Findings

### High

1. UI-owned ETA or progress reconstruction would violate the architecture.

   WPF must not parse event messages, replay job logs, inspect job folders, read endpoint artifacts, or compute ETA from raw files. That would conflict with `BR-SERVICE-001`, `BR-SERVICE-002`, and `SR-UI-001`.

   Smallest safe direction: expose `SyncProgressSnapshot` or equivalent from Application/master-service code and bind WPF to that.

2. Writing one action event per byte sample would pollute durable job state.

   The action event log is currently the durable state-transition source for job reconstruction. High-frequency progress samples would make logs large, slower to replay, and semantically noisy. That risks weakening the clarity of `SR-JOB-002`.

   Smallest safe direction: keep action events for state transitions only. Publish in-flight byte samples through a throttled in-memory or coarse persisted progress side channel.

3. Endpoint verification progress can be misleading if cross-machine timing is treated as precise.

   The endpoint service verifies and finalizes locally. The master observes endpoint result artifacts by polling. Comparing endpoint timestamps and master timestamps as if clocks are perfectly synchronized would produce fragile throughput and ETA values.

   Smallest safe direction: for Phase 9.1, label endpoint verification ETA as lower confidence unless endpoint-side live hash progress is explicitly reported through a safe, structured mechanism. Completed endpoint durations may seed estimates, but the UI should remain honest when data is thin.

### Medium

1. Extending filesystem ports with UI-shaped progress types would blur layers.

   `IFileSystem.CopyWithHashAsync` and `IHashCalculator.ComputeAsync` are good hooks, but they should not know about WPF, view models, text labels, or UI DTOs.

   Smallest safe direction: define an Application-owned progress sink/sample contract, and let Infrastructure call it from streaming loops.

2. `JobStatusDto` may become overloaded.

   `JobStatusDto` currently reports job state counts and control flags. Adding rates, bytes, ETA, confidence, current phase, and current action details may make it a mixed status/progress/event DTO.

   Smallest safe direction: prefer a focused progress endpoint/model such as `/jobs/{runId}/progress` and `JobProgressSnapshotDto`. Extending `JobStatusDto` is acceptable only if the added fields stay cohesive and do not carry event-log rows.

3. Grouped multi-folder-pair runs need explicit aggregation semantics.

   The UI currently aggregates child run status counts for a group. Progress/ETA aggregation is more subtle: two folder-pair runs may be in different phases or speeds.

   Smallest safe direction: keep per-child progress snapshots and derive group totals by summing actions/bytes. For ETA, use conservative wording unless execution is known to be sequential or parallel. Do not pretend one exact bottleneck exists when child runs differ.

4. Resume, pause, and cancel must not make progress stale or authoritative.

   After a restart or resume, in-memory live samples may be missing. Cancellation and interruption must remain explicit job states, not just a progress display issue.

   Smallest safe direction: after restart/resume, rebuild durable action state from existing logs and restart live sampling from current work. ETA should fall back to `estimating...` until enough fresh samples exist.

5. Historical performance storage is useful but should not be part of the first implementation.

   The performance design includes history, buckets, anomaly detection, and diagnostics. Implementing those before live progress would add persistence and migration complexity with little immediate user value.

   Smallest safe direction: complete live sampling, progress snapshot, basic ETA, and WPF display first. Add history later only after the live model has proven useful.

### Low

1. MB/MiB wording needs a deliberate choice.

   The UI request says MB/s. Internally the code uses byte counts. The display should choose a clear label and format consistently.

2. Progress snapshots should not create excessive generated artifacts.

   If coarse persistence is added, keep retention and schema simple. Avoid a new file per tick.

3. User-facing state names should continue to be translated from internal state names.

   The recent display improvement changed messages such as "Endpoint finalized" to user-understandable text. Phase 9.1 should keep that pattern for phases and ETA confidence.

## Affected Files Or Areas

- Domain:
  - No new Domain dependency should be needed.
  - Avoid putting UI progress formatting, HTTP DTOs, or filesystem measurement implementation in Domain.
- Application:
  - New progress snapshot model and estimator belong here.
  - New progress sink/sample contract can live here if Infrastructure streaming loops need to publish samples.
  - `StagedTransferExecutor`, `MasterStagingService`, and status/progress services are the main ownership area.
- Infrastructure:
  - `SystemFileSystem.CopyWithHashAsync` is the main copy sampling hook.
  - `StreamingSha256HashCalculator.ComputeAsync` is the main verification sampling hook.
  - Infrastructure should implement streaming mechanics, not ETA policy.
- Service host / HTTP:
  - `MasterHttpEndpoints` should expose progress through a thin endpoint or cohesive DTO extension.
  - Endpoint-side reporting must preserve trust, ready-marker, and finalization safety.
- Presentation:
  - `IMasterControlClient` can gain a progress read method.
  - `JobDetailsViewModel` should project the progress model into user-facing strings.
  - WPF code-behind may keep scroll/timer mechanics, but not progress calculation.
- Tests:
  - Application tests for estimator behavior and throttling contracts.
  - Infrastructure tests for progress callbacks in streaming copy/hash paths.
  - Service contract tests for the progress endpoint/DTO.
  - Presentation tests for display text and `estimating...` behavior.

## Suggested Smallest Safe Changes

1. Add a UI-neutral Application model.

   Suggested shape: `SyncProgressSnapshot` or `JobProgressSnapshot` with run id, captured time, phase, action counts, copied/verified bytes, current rate, one-minute average rate, ETA range/confidence, current action id/path, and a user-neutral message.

2. Add a throttled progress sink in Application.

   Suggested shape: a small `ITransferProgressSink` or similar contract that accepts byte samples and phase markers. It should be cheap to call from buffer loops and should publish at most every 250-1000 ms.

3. Wire copy sampling through the existing staged copy path.

   `SystemFileSystem.CopyWithHashAsync` can report bytes while streaming. `MasterStagingService` or `StagedTransferExecutor` should supply the action/run context rather than making Infrastructure know job semantics.

4. Keep the action event log focused on durable state transitions.

   Use existing events for `Approved`, `CopyingToStaging`, `CopiedToStaging`, `DestinationVerifying`, `Finalized`, `Skipped`, and failure states. Do not append one event per progress sample.

5. Expose progress through the master control surface.

   Prefer a focused endpoint such as `/jobs/{runId}/progress` and a matching `GetProgressAsync` on `IMasterControlClient`. If the implementation extends `/jobs/{runId}`, keep progress fields cohesive and avoid mixing in file-event rows.

6. Display progress in WPF as a projection only.

   `JobDetailsViewModel` should format current MB/s, last-minute MB/s, ETA, copied/verified bytes, and confidence from the snapshot. It should not compute ETA by inspecting files or parsing event messages.

7. Handle grouped runs explicitly.

   Fetch or derive progress per child run, then show group totals. Use cautious ETA wording when children have different phases or confidence levels.

8. Delay historical performance storage.

   Keep Phase 9.1 limited to live progress and basic ETA. Add history, buckets, anomaly detection, and diagnostics after the live snapshot contract is stable.

## Relevant Rule IDs

- `BR-JOB-002`: jobs can span long periods and must not depend on the UI remaining open.
- `BR-SERVICE-001`: UI controls and observes; services execute.
- `BR-SERVICE-002`: the master service owns execution, transfer, job state, resume, coordination, and execution logs.
- `BR-ARTIFACT-001`: artifacts should be inspectable.
- `BR-ARTIFACT-002`: artifact format changes need care.
- `SR-VERIFY-001`: copy completion is not verification.
- `SR-VERIFY-003`: no finalization without destination-local checksum match.
- `SR-STAGE-004`: endpoint services must not process staged payloads without a valid ready marker.
- `SR-STAGE-005`: ready marker only after payload copy is complete and closed.
- `SR-JOB-002`: persist per-action state transitions for restart reconstruction.
- `SR-JOB-005`: cancellation, interruption, retry, failure, and pending states should be explicit.
- `SR-UI-001`: UI must not perform long-running transfer, hashing, verification, finalization, durable job execution, or resume logic.

