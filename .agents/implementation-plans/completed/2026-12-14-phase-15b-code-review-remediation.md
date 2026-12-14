# Phase 15B — Code review remediation and recovery hardening

Completed 2026-12-14. Local implementation and automated verification passed. Attended and installed acceptance remain pending. Owner requested planning and implementation of all 13 findings from the v0.95 beta code review after Phase 15. This is a separate phase from the internal stages of [Phase 15](2026-12-14-architecture-and-safety-hardening.md).

## Scope and decisions

The approved review establishes the corrections. No open product decisions. Preserve the four roles, explicit Review and approval, absent-folder and copy-back behavior, report-only runs, stable identities, verified local finalization and inspectable failure evidence. Prefer blocked recovery over a second writer or speculative replay. No new sync policies, release, version change, external installation, automatic data repair or unrelated refactoring. Run matched builds, drain previous work before replacing roles and retain approved paths, receipts and evidence. Keep historical readers compatible where possible. New optional result information follows the existing artifact lifetime. No migration of old jobs or mixed-version live execution.

Read README, AGENTS, PROJECT-GUIDE, AegisSync Design, ImplementationPlan, Requirements, SystemArchitecture, ResumeRecoveryDesign, CliReference, UIConcept and numbered business, safety, quality and UI rules under docs. Apply .agents/context and .agents/standards including architecture, coding, persistence, services and UI. Follow implementation-plan and plan-runner. Review local evidence mapping and projection boundaries before extraction. No dependency direction change.

## Stages and execution control

For each implementation stage run affected Release tests, review new and existing safety cases, log evidence below and automatically continue. Stop dependent work on a failed safety assertion, correct it and retest. Rollback at each preceding verified source boundary with the roles stopped together, preserving jobs, staging, journals and receipts. Refresh documentation at closure. Installed and interactive acceptance are tracked separately.

1. **Implementation and tests · H1, H2.** TwoWayReviewService compares present root identities to stored generations. JobDetailsViewModel clears stale status and binds commands and replies across saves to the original selection. Test replacement on both sides, stale selection and return to the same ID. Preserve valid recreation, saved pair identity and correct controls.
2. **Implementation and tests · C1, M5, M1, M3.** Centralize persisted endpoint evidence checks before replay, terminal projection or cancellation, with operation-specific proof and path checks. Recover closed source proof before restaging. Bound new staging names including backup suffixes. Test foreign and valid states, interrupted proof publication, long paths and existing operations. Never credit a different action or overwrite a consumed handoff.
3. **Implementation and tests · H3, H5.** Give contended claims a fair retry owner through initial reads and progress. Separate definitive batch mismatches from retryable work. Preserve actual hashes and failed location through worker, client, reconciliation and reports. Test contention, invalid requests, mismatches and siblings. Preserve rejection and cancellation.
4. **Implementation and tests · H4, H6.** Preserve pre-job failure evidence independently of the submit queue, project it through single and grouped status and keep reservations when prior publication is uncertain. Check real storage, restarts, cleanup and invalid dispatch evidence. Do not redispatch uncertain work.
5. **Implementation and tests · M2, M4, L1.** Bind preview and deletion to physical identity. Reject replacements and retain partial outcomes. Measure report completion cost, reduce redundant event reads and materialization with parity and cancellation tests. Correct headers and misleading queue contracts.
6. **Verification and documentation.** Review code, architecture, UI and documentation. Update roadmap, recovery and operator guidance. Build and test the solution, run opt-in noninteractive checks, check diff and solution links. Prepare a fresh local acceptance kit when checks pass. Preserve the earlier kit. Record pending manual checks and file completed plan.

## Verification

From the repository root run `dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false` and `dotnet test AegisSync.slnx -c Release -m:1 -nodeReuse:false --no-build`. During stages use `dotnet test tests/AegisSync.<project>.Tests -c Release -m:1 -nodeReuse:false` with class filters as recorded. Use disposable fixtures, real filesystem transitions and deterministic delayed-control tests.

## Final User Test Instructions

**Installed acceptance is pending.** The owner reported both attended desktop smoke tests passed
on v0.96 beta. Use disposable test data and the same acceptance kit on both machines. Check
the [current handoff](../../context/HANDOFF.md) for the kit. The v0.95 commands below identify
the earlier Phase 15B candidate. Preserve any
previous evidence and let all jobs settle before replacing a role. Never remove live evidence to
simulate a failure. The [acceptance guide](../../../docs/AegisSync-AcceptanceInstallation.md)
covers role installation, pairing, credentials, protected settings, upgrades and removal.

