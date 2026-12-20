# Implementation Plan — File access resilience

## Goal and current problem

Concurrent publication of job.json can make a real reservation briefly look absent or locked.
Endpoint copy, verification, mirror and scan operations can also encounter long-lived locks.
Files unrelated to a lock should continue. Preserve conservative deletion, authorization,
staging and checksum guarantees throughout. Reproduction evidence is in the local
artifacts/reviews/service-races/Findings.md.

## Ownership, assumptions and non-goals

Infrastructure recognizes Windows file errors and supplies best-effort local owner information.
Application owns scan and endpoint row scheduling, dependency order, operator control and reporting.
The Orchestrator owns admission and status. Presentation observes only. Preserve existing
proofs, three-attempt handling of ordinary failures, separate unavailable-storage recovery,
root validation and retained payloads. Do not retry untrusted work, assume an unreadable
file is absent, kill a process, change permissions or weaken antivirus protection.
No installer, topology or comparison-policy change. Use existing recovery records and
small helpers. A wholesale rewrite is unnecessary.

## Execution control and decisions

Start from the current working tree, including uncommitted Review work. Verify each stage
before continuing. Stop affected work for unresolved timeout and incomplete-scan policy.
Do not commit. Check regression risk at each boundary, especially publication during admission,
cancellation, durable proof handoff, restart, and dependent directory removal.
Rollback by reverting only the relevant stage after active work has settled.

## Implementation stages

1. **Job storage and file contention.** Classify sharing and byte-range locks. Exercise
   concurrent metadata publication and status queries, persistent locks, genuine absence,
   malformed data and cancellation. Protect job reads, publication and test fixture restore.
2. **Endpoint execution.** Defer inaccessible rows and continue independent approved work.
   Preserve handoff, finalization recovery, proof waits, item evidence, mirror order and
   progress. Verify a locked first row, later successes, retry, cancellation and timeout.
3. **Preparation and reporting.** Finish accessible files, defer blocked paths, keep
   incomplete comparisons from authorizing actions. Surface paths and available local
   lock owner information. Verify scan counters, progress, failure reports and ownership.
4. **Integration and review.** Review layering, workflow, UI, recovery and documentation.
   Build AegisSync.slnx and run focused and full Release tests with -nodeReuse:false.
   Record results, remaining risks and final acceptance separately.

## References

Read README.md, AGENTS.md, docs/PROJECT-GUIDE.md, the AegisSync design, requirements,
implementation plan, system architecture, resume/recovery, business, quality, safety,
UI behavior, CLI and user manual docs, .agents/context and .agents/standards for
architecture, coding, persistence, services and UI. Follow plan-runner, code-review,
architecture-review, ui-review and documentation-refresh for the affected boundaries.

## Final User Test Instructions

Use matching builds and disposable test roots. Prepare two copies, approve them, then open
the first source exclusively before Run. Confirm the second completes while the first
waits. Release the handle and confirm verified success on both. Repeat with a held
destination and with a Deep comparison in progress. Inspect endpoint progress, item
state, job.json and the final report. Test Cancel while waiting. Close test handles
and retain evidence until the results have been checked.

For expiry, keep the first destination exclusively open for at least ten minutes after
the second file completes. Check that the job reports a lock failure for the first
file only. Release it and restart the test endpoint with the Orchestrator stopped.
Confirm the destination is unchanged. Check the original operation's failed result
under the endpoint jobs folder and its item state under `working`. Reconnect the
Orchestrator. Confirm a fresh Review and approved sync can update the same file.
Use disposable data only and close the test handles afterward.

From `D:\Visual Studio\AegisSync`, run
`dotnet test AegisSync.slnx -c Release -nodeReuse:false --filter "FullyQualifiedName~ExpiredLockSettles|FullyQualifiedName~EachFileGetsItsOwnDeadline|FullyQualifiedName~ExpiredRemoval|FullyQualifiedName~ExclusiveFileLockAllows"`.
The tests use isolated roots and simulated deadlines for restart checks. No installed
service or actual production job is needed.

## Runner state and completion log

