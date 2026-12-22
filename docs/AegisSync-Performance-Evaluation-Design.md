# AegisSync Performance Evaluation and ETA Design Paper

## Reproduce the RC1 preparation measurement

**Question.** How much work does AegisSync do to prepare a Fast mirror when just
one file exists only on the receiving side?

On 22 December 2026 the [service test](../tests/AegisSync.Service.Tests/TwoWayServiceTests.cs)
ran five times at revision `f29d0bc6` on one Windows host (build 26300, 20 logical
processors visible, .NET SDK 11.0.101, Release). Each test created fresh temporary
folders and local endpoint runners. Both sides had 512 matching files across 16
directories. Each file contained 1,024 copies of the letter `a`. The right side
also had `extra.txt`. The test timed the control client's preparation request,
then repeated it immediately on the same folders.

| Preparation time in milliseconds | 1 | 2 | 3 | 4 | 5 | Median |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| First request after fixture creation | 909 | 862 | 867 | 855 | 842 | 862 |
| Immediate repeat | 333 | 366 | 334 | 323 | 316 | 333 |

**All ten preparations found the same single proposed change and walked each root once.**
The test stops before approval. It measures neither transfer throughput nor the time
to verify copied bytes. Fixture creation can warm the filesystem cache. Cache state,
storage performance and background load were uncontrolled. Use the times as local
observations only. The repeat is a second request on the same build.

From the repository root in PowerShell, use the .NET 11 SDK and a fresh results directory.
The filter selects only `ScanEfficiency_LargerMirrorTiming`. No installed service is needed.

```powershell
$project = 'tests/AegisSync.Service.Tests/AegisSync.Service.Tests.csproj'
$out = "artifacts/measurements/mirror-$(Get-Date -Format yyyyMMdd-HHmmss)"
git rev-parse HEAD
dotnet --version
dotnet build $project -c Release -nodeReuse:false --nologo -v:q
if ($LASTEXITCODE) { throw 'Build failed' }
foreach ($run in 1..5) {
    dotnet test $project -c Release --no-build -nodeReuse:false --nologo -v:q `
        --filter 'FullyQualifiedName~TwoWayServiceTests.ScanEfficiency_LargerMirrorTiming' `
        --logger "trx;LogFileName=mirror-$run.trx" --results-directory $out
    if ($LASTEXITCODE) { throw "Inspect failed run $run in $out" }
    ([xml](Get-Content "$out/mirror-$run.trx" -Raw)).TestRun.Results.UnitTestResult.Output.StdOut
}
```