1. From the repository root in PowerShell, check the candidate before copying it to both machines.

   ```powershell
   $setup = Get-Item -LiteralPath '.\artifacts\acceptance-installer\20261214T111820Z-1d9f7c6a\AegisSync-Acceptance-0.95.0-beta-win-x64-20261214T111820Z-1d9f7c6a.exe'
   (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash
   ```

   Expect `DA69A0255F19702335D27F3AE3DB72C8EA9873317A90FDE6C8012C3D4798CA9E`. Install on FIREBIRD and AEGIS. Verify
   `build-info.json` contains `20261214T111820Z-1d9f7c6a` on both hosts. Start the endpoints then the Orchestrator.
   As the operator on the control machine, substitute the configured selector if necessary.

   ```powershell
   Set-Location "$env:ProgramFiles\AegisSync Acceptance"
   .\Cli\aegissync.exe maintenance check --orchestrator-url aegissync://localhost:51428
   ```

   Expect completed startup recovery, recent polls, two reachable spools and Idle on a quiet setup.
   Check the role accounts and actual restricted paths, including refusal of an unapproved path.
2. Run a checksum two-way pair. Verify hashes and the published baseline. Set aside one present
   root and create an empty folder in its place. Refresh must block without preselecting deletions.
   Restore the original folder. Separately test an absent folder on a reachable volume, Review,
   copy-back and conflict choices. Disconnecting the volume should block the scan.
3. Switch Jobs rows while edits save before Cancel. The newly selected run must receive no command.
   Repeat with a group, Pause, Resume and returning to the first row. Verify persisted edits.
4. Exercise long nested paths, overwrite and Mirror on disposable data. Interrupt SMB and restart
   each role separately during staging, after source proof, around rename and during reporting.
   Compare actual destination SHA-256 with Jobs, the next Review and both reports. A consumed
   stage must not be copied again. No second job may gain an uncertain reservation. Leave
   uncertain runs and spools intact for investigation. Check available space and sustained load.
5. The automated fixtures below cover inconsistent evidence and denied archive access. Inspect
   endpoint `working`, `failed` and `completed`, `<JobsRoot>\<runId>\job.json`, the action journal,
   `current-state.json` and `reports\report.json` and `reports\report.md`. A saved row from another
   run cannot count as finalized. A mismatch leaves the destination unchanged and reports the
   actual evidence location. A failed admission remains visible after queue-only cleanup.