Preflight. The isolated Windows probe reproduced sharing and transient absence during
metadata replacement with identical bytes. The original reservations stayed protected.
Decision from Ruben. Wait ten minutes per locked file from the first observed lock.
Report temporary waits, continue independent work and fail only unresolved paths with
diagnostics. Preserve reservations and block dependent actions during the wait.
Clarification from Ruben. Ten minutes is the minimum wait. Retry while other work
is proceeding within the same endpoint batch. Once the wait expires, never access
the file again for that operation, even to check the lock owner. No final probe.
A fresh sync gets its own identity. Block the affected scan pair on expiry.
Job record contention gets at least two minutes with roughly 50 ms between attempts.
Stage 1 (2026-12-17, complete). FileContention, FileSystemJobStore, JsonSyncPlanReader
and OrchestratorPlanSubmissionService handle job metadata publication and preserve admission.
Three regression cases now pass. Passed 43 storage and 12 service tests.
Local service-races/post.txt recorded 150 reservation and 80 recovery passes plus
3,388 inspections and 830 HTTP reads without failure during 350 status writes.
Three new metadata regression cases failed before implementation.

Stage 2 (2026-12-18, complete). EndpointWorkService, EndpointItemEvidence,
EndpointSourceFailureReader and JsonEndpointWorkArtifactStore handle lock state.
Source, destination, single-file requests and Mirror now persist endpoint-local
waits. Replay validates evidence before processing a row. A Fast proof changes a record
when its digest is bound. The first Windows overwrite run after a scheduling change
reproduced a blocked later row. A new focused test failed before the fix. Matching the
signed action ID fixed it. Source, overwrite and Mirror tests passed on Windows.

Stage 3 (2026-12-18, complete). ScanService, ScanFileWaits, EndpointVolumeWorkScheduler,
EndpointPreparationWork, OrchestratorStatusQueries and the Jobs and wizard view models
carry wait details. Scans retain unresolved entries, yield the volume lane and refuse
an incomplete comparison. Progress carries file waits through endpoint artifacts, HTTP
and presentation. The focused run passed 113 Application, 29 Infrastructure and 65
Service tests. Simulated time covers four hours of active work and six months offline.
The Windows file-user lookup is diagnostic only. It can return unknown for remote
files, kernel filters and applications that release their handle before inspection.

Stage 4 (2026-12-18, complete). Review covered service ownership, failure evidence, operator
cancellation, admission gates, deadlines, UI projection, dependency direction and
documentation. Single-file work now checks deadlines before path validation and volume
resolution as well as after waiting for the volume lane. Tests include different first
lock times, expiry followed by a new sync, locked metadata, interrupted proof publication,
Mirror restart and waiting during a multi-hour scan. The tests use Windows temporary
directories and simulated clocks where indicated.

The first integrated run exposed two test fixture assumptions. Preparation measurements
now await cancellation directly. Concurrent reservation tests use headroom for free
space changes. The test restoring job metadata uses the normal replacement primitive.
For the original service races, the final isolated probe recorded 150 reservation and
80 deferred-completion repetitions without failure, plus 1,714 successful inspections
and 557 successful HTTP reads during 350 job status updates. Local evidence is in
`artifacts/reviews/service-races/post-final.txt`. The separate move experiment is
a control and does not use the product's publication primitive.

Additional isolated HTTP check with an exclusive job.json lock returned 503 after
120.06 seconds and 200 on the first read after release. A separate local Windows
probe identified the holding test process by name and PID. Logs in the same local
folder are `record-deadline.txt` and `owner.txt`. These disposable diagnostic
projects are outside the solution. Their listener helper produces xUnit analyzer
warnings and is not included in the product build.

Final Release verification on Windows with .NET 11, from the solution root

```powershell
dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false --no-restore
$env:AEGISSYNC_RUN_PERF_TESTS='1'
dotnet test AegisSync.slnx -c Release --no-build --no-restore -nodeReuse:false -m:1
```

The solution build passed with no warnings or errors. 1,418 tests passed, including
performance checks and real Windows locks. The 15 opt-in interactive desktop tests
were skipped to leave the user's desktop available. Manual acceptance on FIREBIRD
and AEGIS remains pending. No installer, deployment or commit was performed.
