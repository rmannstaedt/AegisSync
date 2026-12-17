# Scan efficiency and progress accuracy

- **Status** Completed. Automated verification passed. Attended two-host acceptance pending.
- **Created and updated** 2026-12-17
- **Owner** Franz Ruben Mannstaedt · AegisSync 0.98 beta
- **Baseline** `e532563d` on `dev` · [Roadmap](../../../docs/AegisSync-ImplementationPlan.md) · [Handoff](../../context/HANDOFF.md)
- **Plan file** `.agents/implementation-plans/completed/2026-12-17-scan-efficiency-and-progress-accuracy.md`

## Goal

Remove one recursive directory walk from each preparation hash request that already has an inventory.
Show how many files and bytes the endpoint actually hashed. Keep both properties under automated test.
The operator should see the same Review decisions, verified transfers and recovery outcomes as before.

## Evidence and acceptance targets

The following measurements came from disposable folders, a loopback Orchestrator and two real endpoint
runners in one test process. They count complete traversals of an existing root during **one preparation**.
They do not measure physical I/O or predict elapsed time on separate hosts. Reproduce them in Stage 1.
FIREBIRD is left, AEGIS is right. Each cell gives left / right counts.

| Fixture | Command | Measured walks | Target walks |
| --- | --- | --- | --- |
| Two-way, established baseline, unchanged | Run | 1 / 1 | 1 / 1 |
| Same unchanged pair | Run with deep verify | 3 / 3 | 2 / 2 |
| Same baseline, one new left file | Run | 3 / 1 | 2 / 1 |
| Same new file | Run with deep verify | 3 / 3 | 2 / 2 |
| Mirror left to right, one extra on right | Run | 1 / 3 | 1 / 2 |

**Two-way fixture.** On fresh roots for each mode, create identical `keep.txt` and `nested/keep.txt`
containing `same` with matching timestamps on both sides. Establish a successful baseline. Clear the
counters. Prepare once unchanged, then add `additional.txt` containing `added` on the left and prepare
again. Observe each phase separately. Approve only the new copy. Assert the right file contains
`added`, both roots were checked and **zero** recursive walks occurred during settlement.

**Mirror fixture.** On fresh roots, match a 1,000-byte `keep.txt` and its timestamp on both sides.
Add only a five-byte `extra.txt` on the right. Prepare without approving removal. The hash calculator
processed **1 file / 5 bytes**. The final snapshot reported **2 files / 1,005 bytes**. The latter is
the correct right inventory total. Only the former belongs in content progress. The left hashed nothing.
This is a preparation accounting defect. No transfer or deletion was involved in this measurement.

## Current problem and ownership

| Boundary | Where to start | Responsibility |
| --- | --- | --- |
| Selection | [RunPreparationDirector](../../../src/AegisSync.Application/Services/RunPreparationDirector.cs) | The Orchestrator imports metadata, selects paths or whole inventories and checks for changes between passes. It already has sizes for estimates. |
| Endpoint | [ScanService](../../../src/AegisSync.Application/Services/ScanService.cs), [EndpointPreparationWork](../../../src/AegisSync.Application/Services/EndpointPreparationWork.cs) | With progress enabled, a hash scan starts and awaits a separate `EstimateWorkAsync` traversal. `ScanAsync` also counts every file in the manifest, including files outside the hash selection. |
| Progress transport | [FileEndpointRunPreparationWorker](../../../src/AegisSync.Infrastructure/Endpoint/FileEndpointRunPreparationWorker.cs), [contracts](../../../src/AegisSync.Application/Models/EndpointWorkContracts.cs) | The worker forwards progress, then substitutes full result totals on root success. The director's `Succeed` also sums full manifests before import. Correct both transitions. |
| Presentation | [WizardTaskService](../../../src/AegisSync.Application/Services/WizardTaskService.cs), [WizardStepViewModels](../../../src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs) | Preserve the service's separate metadata and hashing measures through polling, final snapshots and a single preparation ETA. WPF never walks the folders. |

## Assumptions and boundaries

- Preserve **Run** and **Run with deep verify** selection, Refresh and per-pair failure isolation.
  The endpoint must still inventory the tree on ordinary hash passes. Keep `RequireSameMetadata`
  and the error, collision, root and drift checks. An exact-path Review proof has narrower scope.