6. In Settings → Clear setup, preview only the intended test areas. Replaced entries must stop
   removal. Preserve role logs, build ID, run IDs and outcomes before any deliberate cleanup.
   Use [the operator guide](../../../docs/AegisSync-Operations.md#preview-and-clear-setup).
   Stop the isolated test roles and restore the test environment per the installation guide.

On a build with the Review refresh fix, prepare a one-way job with two disposable pairs that
both contain a folder with the same relative name. Skip one of those folders and re-include
one of its files. Change a file outside AegisSync, add a file and remove one shown in Review.
Select **Refresh** next to **Close**. Verify that surviving choices remain on the intended
pair, the removed difference disappears and the new file appears with the fresh plan's default.
Select several rows in a one-way pair and press the dash on a selected row. The selected items
should be skipped. Open the action menu and check the three icons in order. In both one-way and
two-way Review, test either direction and the double arrow.
Check the resulting actions and unresolved conflicts, and confirm unrelated rows remain
unchanged before clicking **Run**.

To repeat the two desktop automation checks, run them from the repository root during an attended session.
Use a fresh PowerShell window and close it afterward to end the opt-in setting.

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = '1'
dotnet test tests/AegisSync.Presentation.Wpf.Tests -c Release -m:1 -nodeReuse:false --filter FullyQualifiedName~WpfSmokeTests
```

Expect both tests to pass, covering the real desktop connection and the wizard through visible
job submission. The controlled recovery fixtures can run without interacting with the desktop.

```powershell
dotnet test tests/AegisSync.Service.Tests -c Release -m:1 -nodeReuse:false --filter "FullyQualifiedName~OrchestratorDeferredCompletionTests|FullyQualifiedName~OrchestratorHttpContractTests"
dotnet test tests/AegisSync.Application.Tests -c Release -m:1 -nodeReuse:false --filter "FullyQualifiedName~EndpointWorkServiceTests|FullyQualifiedName~TwoWayBaselineTests"
```

## Completion log

- 2026-12-14 · Preflight reviewed existing working changes, active plans and prior review. Separate-machine acceptance remains with the operator.
- 2026-12-14 · Stage 1 passed. TwoWayReviewService and JobDetailsViewModel now guard directory continuity and control selection. Release filters TwoWayBaselineTests (12) and JobDetailsViewModelTests|JobsListViewModelTests (94) passed, including Fast/Checksum replacement on both sides and delayed save A → B → A. Next, endpoint evidence.
- 2026-12-14 · Stage 2 passed. Extracted EndpointItemEvidence for identity, path, digest and proof checks across replay and cancellation. EndpointWorkService recovers a published source proof and StagedPayloadName bounds long components. Application filter EndpointWorkServiceTests|StagedPayloadNameTests|EndpointWorkRunnerTests passed 81 and Infrastructure FileEndpointExecutionWorkClientTests passed 22. File probes rejected foreign state and incomplete staging metadata. With production staging fields the fresh worker reused proof without recreating a consumed stage. A 213-character relative path now yields a writable 79-character name. Next, contention and mismatch evidence.
- 2026-12-14 · Stage 3 passed. EndpointWorkService defers inaccessible requests and preserves definitive verification evidence in item and result JSON, through FileEndpointExecutionWorkClient and reconciliation to reporting. Release filters FileEndpointExecutionWorkClientTests|EndpointWorkArtifactStoreTests passed 38 and EndpointWorkServiceTests|EndpointCoordinatedStagedExecutorTests|ReportBuilderTests|OrchestratorJobReconciliationServiceTests passed 124. Both Windows lock windows now pass. Wrong 123-byte payload produced DestinationVerificationFailed, one attempt, digest and retained location. Progress I/O was already handled inside WriteProgressAsync. Next, durable failures and reservations.
- 2026-12-14 · Stage 4 passed. FileSubmitQueue and FileSystemJobGroupStore durably retain failures before claim release. Queries, controls and details use the retained reason. OrchestratorJobRecoveryService fences running jobs with invalid proof, including during cancellation. Only Created guarantees no prior dispatch. Service filters OrchestratorHttpContractTests|OrchestratorControlDeliveryTests|OrchestratorHostedServiceStartupTests passed 60, Application OrchestratorJobRecoveryServiceTests|OrchestratorPlanSubmissionServiceTests passed 47 and Infrastructure SubmitProtocolTests passed 10. A repeated file probe found the failed single run and kept the failed group child after queue cleanup. Next, Windows cleanup and report cost.
- 2026-12-14 · Stage 5 passed. SystemFileSystem and FileSystemSetupDataCleaner check volume and file identity on the removal handle. All 13 cleanup tests passed including same-metadata replacement of both files and directories and partial outcomes. Corrected queue and responsibility comments. The synthetic 10k, 100k and 500k report test used three events per action and a null output stream. At 500k the observed test-process peak fell from 1,716 to 435 MiB and elapsed time from 2,327 to 1,148 ms. Journal reads fell from three to one. Streamed JSON and Markdown matched rendered evidence and respected cancellation. This measures local processing only. Next, integrated checks and acceptance kit.
- 2026-12-14 · Stage 6 review. No new dependency direction or service role. EndpointItemEvidence owns validation and terminal conversion, JobDetailsViewModel uses a common selection guard and the Orchestrator retains reservations. Verified with real service fixtures that a foreign success led to zero finalized files and one failure in both reports, and that removing dispatch proof after delivery blocked conflicting work until the original evidence returned. Verified original stage retention on denied archive access, source state write interruption after proof and jobs cleanup preview of the retained admission reason. The initial solution run passed 1,281 tests. After adding eight cases, a repeat exposed a free-space test that relied on two samples differing by less than 1 MiB. Adjusted only the scenario in OrchestratorHttpContractTests to request two thirds of available space per plan and assert both fit separately. Repeat verification before packaging.
- 2026-12-14 · Stage 6 passed. On Windows with .NET SDK 11.0.101, Release restore with NuGetAuditMode=all and the solution build passed with zero warnings and errors. The isolated group capacity test passed three times, then all 1,289 standard tests passed across seven projects. Of eight opt-in tests, two performance and four noninteractive WPF checks passed separately. The two FlaUI WpfSmokeTests require an attended desktop. The final checks used these commands in PowerShell from the repository root.

```powershell
dotnet restore AegisSync.slnx -p:NuGetAudit=true -p:NuGetAuditMode=all -m:1 -nodeReuse:false
dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false --no-restore -v:q
foreach ($iteration in 1..3) {
    dotnet test tests/AegisSync.Service.Tests -c Release -m:1 -nodeReuse:false --no-build --no-restore --filter "FullyQualifiedName~SubmitGroup_BlocksWhenAggregateDestinationSpaceExceedsVolume"
    if ($LASTEXITCODE) {exit $LASTEXITCODE}
}
dotnet test AegisSync.slnx -c Release -m:1 -nodeReuse:false --no-build --no-restore
$env:AEGISSYNC_RUN_PERF_TESTS='1'; dotnet test tests/AegisSync.Infrastructure.Tests -c Release --no-build --no-restore -m:1 -nodeReuse:false --filter "FullyQualifiedName~DeepVerificationPerformanceTests|FullyQualifiedName~RunReportScaleTests.LargeReports"
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests/AegisSync.Presentation.Wpf.Tests -c Release --no-build --no-restore -m:1 -nodeReuse:false --filter "FullyQualifiedName~RunPreparationViewModelSmokeTests|FullyQualifiedName~JobsViewDefinitionTests"
.\installer\build-installer.ps1
```

- 2026-12-14 · Packaged acceptance candidate 20261214T111820Z-1d9f7c6a from working changes after 56366f6. Verified the manifest, desktop, CLI, service and setup SHA-256 values. Previous build retained. Updated roadmap, recovery design, operator, CLI, UI, safety and installation guidance, decision context, progress and handoff. No installation, release or commit. Next, attended and separate-machine acceptance including SMB, restart, permissions, cleanup, low space and sustained throughput.
