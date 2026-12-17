# Scan efficiency and progress accuracy

- **Status** Active plan. Implementation pending. Start with Stage 1.
- **Created and updated** 2026-12-17
- **Owner** Franz Ruben Mannstaedt · AegisSync 0.98 beta
- **Baseline** `e532563d` on `dev` · [Roadmap](../../../docs/AegisSync-ImplementationPlan.md) · [Handoff](../../context/HANDOFF.md)
- **Plan file** `.agents/implementation-plans/active/2026-12-17-scan-efficiency-and-progress-accuracy.md`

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

**Next stage — 1.** No implementation stages have run. No owner decision is needed to reproduce
the cases. When asked to implement, use [plan-runner](../../skills/plan-runner/SKILL.md) and review
all requested stages before starting. Each stage is a separate rollback point. Record the revision,
tests, counts, failures, deviations and next step in the completion log. Continue automatically after
each verified stage within the requested scope. Hold only dependent work if a check fails or an
unresolved decision changes a public contract, persisted data, safety or release scope.

## Implementation stages

### Stage 1 — Reproduce the costs and accounting error

**Pending · Tests and measurement.** Keep production code unchanged.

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

**Pending · Implementation and tests.** Preserve every inventory record and the selected hash set.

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

**Pending · Implementation and regression tests.** Use the metadata already imported for each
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

**Pending · Test only.** Recheck the existing theory in
[EndpointWorkServiceTests](../../../tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs).
Add the missing `(sizeMismatch: true, archiveUnavailable: true)` case to
`DefinitiveBatchMismatchRetainsEvidenceAndFinishesSibling` if still absent.
Prove the failed staged payload remains identifiable at its original path, the size failure has no
fabricated actual digest, the final destination is untouched, durable failure evidence agrees and
the sibling succeeds. Run all four combinations. Record any failure as a separate safety finding,
preserve the assertions and isolate the test change. Continue to Stage 5 once verified.

### Stage 5 — Measure admission and history costs

**Pending · Investigation and decision.** These are source observations. Measure before proposing
production changes. Report each conclusion separately, including a decision to leave code alone.

| Question | Experiment | Boundary |
| --- | --- | --- |
| Can admission reuse a profile within one validation round? | Count repository reads in `JobAdmissionService.RequireCompleteTwoWayReviewAsync` and `TwoWayReviewService` for one and several two-way pairs. The one-pair path currently appears to read four times. Compare one read per definition in each of two rounds. | Preserve validation on both sides of gate acquisition. Change a definition between rounds and require rejection. Never cache across the gate, submissions or profile edits. |
| Does history lookup dominate small changes? | In `OneWayReviewHistory.ReadAsync` and `FileSystemJobStore.ListJobsAsync`, compare matching and differing paths with 0, 100 and 1,000 unrelated runs. Include grouped children. Count listings and summary reads, time and memory. | Preserve the latest eligible verified copy after settlement, pair binding and failure handling. Include a later unrelated job, unavailable history and cancellation. |

Run focused service and storage tests. Record costs, confidence and a recommendation. Keep measurements
test-local. If justified, propose a separate scoped change with rollback and restart tests. A persistent
index would need an explicit design decision. Continue to Stage 6 regardless of whether savings justify work.

### Stage 6 — Verify the complete workflow and refresh guidance

**Pending · Review, verification and documentation.** Run the standard suite and the opt-in checks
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
dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false --logger "trx;LogFilePrefix=standard" --results-directory artifacts/scan-plan/standard
```

Include any newly named suites in the filters. Count passed, failed and skipped cases separately.
Use a separate results directory per run. For full verification, use a dedicated PowerShell session
with `AEGISSYNC_RUN_UI_TESTS=1` when the desktop is available, `AEGISSYNC_RUN_PERF_TESTS=1`
and `AEGISSYNC_RUN_DISK_TIMING_TEST=1` on suitable storage. Repeat the unfiltered command with
`artifacts/scan-plan/full` and close that shell. Retain TRX and fixture counts locally. Commit the
tests and concise conclusions, excluding machine-specific output and private folder contents.

## Final User Test Instructions

**Pending after implementation.** Use the same updated build for the desktop, Orchestrator and
both endpoint roles. Work only in disposable roots on a configured setup. Use plain ASCII fixture files without a BOM or trailing newline. See
[Choose a comparison](../../../docs/AegisSync-UserManual.md#choose-a-comparison).

1. Create a saved **Mirror left to right** job. Recreate the mirror fixture above. Choose **Run**.
   Review must propose only the right-only removal. Check the preparation result and recorded
   snapshot for one file and five bytes hashed. Close Review without approving. Both files must remain.
2. Repeat with **Run with deep verify**. Check that the matching file is compared on both sides.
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
   the [installation plan](2026-12-14-acceptance-installer.md). Rebuild the installer from a clean,
   verified revision when packaging is requested.

## Related material and decisions

Read [AGENTS.md](../../../AGENTS.md), [README](../../../README.md), the [project guide](../../../docs/PROJECT-GUIDE.md)
and the architecture, decisions, progress and handoff in `.agents/context/`. Consult the architecture,
coding, persistence, service/job and both UI standards in `.agents/standards/`. In `docs/`, use
`AegisSync-Design.md`, `AegisSync-Requirements.md`, `AegisSync-SystemArchitecture.md`,
`AegisSync-SafetyRequirements.md`, `AegisSync-QualityRequirements.md`, `AegisSync-UIBehaviour.md`,
`AegisSync-ResumeRecoveryDesign.md` and `AegisSync-Performance-Evaluation-Design.md`.
ADR-020 concerns execution ETA. This work concerns preparation.
Keep [Phase 16](2026-12-15-phase-16-endpoints-and-licensing.md) separate. If the endpoint model
changes first, repeat the measurements per configured endpoint and retain the same safety checks.

## Completion log

- **2026-12-17 · Planning only.** Recorded the earlier measurements, source findings and acceptance
  targets against the code committed as `e532563d`. Standard Release verification of that baseline
  passed 1,356 tests with 15 opt-in skips. The new regression scenarios have yet to run. Stage 1 is next.