- Keep signed authorization, approval, copy and staging SHA-256 verification, removal rechecks,
  failed payload retention, restart safety and the prior baseline on cancellation or failure.
  Preserve selection start time and settle from reviewed inventories plus verified outcomes
  under [ADR-025](../../context/decisions.md#adr-025---derive-the-two-way-baseline-from-review-and-verified-outcomes).
- Progress is advisory. Manifest counts remain complete and the importer must still validate them.
  Never infer successful hashing from selection, expected sizes, a progress file or a failed read.
  Keep current public and signed formats, matching service builds and storage layout. No new cache,
  persistent index, provider, topology change, Phase 16 work or dependency on an external tool.
- A focused correction is justified. Reassess the figures if the checkout or fixtures differ.
  Explicit file statistics, standalone verification, execution, retry and recovery have separate costs.

## Execution control and runner state

All six stages are complete. No unresolved design decision was needed within the approved scope.
The existing signed operation family identifies Review preparation for the estimate optimization.
Public and signed formats are unchanged. The completion log records the measurements and checks,
and [Final User Test Instructions](#final-user-test-instructions) covers the outstanding acceptance.

## Implementation stages

### Stage 1 — Reproduce the costs and accounting error

**Verified · Tests and measurement.** Production code unchanged.

1. In [OrchestratorHttpHostFixture](../../../tests/AegisSync.Service.Tests/OrchestratorHttpHostFixture.cs),
   inject a test reader per endpoint at the endpoint runner's `ScanService`. Decorate the real
   `FileSystemReader` and use the existing `endpointHash` hook with a real streaming calculator.
   Count both enumeration entry points once per outer traversal. Capture starts, completions,
   cancellation, actual hash inputs and successful digests separately. Include verified-path calls.
2. Keep counters per test, phase, endpoint, pair and root. Isolate retries and overlapping requests.
   Exclude setup, baseline creation, root identity probes and individual file reads. Record events
   independently of UI polling. Use temporary folders and deterministic barriers, never sleeps.
3. Reproduce the table in service tests alongside [TwoWayServiceTests](../../../tests/AegisSync.Service.Tests/TwoWayServiceTests.cs).
   Capture the mirror mismatch against the real preparation snapshot. Save before/after counts in the
   log. Demonstrate the failing corrected assertion locally and land it with its fix in Stage 2.
   Keep the permanent tests independent of archived traces and machine paths.

**Review and exit.** Run the focused checks below. Explain any different counts before optimizing.
Prove a metadata-only control hashes nothing and the recorder can detect an added traversal.
Rollback is confined to the test fixture. Continue to Stage 2.

### Stage 2 — Correct live and final hash progress

**Verified · Implementation and tests.** Inventory records and the selected hash set are preserved.

1. Separate visited files and represented sizes from completed digests and bytes processed in
   `ScanService` and its progress adapter. Keep partial file bytes monotonic, count a completed
   file once and include successful empty files. Retain the full manifest summary for validation.
2. Carry the correct measures across the worker, endpoint aggregation, director and wizard.
   Check the root-success callback as well as `Succeed`. Prefer deriving final totals from successful
   selected SHA-256 entries during existing validated manifest import. Avoid another file read or walk.
   With missing or late progress, keep content totals pending until evidence is available.
3. Scope counters to the preparation, operation, endpoint and root. A repeated sequence, delayed
   callback, retry or previous Refresh cannot add work twice or overwrite a terminal result.
   Test concurrent pairs finishing out of order, skipped paths, zero bytes, failed hashes,
   cancellation, missing progress files and full hashing. Inspect service snapshots and view models.

**Review and exit.** Require the mirror result of 1 file and 5 bytes at completion, the full right
inventory of 2 files and 1,005 bytes and the same proposed removal. Test the opposite direction and a control
without the matching file. Run focused tests and review progress labels and ETA. If terminal
proof cannot be obtained without a protocol change, document the producer, consumers, signing,
versions and recovery implications for decision before changing that contract. Roll back the
accounting changes together if the evidence disagrees. Continue to Stage 3.

### Stage 3 — Remove the progress-only traversal

**Verified · Implementation and regression tests.** Use the metadata already imported for each
pair to compute provisional expected files and bytes for its selected paths. Use the full
inventory only for a full hash. Keep these estimates with the Orchestrator's current operation.

- In `RunPreparationDirector`, seed expectations when the selection is known. Allow pairs to start
  independently. Preserve unknown totals while more work can arrive. Never present one ready pair as
  the final total. Check the existing partial-metadata and mixed Fast/Checksum progress tests.
- In `EndpointPreparationWork` and `ScanService`, suppress the extra `EstimateWorkAsync` for these
  preparation passes. Avoid changing signed requests. Where totals are unavailable, show indeterminate
  progress until supported by evidence. Preserve explicit `FileStats`, standalone deep verification
  and direct `ScanSelectedProofsAsync` calls. Check other callers before changing the default.
- In `ScanServiceTests`, keep the concurrent-estimate test for any path that still uses an estimate.
  Prove the preparation path begins hashing without a preliminary count. Promote the table targets
  to permanent regression assertions. Cover an ordinary Fast overwrite, same-size deep comparison,
  both mirror directions, Refresh and an exact-path Review override. Separate execution hashes.
- Add, remove and modify a file between inventories. Verify the affected pair rejects drift as before.
  Check cancellation during hashing, a changed root and an unrelated edit during Review.
  Preserve `BaselinePreservesTheReviewedVersionOfAnUnrelatedFile` and the root-only settlement checks.

**Review and exit.** Run focused and standard tests. Compare before/after counts, selected actions,
hash inputs and resulting baselines. Measure elapsed time on the same larger tree with the same
inputs and storage, recording warm and cold conditions separately. Count traversals as the
deterministic gate. A faster run cannot compensate for a lost safety check. Roll back the estimator
change independently of Stage 2 if necessary. Continue to Stage 4.

### Stage 4 — Complete the failed-payload test matrix

**Verified · Test only.** Recheck the existing theory in
[EndpointWorkServiceTests](../../../tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs).
Add the missing `(sizeMismatch: true, archiveUnavailable: true)` case to
`DefinitiveBatchMismatchRetainsEvidenceAndFinishesSibling` if still absent.
Prove the failed staged payload remains identifiable at its original path, the size failure has no
fabricated actual digest, the final destination is untouched, durable failure evidence agrees and
the sibling succeeds. Run all four combinations. Record any failure as a separate safety finding,
preserve the assertions and isolate the test change. Continue to Stage 5 once verified.

### Stage 5 — Measure admission and history costs

**Verified · Investigation and decision.** These are source observations. Measure before proposing
production changes. Report each conclusion separately, including a decision to leave code alone.

| Question | Experiment | Boundary |
| --- | --- | --- |
| Can admission reuse a profile within one validation round? | Count repository reads in `JobAdmissionService.RequireCompleteTwoWayReviewAsync` and `TwoWayReviewService` for one and several two-way pairs. The one-pair path currently appears to read four times. Compare one read per definition in each of two rounds. | Preserve validation on both sides of gate acquisition. Change a definition between rounds and require rejection. Never cache across the gate, submissions or profile edits. |
| Does history lookup dominate small changes? | In `OneWayReviewHistory.ReadAsync` and `FileSystemJobStore.ListJobsAsync`, compare matching and differing paths with 0, 100 and 1,000 unrelated runs. Include grouped children. Count listings and summary reads, time and memory. | Preserve the latest eligible verified copy after settlement, pair binding and failure handling. Include a later unrelated job, unavailable history and cancellation. |

Run focused service and storage tests. Record costs, confidence and a recommendation. Keep measurements
test-local. If justified, propose a separate scoped change with rollback and restart tests. A persistent
index would need an explicit design decision. Continue to Stage 6 regardless of whether savings justify work.

### Stage 6 — Verify the complete workflow and refresh guidance

**Verified · Review, verification and documentation.** Run the standard suite and the opt-in checks
below when their environments are available. Confirm that selection, drift rejection, approved
removals, retained failures, verified copies and recovery all agree with the baseline. Compare
per-endpoint counters, aggregate snapshots and the visible preparation summary across two launches.

Use `code-review` for safety and evidence, `architecture-review` for endpoint and Orchestrator boundaries,
`ui-review` for progress and `documentation-refresh` for user-facing guidance. Update the design,
architecture, UI behaviour, UI mechanics and manual where the implementation changes them.
Update the roadmap, progress and handoff. Keep the plan active while implementation work remains.
At closure move it to `completed/`, fix links and the solution entry, and record outstanding acceptance.
Reopen the responsible stage for any regression. No automatic release or installation.

## Verification commands

From the repository root on Windows with .NET 11, build first and repeat after code edits.
Run the relevant filter after each stage. The unfiltered run covers interactions across suites.

```powershell
dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false -p:UseSharedCompilation=false --verbosity quiet
dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false --filter "FullyQualifiedName~ScanServiceTests|FullyQualifiedName~RunPreparationDirectorTests|FullyQualifiedName~FileEndpointRunPreparationWorkerTests|FullyQualifiedName~TwoWayServiceTests|FullyQualifiedName~ScanEfficiency|FullyQualifiedName~WizardStepViewModelsTests|FullyQualifiedName~WizardTaskServiceTests"
dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false --filter "FullyQualifiedName~EndpointWorkServiceTests|FullyQualifiedName~JobStoreIntegrationTests|FullyQualifiedName~OrchestratorHttpContractTests|FullyQualifiedName~TwoWayServiceTests"
dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false --filter "FullyQualifiedName~ScanEfficiency_Admission|FullyQualifiedName~ScanEfficiency_History|FullyQualifiedName~ReviewTwoWayUsesTheLatestVerifiedOneWayCopy|FullyQualifiedName~JobStoreIntegrationTests|FullyQualifiedName~OrchestratorHttpContractTests"
dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false --logger "trx;LogFilePrefix=standard" --results-directory artifacts/scan-plan/standard
```

Include any newly named suites in the filters. Count passed, failed and skipped cases separately.
Use a separate results directory per run. For full verification, use a dedicated PowerShell session
with `AEGISSYNC_RUN_UI_TESTS=1` when the desktop is available, `AEGISSYNC_RUN_PERF_TESTS=1`
and `AEGISSYNC_RUN_DISK_TIMING_TEST=1` on suitable storage. Repeat the unfiltered command with
`artifacts/scan-plan/full` and close that shell. Retain TRX and fixture counts locally. Keep
machine-specific output and private folder contents out of the repository.

## Final User Test Instructions

**Attended acceptance pending.** Use the same updated build for the desktop, Orchestrator and
both endpoint roles. Work only in disposable roots on a configured setup. Use plain ASCII fixture files without a BOM or trailing newline. See
[Choose a comparison](../../../docs/AegisSync-UserManual.md#choose-a-comparison).

1. Create a saved **Mirror left to right** job. Recreate the mirror fixture above. Choose **Run**.
   Review must propose only the right-only removal. The preparation summary should read
   **1 file hashed (5 bytes)**. The snapshot should show 2 files and 1,005 bytes of right-side
   metadata. Close Review without approving. Both files must remain.
2. Repeat with **Run with deep verify**. The summary should show 3 files and 2,005 bytes hashed,
   with 1,000 bytes on the left and 1,005 on the right in the service snapshot.
   Keep the removal unapproved. For a visible progress check, repeat with a much larger matching file.
   Fast must exclude that file from content totals. Compare the service counters if the UI rounds sizes.
3. In separate empty roots create a **Synchronise** job. Establish the two-way fixture, add the left
   file and approve the copy. Verify its contents and report. Repeat from a fresh baseline with deep
   selection. Check the automated traversal counts in the test results. A stopwatch cannot prove them.
4. Add a different new left file. During its Review, edit an unrelated matching file so its size changes. Complete the approved
   copy and confirm the next comparison detects the edit. Cancel a separate preparation and check
   that no new baseline or unapproved write appears. Save run IDs and reports via **More → Open report folder**.
5. Close the test jobs and remove only the disposable fixtures after saving evidence. Keep real jobs,
   baselines and recovery payloads intact. Track installed-service and two-host acceptance under
   the [installation plan](../active/2026-12-14-acceptance-installer.md). Rebuild the installer from a clean,
   verified revision when packaging is requested.

## Related material and decisions

Read [AGENTS.md](../../../AGENTS.md), [README](../../../README.md), the [project guide](../../../docs/PROJECT-GUIDE.md)
and the architecture, decisions, progress and handoff in `.agents/context/`. Consult the architecture,
coding, persistence, service/job and both UI standards in `.agents/standards/`. In `docs/`, use
`AegisSync-Design.md`, `AegisSync-Requirements.md`, `AegisSync-SystemArchitecture.md`,
`AegisSync-SafetyRequirements.md`, `AegisSync-QualityRequirements.md`, `AegisSync-UIBehaviour.md`,
`AegisSync-ResumeRecoveryDesign.md` and `AegisSync-Performance-Evaluation-Design.md`.
ADR-020 concerns execution ETA. This work concerns preparation.
Keep [Phase 16](../active/2026-12-15-phase-16-endpoints-and-licensing.md) separate. If the endpoint model
changes first, repeat the measurements per configured endpoint and retain the same safety checks.

## Completion log

- **2026-12-17 · Planning only.** Recorded the earlier measurements, source findings and acceptance
  targets against the code committed as `e532563d`. Standard Release verification of that baseline
  passed 1,356 tests with 15 opt-in skips. The new regression scenarios have yet to run. Stage 1 is next.
- **2026-12-17 · Stage 1.** Starting revision `d40b294e`, with unchanged production code relative
  to `e532563d`. The real endpoint readers and streaming hasher reproduced all five baseline
  cells (1/1, 3/3, 3/1, 3/3, 1/3). The metadata-only control hashed zero files and the recorder
  detected an explicitly added traversal. Both copy runs settled with zero walks and two root-only
  manifests. The mirror produced one 5-byte digest and the snapshot reported 2 files / 1,005 bytes.
  The local 512-file-per-side mirror took 674 ms first pass and 637 ms on immediate repeat in
  the sandbox fixture. Cache state on the first pass was uncontrolled after fixture creation.
  The Release build passed. The focused run in `artifacts/scan-plan/stage1` passed 165 tests and
  failed two pre-existing Recycle Bin cases inside the sandbox. The new measurements all passed.
  The host rerun passed all 21 service cases. The corrected mirror assertion failed against the
  original production binaries with expected (1, 5) and actual (2, 1,005), in `stage1-red`.
- **2026-12-17 · Stage 2.** The scan reports completed digests and observed bytes independently of
  inventory totals. Terminal work progress waits for validated SHA-256 manifest entries. The
  Orchestrator serializes progress publication and seals the final snapshot. Neither endpoint spool
  formats nor signing changed. Release build passed. The focused host run in `stage2` passed 167.
  Five additional assertions ran successfully in `stage2-edge`, covering both mirror directions,
  a missing matching file, an empty file's digest and monotonic partial progress on an unstable file.
- **2026-12-17 · Stage 3.** Review preparation uses the signed request's existing preparation
  operation family to skip the estimate walk. The Orchestrator estimates only selected work from
  imported metadata. The aggregate target stays unknown while another pair can request hashing.
  File stats, standalone verification and exact-path proofs retain their own paths. Regression
  walks reached 1/1, 2/2, 2/1, 2/2 and 1/2. Verified Fast overwrite, repeated preparation and
  override, added/removed/modified files between scans, cancellation, root identity and
  unrelated edits with root-only settlement. Build passed. Focused host run passed 15.
  Standard host run passed 1,369, failed 0 and skipped 15. TRX is under
  `artifacts/scan-plan/stage3-focused` and `artifacts/scan-plan/stage3-standard`.
  Same-storage host timing on the 512-file mirror was 370/322 ms first/repeat at baseline,
  369/323 ms in the standard verification and 687/309 ms in a focused repeat. First-pass
  cache state was uncontrolled. The timings do not establish an elapsed-time improvement.
- **2026-12-17 · Stage 4.** Added the size mismatch with unavailable archive destination to
  `DefinitiveBatchMismatchRetainsEvidenceAndFinishesSibling`. All four combinations prove the
  retained payload path, matching durable item-state evidence, an untouched destination and a
  successful sibling. All 83 endpoint-work tests passed in `artifacts/scan-plan/stage4`.
- **2026-12-17 · Stage 5.** Admission read the same definition 4 times for 1 pair and 8 times
  for 3 pairs. The one-read-per-definition projection is 2 reads for either fixture, one
  outside and one inside the gate. A real definition edit while the gate was held was rejected
  on read 5 after four first-round reads. Keep production admission unchanged in this plan.
  Batching per-round reads is a small follow-on if profiling shows the saved profile is expensive.
  Matching paths did zero history listings for all three archive sizes. A differing path did
  one listing with 0, 100 or 1,000 successful summary reads and zero direct metadata reads for
  unrelated definitions. The host samples took about 0.4, 112 and 458 ms and allocated about
  1 KB, 0.62 MB and 6.2 MB on the listing thread respectively. Half the seeded runs were
  group children. Timing and allocation are local measurements. The latest-copy test passed with
  a later unrelated run. Unavailable matching history left a conflict unresolved and cancellation
  propagated. Keep history lookup unchanged. A future scoped experiment can measure a filtered
  streaming listing on representative archives before considering a persistent index.
  The focused storage and service run in `artifacts/scan-plan/stage5` passed 89, failed 0, skipped 0.
- **2026-12-17 · Stage 6.** Completed code, architecture, UI and documentation reviews.
  Final snapshots omit uncorroborated progress from failed or abandoned operations. The
  preparation summary renders confirmed files and bytes across successive Fast and deep launches.
  The WPF smoke test confirmed 1 file / 5 bytes in Fast and 3 files / 2,005 bytes in deep, with
  per-endpoint and aggregate results agreeing. The Release build had zero warnings and errors.
  Standard verification passed 1,376, failed 0 and skipped 16. The opt-in suite passed 1,392
  with zero failures or skips, including desktop, performance and a measured 2 GiB disk case.
  See `artifacts/scan-plan/standard` and `artifacts/scan-plan/full`. Updated the design,
  architecture, UI behaviour, UI mechanics and both User Manual editions. Checked the rendered
  PDF page, links and untouched pages. Attended installed-service and two-host acceptance remain
  pending. The installer was not rebuilt.