Keep the two series separate and take the middle reading of each sorted series.
For comparisons, record the revision, processor, storage, filesystem, SDK and load,
and keep all runs and failures. The [roadmap](AegisSync-ImplementationPlan.md#project-direction)
calls for separate two-PC results. The diagnostic commands proposed later in this
paper are unnecessary for this test.

## Design background

Status note (2026-06-14): Phase 9.1 implements live progress/ETA through UI-neutral
copy/verification progress snapshots, current and rolling 60-second rates, cautious sequential ETA
with confidence/ranges, and WPF display. The Review plan surface is the normal run-progress surface
and can display a compact overall execution-progress strip from the orchestrator snapshot while a
submitted or retained run is active. AegisSync also records inspectable per-saved-job performance
sidecars under `<ProfilesFolder>\performance`, keyed by folder pair and source/destination root
identity, and includes additive report-level performance summaries. Phase 9.2 adds hard
destination-space proof before execution for current copy plans. Optional benchmark/diagnostic
commands and complete finished-solution user/admin documentation are deferred to Phase 17 in
`docs/AegisSync-ImplementationPlan.md`. Pipelined ETA remains future work and should not be enabled
until Phase 9.3 introduces bounded concurrent staged execution.

The [adaptive ETA design](#28-adaptive-eta-from-normal-runs) specifies the planned successor to
the current journal-based progress calculation. It learns from normal runs and keeps periodic
progress work independent of the number of files in the plan.

## 1. Purpose

This paper describes a proposed design for AegisSync performance evaluation, progress estimation, and time-to-completion prediction.

The feature exists because AegisSync performs long-running file operations where users need practical answers to questions such as:

- How fast is this transfer actually going?
- Is the bottleneck hashing, source read speed, network transfer, destination write speed, or endpoint verification?
- How long is this job likely to take?
- Is this folder pair usually slow?
- Is this run abnormal compared with previous runs?
- Can AegisSync produce better estimates than Windows Explorer?

The design goal is not perfect prediction. Perfect prediction is impossible for mixed file workloads, especially across network storage. The goal is to produce estimates that are transparent, adaptive, and substantially more useful than naive byte-based estimates.

For the current implementation work, the near-term goal is narrower than the full design: expose live execution progress with current MB/s, rolling one-minute average MB/s, a cautious time-to-completion estimate, and report/sidecar performance history that can seed future estimates. Historical data is advisory only. Live rolling rates outrank historical rates as soon as they are available, and performance history must never weaken verification or safety decisions.

## 2. Background

Windows Explorer-style progress estimates are often unreliable because they usually rely heavily on recent byte throughput and remaining bytes. That works reasonably for a single large sequential file, but it performs badly when a job contains a mix of:

- very large files,
- many small files,
- nested directories,
- metadata operations,
- network latency,
- endpoint verification,
- antivirus or indexing interference,
- disk cache effects,
- destination finalization steps,
- and hashing.

AegisSync can do better because it has a structured plan. Before execution, AegisSync knows the file actions, file sizes, expected verification work, and destination endpoint. During execution, it can measure actual transfer and verification performance and adapt its estimate.

## 3. Scope

This design covers two levels of work.

The implemented live-progress and performance-history slice covers:

- lightweight live byte sampling during copy and hash loops,
- per-run progress snapshots owned by the Application/orchestrator layer,
- current MB/s for the active phase,
- rolling one-minute average MB/s,
- ETA calculation with honest `estimating...` states,
- CLI/service/WPF exposure of the same UI-neutral progress model,
- per-saved-job performance sidecars keyed by folder pair and root identity,
- report-level performance summaries and prior-history comparisons,
- tests and validation scenarios.

Later implementation work may add:

- broader use of historical data for bucket-weighted ETA,
- richer anomaly dashboarding and diagnostics,
- optional performance diagnostic commands.

This design does not cover:

- low-level OS performance counters as a first requirement,
- kernel-level disk diagnostics,
- advanced machine-learning prediction,
- partial-file resume,
- multi-machine clock synchronization beyond normal UTC timestamps,
- or replacing AegisSync's correctness model with performance heuristics.

Correctness remains primary. Performance data must never cause unsafe sync decisions.

## 4. Design Principles

1. **Correctness before speed**
   AegisSync must never skip verification or weaken safety because an estimate predicts that work will take too long.

2. **Estimate work, not just bytes**
   A job's cost is a combination of per-file overhead, bytes copied, bytes verified, job coordination, and finalization. A pure byte estimate is insufficient.

3. **Separate transfer from verification**
   Copy throughput and endpoint verification throughput are different metrics and should be measured separately.

4. **Separate phases explicitly**
   Users should know whether AegisSync is scanning, copying, waiting for endpoint verification, verifying, finalizing, reporting, or idle.

5. **Be honest about uncertainty**
   Early estimates should be broad or marked as low confidence. Avoid false precision.

6. **Use historical data carefully**
   Historical performance may seed estimates before live evidence exists, but it must not dictate correctness or hide live measurements. Live rolling rates take precedence over historical rates as soon as the run produces enough evidence.

7. **Make measurements inspectable**
   State transitions and durable summaries should remain inspectable. High-frequency byte samples should be throttled and compact, not written as one event per buffer.

8. **Keep the estimator independent of UI**
   ETA/progress calculation belongs in Application-level services/models. CLI, service status endpoints, and WPF should display it, not own it.

## 5. Work Model

AegisSync should estimate jobs as a set of planned actions. Each action may involve several types of work.

For a copy action, expected work may include:

```text
fixed action overhead
+ source read / transfer work
+ destination staging write work
+ endpoint verification read/hash work
+ finalization overhead
+ result/report overhead
```

For skipped actions, work is usually negligible after the skip decision is recorded.

## 6. Recommended First ETA Formula

For the first practical implementation, use a simple but structured estimate:

```text
remainingTime =
    remainingActionOverhead
  + remainingCopyBytes / estimatedCopyThroughput
  + remainingVerifyBytes / estimatedVerifyThroughput
  + remainingFinalizationOverhead
```

Where:

```text
remainingActionOverhead      = remaining copy/report/skip actions * observed or default overhead per action
remainingCopyBytes           = bytes not yet copied for actions requiring transfer
remainingVerifyBytes         = bytes not yet verified for actions requiring verification
estimatedCopyThroughput      = historical or observed smoothed copy throughput
estimatedVerifyThroughput    = historical or observed smoothed endpoint verification throughput
remainingFinalizationOverhead = actions awaiting finalization * observed or default finalization overhead
```

This is intentionally simple. It can be improved later with file-size buckets and endpoint-specific history.

## 7. Why Not Only `remainingBytes / currentSpeed`?

A single byte-based estimate ignores the cost of file count and per-file coordination.

These two jobs may have the same byte total:

```text
Job A: 1 file, 100 GB
Job B: 100,000 files, 100 GB total
```

They do not have the same expected runtime. Job B may be dominated by per-file overhead, directory work, antivirus hooks, endpoint markers, and result processing. AegisSync must therefore include both file-count-based and byte-based work.

## 8. File Size Buckets

A later improvement should track separate performance characteristics by file-size bucket.

The first operational bucket model should use three buckets:

```text
Tiny:  < 64 KiB
Small: 64 KiB – 32 MiB
Large: >= 32 MiB
```

For tiny files, per-file overhead usually dominates. Counting files is often more predictive
than counting bytes.

For small files, both per-file overhead and byte throughput matter. This is the mixed zone where
too-simple byte-only estimates are most likely to be misleading.

For large files, byte throughput dominates. Above roughly 32 MiB, individual file handling cost is
usually much less important than sustained copy and verification throughput, so a first estimator
should combine what might otherwise be "medium" and "large" files into one throughput-driven bucket.

The first live-progress implementation can use a single global estimate. A later historical
implementation should introduce these three buckets if estimates are poor for mixed workloads.
A future version may split the large bucket into medium/very-large sub-buckets if real observations
show materially different throughput after normalizing for bytes.

## 9. Runtime Measurements

AegisSync should collect structured measurements at runtime.

### 9.1 Per-Action Timing

For each action, capture timestamps or durations for relevant stages:

```text
Queued
CopyStarted
CopyCompleted
EndpointWorkRequestPublished
EndpointVerificationStarted
EndpointVerificationCompleted
FinalizationStarted
FinalizationCompleted
ResultObservedByOrchestrator
ActionCompleted
```

Not every phase applies to every action.

### 9.2 Throughput Samples

For copy actions:

```text
copyThroughputBytesPerSecond = bytesCopied / copyDuration
```

For endpoint verification:

```text
verifyThroughputBytesPerSecond = bytesVerified / endpointVerificationDuration
```

For source hash during transfer, do not initially model hash as a separate cost if it is performed inline with the copy stream. Its cost is included in observed copy throughput.

The first live implementation should not wait until a file completes before publishing progress. A single large file may run for minutes or hours, so the copy/hash loop should report throttled byte samples while the operation is in flight.

Suggested sampling behavior:

```text
On each buffer:
  increment in-memory byte counter

At most once every 250-1000 ms:
  publish compact progress sample
```

Do not write one action event per buffer. Do not ask the UI to repaint per buffer. The hot path should perform only cheap counter updates and occasional throttled callbacks.

For the current staged copy path, source read, destination staging write, and source hashing happen together. The live copy rate therefore means:

```text
bytes successfully streamed through the orchestrator/endpoint copy/hash loop per second
```

Endpoint verification is a separate phase. Until endpoint-side live hash sampling exists, verification rate can be estimated from completed endpoint verification durations and should be labelled with lower confidence.

### 9.3 Fixed Overhead Samples

A rough per-file overhead can be estimated by subtracting byte-dependent time from total action time:

```text
actionOverhead = totalActionDuration
               - estimatedCopyDuration
               - estimatedVerifyDuration
```

This will be noisy. It should be smoothed and bounded.

### 9.4 Live Sampling Impact

Live sampling should have negligible performance impact when throttled:

- update counters in memory during the copy/hash loop;
- publish progress snapshots no more often than a small fixed interval;
- avoid per-buffer logging, event appends, HTTP calls, or UI updates;
- avoid replaying the full event log on every progress tick;
- persist durable progress at coarse intervals or as part of normal job state, not for every buffer.

The sampling code must never affect correctness. If sampling fails, the copy, hash, verification, and finalization safety model must continue unchanged.

## 10. Smoothing

Do not base ETA on instantaneous speed alone.

Use a small set of explicit rates:

- **Current rate**: short-window live rate for the active phase, useful for answering "is anything happening right now?"
- **Last-minute average**: rolling 60-second average, useful for a calmer user-facing speed.
- **Run average**: elapsed-throughput average for reports and coarse context.

The WPF execution view should show current MB/s and last-minute average MB/s. The ETA should prefer the rolling average when available and fall back to completed-action samples or historical defaults only when live data is insufficient.

The current implementation uses an explicit sliding average for the last-minute rate. For each copy
or verification activity segment, AegisSync clips the segment to the window from the later of the
phase start time or `now - 60 seconds` through `now`, sums the overlapping bytes and seconds, and
reports:

```text
lastMinuteRate = bytesObservedInsideWindow / secondsObservedInsideWindow
```

If the window has no usable observed seconds yet, the last-minute rate is unavailable and the UI
should say `estimating` instead of inventing a speed. For ETA, the estimator should prefer this
rolling 60-second rate, then fall back to the whole-run observed rate for the same phase, and only
later use historical defaults when those are implemented.

Use an exponential moving average or similar smoothing model only where a rolling window is not
convenient, or for future historical-performance records.

Example:

```text
smoothedRate = previousRate * 0.80 + newSampleRate * 0.20
```

Alternatively, use different weights by phase maturity:

- early run: give more weight to historical estimate,
- mid-run: gradually prefer observed data,
- late run: mostly use observed data.

## 11. Confidence and ETA Ranges

AegisSync should avoid false precision.

Do not display:

```text
ETA: 17 seconds
```

when the estimate is not trustworthy.

Prefer:

```text
ETA: estimating...
ETA: about 20 minutes
ETA: 20–30 minutes
ETA: about 1 hour 10 minutes
```

### 11.1 Confidence Levels

The estimator may expose:

```csharp
public enum EstimateConfidence
{
    None,
    Low,
    Medium,
    High
}
```

Low confidence when:

- no live or historical data exists,
- too few actions have completed,
- no verification samples exist yet,
- remaining workload differs strongly from completed workload,
- throughput varies heavily,
- endpoint results are delayed or absent.

Higher confidence when:

- completed workload resembles remaining workload,
- enough copy and verification samples exist,
- throughput is stable,
- historical data matches current observations.

### 11.2 Range Calculation

A simple first range can be:

```text
Low confidence:    estimate * 0.50 to estimate * 2.00
Medium confidence: estimate * 0.75 to estimate * 1.50
High confidence:   estimate * 0.90 to estimate * 1.20
```

These multipliers should be treated as display heuristics, not precise statistical claims.

## 12. Historical Performance Per Folder Pair

AegisSync should store historical performance per folder pair and endpoint path.

The purpose is to seed estimates for future runs and identify abnormal performance.

### 12.1 History Key

Performance history should be keyed by a stable identifier that is specific enough to avoid
mixing materially different roots. The same saved job can contain one folder pair rooted on a
fast local SSD and another rooted on slow network or WORM-style storage. Those observations must
not contaminate each other.

Suggested key components:

```text
profileId
folderPairId
syncDirection
sourceEndpointId, when applicable
destinationEndpointId, when applicable
sourceRootIdentity
destinationRootIdentity
stagingVolume identity if available
hashAlgorithm
transferMode
```

At minimum:

```text
profileId + folderPairId + syncDirection + sourceRootIdentity + destinationRootIdentity + hashAlgorithm + transferMode
```

Root identity should be more stable than a display string when practical. Endpoint id, normalized
root path, share/server identity, volume identity, or another Application-defined identity may all
contribute. Literal paths may be fragile if drive letters or shares change, but paths should still
be stored as descriptive metadata for inspection.

### 12.2 Stored Metrics

For each folder-pair history record, store:

```text
sampleCount
lastUpdatedUtc
lastRunId
copyThroughputBytesPerSecondEma
verifyThroughputBytesPerSecondEma
actionOverheadSecondsEma
finalizationOverheadSecondsEma
tinyFileSecondsPerFileEma
smallFileSecondsPerFileEma
largeFileThroughputBytesPerSecondEma
failureRateEma
averageEndpointWaitSecondsEma
```

The first historical-performance implementation can store a smaller subset:

```text
sampleCount
lastUpdatedUtc
copyThroughputBytesPerSecondEma
verifyThroughputBytesPerSecondEma
actionOverheadSecondsEma
```

### 12.3 History Location

Suggested storage:

```text
<ProfilesFolder>\
  <job-name>.profile.json
  performance\
    <profileId>.performance.json
```

`<ProfilesFolder>` is already an AegisSync-owned profile root, so an additional hidden
`.aegissync` subfolder is unnecessary. The `performance` subfolder keeps mutable runtime telemetry
separate from the saved job definition while preserving an obvious relationship between the job
profile and its performance sidecar.

Do not embed performance history directly inside `<job-name>.profile.json`. The profile is the
desired job definition; performance history is mutable runtime telemetry. Keeping them separate
prevents a completed run from rewriting the job definition while still keeping the artifacts
co-located.

Start with per-job JSON sidecars unless there is a concrete reason to use SQLite. A single global
all-jobs history file is not preferred because it creates unnecessary cross-job contention,
corruption blast radius, and inspection noise.

### 12.4 History Update Policy

Update history only after a run has completed enough valid work.

Do not update history from:

- cancelled runs with too little data,
- runs dominated by failures,
- test/dry-run operations unless explicitly allowed,
- extremely small runs that produce unreliable rates,
- anomalous samples outside reasonable bounds unless marked as anomalies.

Suggested minimum for updating history:

```text
at least 5 completed file actions or at least 1 GiB copied/verified
```

These thresholds can be adjusted.

### 12.5 Anomaly Handling

A run may be unusually slow due to antivirus, disk contention, network issues, or thermal throttling.

Do not let one abnormal run destroy the historical estimate.

Use bounded updates:

```text
If new sample is more than 4x slower or faster than history,
cap its influence or mark it as anomalous.
```

Anomalies should be visible in logs/reports.

## 13. Progress Model

AegisSync should expose progress in a UI-neutral model.

Example:

```csharp
public sealed record SyncProgressSnapshot(
    string RunId,
    DateTimeOffset CapturedAtUtc,
    SyncRunPhase CurrentPhase,
    int TotalActions,
    int CompletedActions,
    int FailedActions,
    int SkippedActions,
    long TotalCopyBytes,
    long CopiedBytes,
    long TotalVerifyBytes,
    long VerifiedBytes,
    double? CurrentCopyBytesPerSecond,
    double? OneMinuteCopyBytesPerSecond,
    double? SmoothedCopyBytesPerSecond,
    double? CurrentVerifyBytesPerSecond,
    double? OneMinuteVerifyBytesPerSecond,
    double? SmoothedVerifyBytesPerSecond,
    TimeSpan? EstimatedRemaining,
    TimeSpan? EstimatedRemainingLowerBound,
    TimeSpan? EstimatedRemainingUpperBound,
    EstimateConfidence Confidence,
    string? CurrentActionId,
    string? CurrentRelativePath,
    string? Message);
```

This model can be displayed by:

- CLI,
- orchestrator service status endpoint,
- WPF UI,
- report writer.

The model should be produced by Application/orchestrator code, not by WPF. WPF should not parse action-event messages to reconstruct progress. The service has the plan, action sizes, current states, timestamps, and live byte counters, so it is the correct owner of ETA and rate calculation.

For grouped multi-folder-pair runs, the orchestrator/UI may aggregate child snapshots by summing actions and bytes while preserving per-child phase context for details. If one child is copying and another is verifying, the display should avoid pretending there is a single precise bottleneck.

## 14. Work Unit Alternative

A useful internal model is weighted work units.

Example:

```text
workUnits =
    actionBaseUnits
  + copyBytes / configuredCopyUnitSize
  + verifyBytes / configuredVerifyUnitSize
```

For example:

```text
actionBaseUnits = 1.0 per file
copy unit = 100 MiB
verify unit = 100 MiB
```

This makes progress more stable for mixed workloads.

AegisSync may expose:

```text
workCompleted / workTotal
```

for the progress bar, while separately showing:

```text
files completed
data copied
data verified
ETA
```

## 15. CLI Display

The CLI should show useful but not overwhelming progress.

Suggested periodic status:

```text
Run:        2026-05-29-001
Phase:      Copying / Endpoint verification
Files:      37 / 205 complete, 0 failed
Copied:     18.4 GiB / 91.2 GiB
Verified:   12.1 GiB / 91.2 GiB
Copy rate:  118 MiB/s
Verify:     92 MiB/s
ETA:        about 18–25 min
Current:    videos/2025/film.mov
```

Avoid writing a progress line too frequently. A reasonable default is once per second or once every few seconds.

## 16. WPF Display

The WPF UI should show progress in layers:

- overall job status,
- compact overall Review-plan progress when a submitted or retained run has live execution progress,
- files completed / total,
- copied bytes / total,
- verified bytes / total,
- current action,
- ETA with confidence/range,
- current copy and verify speeds,
- last-minute average copy and verify speeds,
- warnings if performance is abnormal.

Suggested UI labels:

```text
Copy speed: 82 MB/s now, 76 MB/s last minute
Verify speed: estimating...
ETA: estimating...
ETA: about 24 minutes
ETA: 20–30 minutes
ETA: unknown - waiting for endpoint verification sample
```

On the Review plan surface, the compact overall progress strip should use the same UI-neutral
execution-progress snapshot as the Jobs details pane. The progress percentage should be
hash-proof-oriented for copy plans:

```text
overallProgress = (copiedBytes + verifiedBytes) / (totalCopyBytes + totalVerifyBytes)
```

This means copied bytes alone do not make a copy action look complete when checksum verification is
still pending. Per-row progress bars remain useful for long active file operations, but the
run-level strip answers "how far along is the whole job?" without adding folder-level bars to every
tree row.

## 17. Reports

Reports include performance information when terminal job events contain enough completed copy
work for AegisSync to build performance observations. The report is an audit artifact, not an
estimation engine: it records measured run facts and optional comparison against already-existing
history, but it does not recalculate live ETA.

Run report JSON schema version `7` adds an optional `performanceSummary` object. Older reports
without this object remain valid retained artifacts.

Implemented Markdown section:

```text
### Performance Summary

- Total elapsed: 01:42:31
- Copy bytes: 428.2 GiB
- Verified bytes: 428.2 GiB
- Average copy throughput: 116 MiB/s
- Average endpoint verification throughput: 93 MiB/s
- Files completed: 205
- Average action overhead: 0.18 s/file
- Historical comparison: 8% slower than typical for this folder pair
```

The section is omitted when no performance observations can be built. Historical comparison is
included only when a prior per-root/per-folder-pair history record exists for the same performance
key. If no reliable prior record exists, the report still shows measured elapsed time, bytes,
throughput, completed files, and overhead, but omits the historical comparison line.

If the run was anomalous:

```text
Performance note: This run was significantly different from historical performance for this folder pair.
Possible causes include disk contention, network contention, antivirus scanning, or endpoint throttling.
```

Anomaly classification uses `PerformanceHistoryPolicy` against the prior history record that existed
before the current run is saved. Recording performance history remains non-blocking: failure to load
or save performance history must not change the terminal job outcome or prevent report creation.

## 18. Performance Diagnostics

AegisSync should eventually provide a diagnostic command to measure separate costs. This is deferred
to Phase 17 in `docs/AegisSync-ImplementationPlan.md`; it is not part of the current performance
progress/ETA implementation plan.

Possible command:

```powershell
aegissync perf benchmark-file "E:\Videos\sample.mov" --algorithm sha256
aegissync perf benchmark-file "E:\Videos\sample.mov" --algorithm blake3
```

Suggested output:

```text
File:        E:\Videos\sample.mov
Size:        3.18 GiB
Algorithm:   SHA-256
Cold/warm:   not guaranteed
Elapsed:     00:00:43.1
Throughput:  75.6 MiB/s
```

A more advanced diagnostic may include raw read without hashing:

```powershell
aegissync perf benchmark-file "E:\Videos\sample.mov" --mode read-only
aegissync perf benchmark-file "E:\Videos\sample.mov" --mode hash --algorithm sha256
aegissync perf benchmark-file "E:\Videos\sample.mov" --mode hash --algorithm blake3
```

This helps distinguish disk bottlenecks from hash bottlenecks.

## 19. Hash Algorithm Considerations

Performance history must include the hash algorithm.

SHA-256 and BLAKE3 may have different throughput. Their results are not interchangeable.

AegisSync should never compare checksums produced by different algorithms as if they were equivalent.

Performance history should therefore be keyed or filtered by algorithm.

Example:

```text
folderPairId = firebird-to-aegis-photos
algorithm = SHA-256
copy EMA = 112 MiB/s
verify EMA = 91 MiB/s

folderPairId = firebird-to-aegis-photos
algorithm = BLAKE3
copy EMA = 121 MiB/s
verify EMA = 130 MiB/s
```

## 20. Concurrency and Pipeline Considerations

The initial implementation may process actions sequentially. Later versions may pipeline:

```text
copy file N
endpoint verify file N-1
finalize file N-2
```

Decision note (2026-06-01): the first Phase 9.3 target is a bounded pipeline, not broad parallel
file operations. It should have one ordered operation/staging track and one ordered endpoint
validation/finalization track, both preserving approved plan order. Operations may advance ahead of
validations, but validations must not overtake earlier approved actions. Destination-space
back-pressure should pause dispatch of more staging work when queued/in-flight staged payloads
would threaten the Phase 9.2 buffer while validation/finalization continues to drain the pipeline.
Reports should remain in approved plan order and expose one derived status column with states such
as skipped, ready, transferring, validating, OK, and failed.

ETA calculation must be aware of concurrency if introduced.

For sequential processing:

```text
remaining = copy remaining + verify remaining + overhead remaining
```

For pipelined processing, copy and verify can overlap, so the estimate may become closer to:

```text
remaining = max(copy pipeline remaining, verify pipeline remaining) + overhead/finalization
```

Do not implement complex pipelined ETA before pipelined execution exists.

## 21. Persistence Format Example

Initial per-job JSON history example for:

```text
<ProfilesFolder>\performance\firebird-backup.performance.json
```

```json
{
  "schemaVersion": "1",
  "profileId": "firebird-backup",
  "jobDefinitionName": "firebird-backup",
  "records": [
    {
      "key": {
        "profileId": "firebird-backup",
        "folderPairId": "photos-2016",
        "direction": "LeftToRight",
        "sourceEndpointId": "firebird",
        "destinationEndpointId": "aegis",
        "sourceRootIdentity": "firebird|E:\\tmp\\2016 Fantastiske Billeder 2016",
        "destinationRootIdentity": "aegis|\\\\AEGIS\\Backup\\2016 Fantastiske Billeder 2016",
        "transferMode": "Staged",
        "hashAlgorithm": "SHA-256"
      },
      "description": {
        "leftPath": "E:\\tmp\\2016 Fantastiske Billeder 2016",
        "rightPath": "\\\\AEGIS\\Backup\\2016 Fantastiske Billeder 2016"
      },
      "sampleCount": 7,
      "lastUpdatedUtc": "2026-05-29T10:15:00Z",
      "lastRunId": "run-2026-05-29-001",
      "copyThroughputBytesPerSecondEma": 118000000.0,
      "verifyThroughputBytesPerSecondEma": 92000000.0,
      "actionOverheadSecondsEma": 0.18,
      "finalizationOverheadSecondsEma": 0.04,
      "lastRunWasAnomalous": false
    }
  ]
}
```

## 22. Application Service Suggestions

Potential Application-layer abstractions:

```csharp
public interface IPerformanceHistoryStore
{
    Task<PerformanceHistory?> TryLoadAsync(PerformanceHistoryKey key, CancellationToken cancellationToken);
    Task SaveObservationAsync(PerformanceObservation observation, CancellationToken cancellationToken);
}

public interface IProgressEstimator
{
    SyncProgressSnapshot Estimate(SyncPlan plan, JobCurrentState state, PerformanceHistory? history);
}

public interface IPerformanceRecorder
{
    void RecordActionStarted(string actionId, ActionStage stage, DateTimeOffset timestamp);
    void RecordActionCompleted(string actionId, ActionStage stage, long bytes, TimeSpan duration);
    PerformanceObservation BuildObservation(SyncRun run);
}
```

Infrastructure should implement JSON persistence.

CLI/WPF should depend on Application models, not Infrastructure-specific performance files.

## 23. Testing Strategy

### 23.1 Unit Tests

Test estimator behavior using fake plans and fake runtime states.

Important cases:

1. One large file.
2. Many small files.
3. Mixed small and large files.
4. Copy samples exist but verification samples do not.
5. Historical data exists but no live samples yet.
6. Live samples diverge from history.
7. Completed files are not counted as remaining work.
8. Failed/skipped/report actions do not distort byte-based ETA.
9. ETA returns `null` or `estimating` when data is insufficient.
10. Confidence increases as relevant samples accumulate.

### 23.2 Integration Tests

Use temporary directories and generated files.

Do not include multi-gigabyte performance tests in the default fast test suite.

### 23.3 Manual Performance Tests

For real evaluation, use manual scripts or CLI commands on representative files:

- one large video file,
- many small image/text files,
- a mixed real folder,
- local SSD source/destination,
- HDD source/destination,
- SMB destination,
- endpoint verification on AEGIS.

## 24. Acceptance Criteria

The first live-progress and performance-history implementation of this feature is acceptable when:

1. AegisSync records or derives per-action copy and verification durations.
2. Copy/hash loops publish throttled live byte samples while large files are in flight.
3. AegisSync exposes a UI-neutral progress snapshot with files, bytes copied, bytes verified, current phase, current MB/s, one-minute average MB/s, and ETA.
4. ETA is not based only on remaining bytes; it includes file-count/action overhead enough to avoid obviously wrong estimates for many-small-file jobs.
5. ETA separates copy and endpoint verification work.
6. ETA displays `estimating` or low confidence when insufficient data exists.
7. WPF displays the snapshot without owning transfer, hashing, verification, or ETA logic.
8. Tests cover large-file, many-small-file, mixed-workload, insufficient-data, and throttled-sampling behavior.
9. Historical performance sidecars are durable, inspectable, schema-versioned, and scoped per saved job, folder pair, and source/destination root identity.
10. Historical data can seed ETA when live evidence is absent, but current and rolling live rates outrank history once available.
11. Markdown/JSON run reports include additive performance summaries and prior-history comparisons when observations exist.

Advanced bucket-weighted ETA, richer anomaly analysis, benchmark commands, and complete finished-solution user/admin documentation are later acceptance criteria. Benchmark and documentation work belongs to Phase 17 in `docs/AegisSync-ImplementationPlan.md`.

## 25. Recommended Implementation Phases

### Phase A — Live Byte Sampling

Add throttled byte-sampling hooks to streaming copy/hash and verification/hash paths.

Deliverable:

- live progress can advance during one large in-flight file without writing one event per buffer.

### Phase B — Progress Snapshot and Basic ETA

Add `SyncProgressSnapshot` with files, bytes, phase, current rate, one-minute average rate, and cautious ETA.

Deliverable:

- orchestrator service can expose useful progress during execution.

### Phase C — WPF Execution Display

Display the progress snapshot in WPF during execution.

Deliverable:

- the run screen shows live file progress, current MB/s, one-minute average MB/s, and ETA.

### Phase D — Historical Performance Store

Store and load per-folder-pair performance history after live measurement is working.

Deliverable:

- second run can start with a better initial estimate than first run.

### Phase E — Better ETA, Confidence, and Reports

Add confidence/range logic, size-bucket support if needed, and performance summaries in Markdown/JSON reports.

Deliverable:

- mixed workloads produce more realistic estimates and completed jobs document throughput and elapsed time.

### Phase F — Diagnostics

Add optional performance benchmark commands as part of Phase 17 in
`docs/AegisSync-ImplementationPlan.md`.

Deliverable:

- user can distinguish raw read speed, hash speed, and transfer speed.

### Phase G — Anomaly Detection

Add bounded historical updates and anomaly flags after enough real-world history exists.

Deliverable:

- AegisSync can flag runs that are significantly slower or faster than folder-pair history without letting one abnormal run poison future estimates.

## 26. Risks

### Risk: Overengineering

Performance estimation can become a project by itself.

Mitigation:

- implement simple structured estimate first,
- add buckets and history only after basic measurement works,
- keep advanced diagnostics optional.

### Risk: Misleading ETA

A wrong ETA may reduce user trust.

Mitigation:

- display confidence/ranges,
- say `estimating` when necessary,
- never overstate precision.

### Risk: Bad Historical Data

One abnormal run could poison future estimates.

Mitigation:

- use smoothing,
- bound sample influence,
- ignore tiny runs,
- mark anomalies.

### Risk: Performance Code Invades Sync Logic

ETA code could make core execution harder to reason about.

Mitigation:

- keep performance recording and estimation as separate services,
- do not let performance logic affect correctness decisions,
- keep tests focused on estimator contracts.

## 27. Summary Recommendation

AegisSync should implement performance evaluation as a first-class but non-authoritative subsystem.

The implemented first slice prioritizes live progress:

- throttled in-flight byte samples,
- planned action data,
- files remaining,
- bytes remaining,
- current copy/verify throughput,
- rolling one-minute copy/verify throughput,
- cautious ETA with `estimating...` when data is insufficient.
- per-saved-job/per-root performance sidecars for early estimate seeding,
- additive report-level performance summaries and prior-history comparisons.

Later versions can add:

- deeper bucket-weighted ETA,
- richer anomaly analysis and dashboarding,
- benchmark/diagnostic commands,
- complete finished-solution user/admin documentation.

The first version should stay simple and honest. It should already outperform naive Explorer-style estimates by separating file count, copy bytes, verification bytes, phase state, and live-versus-historical evidence, while avoiding the temptation to overbuild diagnostics before live measurement works.

## 28. Adaptive ETA from normal runs

Endpoint-coordinated runs use actual copy and verification work as the source of new performance
observations. The first run can begin with progress counts and `Estimating…`.
Planning and execution require no calibration run, extra filesystem enumeration, or sample file read.

### 28.1 Account for the whole plan once

Accumulate 64-bit file counts and byte totals by folder pair, phase, and the existing Tiny, Small,
and Large size buckets while the approved plan is already being read or written. Count only the
work the approved actions actually require. Source transfer includes the normal staging write and
any inline source hashing. Destination verification has its own counters. Retire a stage from the
remaining totals once durable evidence establishes its outcome. Keep failed or skipped outcomes
separate from completed work. A retry leaves the file in the backlog until its outcome is known.

Track in-flight bytes separately from durable progress. Only credit those bytes against remaining
work while that attempt's progress is still usable. If an attempt restarts from zero, its pending
work returns to the estimate. Its earlier transfer still counts as I/O performed, and any stages
already completed with durable proof retain their credit.

### 28.2 Measure work where it happens

Copy and verification workers add to operation-local counters at the existing stream progress and
file transitions. Record elapsed time with the worker's monotonic clock. For Tiny files, accumulate
total active file processing time and completed file count. For Small and Large files, accumulate
streaming bytes and time separately from file handling time. Take timestamps at the start and end
of each phase and reuse existing chunk progress callbacks for active bytes. File handling includes
open/close, metadata checks, and final file handling for the phase. This gives a rate for a large
file while it is still running and a per-file cost for small or zero-byte files.

Keep the counters in memory and include them in a coalesced progress snapshot per operation.
Publish changed snapshots about every 2 seconds during active work as an initial tuning value.
Keep availability heartbeats separate from rate samples. Use the operation ID, a worker generation,
and a sequence number so the Orchestrator can ignore duplicate or superseded snapshots and
rebaseline a worker after restart. Persist the aggregate with existing progress checkpoints where
practical. Continue writing authoritative item outcomes on their own durability schedule.

### 28.3 Update estimates from new observations

Evaluate the deltas in successive snapshots from the same worker generation. Divide elapsed time
by the units that advanced. Tiny files use seconds per file, including their streaming time.
Small and Large files use seconds of handling per file plus streaming seconds per byte. For the
relevant bucket, calculate remaining phase time as follows.

```text
remaining_seconds = remaining_files × handling_seconds_per_file
                  + remaining_bytes × streaming_seconds_per_byte
```

For Tiny files, the first term covers the whole phase. For active work, use the unprocessed byte
count and include only handling that is still outstanding. Estimate copy and verification
independently. Sum work that must execute in sequence. Account for overlap only where the actual
schedule and resource assignments support it. When a shared disk or unknown overlap makes the
overall estimate weak, use the supported phase estimates until the scheduling evidence improves.

Smooth each cost with an exponential moving average with an initial half-life of 30 seconds of
observed active work. For a cost sample covering `t` active seconds, weight it by
`1 - 2^(-t / 30)`. Start a provisional live rate after two advancing byte windows or five
completed file samples for the corresponding cost. A sustained slowdown raises the estimate.
Prefer sufficiently supported live costs, then compatible recent history from real runs. A
missing bucket can provisionally borrow a live cost from the same phase and route if it measures
the same work. For example, Small can use the Large streaming rate while it learns its own.
If a required stage still lacks a defensible estimate, show the supported phase estimate
separately and keep the overall ETA in `Estimating…`. Treat those thresholds as starting
values to tune against observed runs.

Explicit pauses, idle lanes, waiting for source proof, and unobservable endpoint gaps supply no
rate sample. An observable attempt that is still working slowly contributes its active time when
its next valid progress arrives. Stop presenting a live countdown when progress is stale and
resume estimation from fresh worker measurements when the endpoint returns. Show finalization
or report writing as the actual stage when the transfer and verify counters are exhausted.

Persist bounded statistics for compatible folder-pair, phase, route, and bucket keys in the
existing performance history mechanism. Use eligible completed work, apply the existing policy
for excluding failure-dominated runs, and commit a run's contribution idempotently. Keep temporary
in-flight timing out of long-term history until its outcome is known. A different endpoint, root,
transfer mode, hash algorithm, or incompatible timing schema starts with fresh live data.
History schema 2 retains a bounded window of run IDs and a retirement boundary for older observations.
A replayed contribution cannot change the matching route's sample twice.
For managed two-way plans, the approved copies determine the source and receiver for ETA history.
Runs with one copy direction can seed later runs on that route. Mixed directions retain measured
totals for the run report and use live estimates. Older undirected two-way history remains readable
and is excluded from ETA seeding.

### 28.4 Serve a cached projection

The Orchestrator updates a compact, read-only run/group snapshot when worker or durable state
revisions change. Each observation reads one progress summary per active operation and backs off
when the share is unavailable. Update each group from changed child contributions. A UI refresh reads that
snapshot without reopening the plan, scanning endpoint item files, or replaying the action journal.
Rebuild from a checkpoint and its newer events only when a projection needs recovery. Keep row
inspection available through bounded pages or event deltas with a cursor. The ETA uses counters
covering the whole approved plan, regardless of which rows the UI requests.

Start at a 2-second UI refresh interval for a visible, active run. Back off to 5, 10, and then
30 seconds during repeated unchanged, paused, or disconnected observations. Return to the active
interval on new progress and request an immediate update on operator interaction. Close the UI
refresh when the view is hidden. Background reconciliation and prompt command delivery have their
own service cadence. These intervals are implementation defaults to tune, independent of file count.

The reporting budget is constant-size in-memory updates on the normal work path. Publishing and
estimating scale with active operations and the fixed number of buckets, and UI reads scale with
the visible runs or rows. At 500,000 approved files, verify that periodic aggregate requests issue
zero payload file opens and zero full plan or journal reads. Validate elapsed overhead and
responsiveness with many tiny files, a single large file, and mixed batches. Include a sustained
speed change, an endpoint gap, pause/resume, a duplicated snapshot, and restart/recovery of progress.

The automated fixture in `LargePlanProgressProjectionTests` locks both the plan and journal while
issuing whole-run HTTP snapshots. It records response bytes, elapsed time, and process allocations
with the adaptive estimator on and off. `OrdinaryWorkProducesCompatibleHistoryForBothPhases` uses
the normal workers and disposable data. Set `AEGISSYNC_RUN_DISK_TIMING_TEST=1` for its 2 GiB variant.
These fixtures measure local work. Share performance and the physical H: acceptance use the
[acceptance steps](PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h).
