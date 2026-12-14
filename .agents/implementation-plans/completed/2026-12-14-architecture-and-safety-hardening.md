# Phase 15 — Architecture and safety hardening

Implementation complete · Installed acceptance pending · Created and updated 2026-12-14 · Ruben and Codex · 0.95 beta, dev 56366f6

## Goal and decisions

Implement all ten findings from the Astra architecture review. An unreadable incumbent vanished from admission, preparation could trust an unapproved spool and root recreation left later writes bound only to an earlier absence. Preserve reviewed intent and evidence across submission, interruption and publication. Keep the existing UI, Orchestrator and two endpoint roles. No new sync policies, dependency changes, general rewrite, version bump or live installation.

Use AGENTS.md, README.md, docs/PROJECT-GUIDE.md, the AegisSync design, requirements, numbered rules, system architecture, resume/recovery, UI, CLI, operations and installation references. Follow .agents/context and .agents/standards for architecture, coding, persistence, services and UI. Use implementation-plan, plan-runner, scoped code, architecture and UI reviews and documentation-refresh.

Decision preflight is complete. The owner accepted the review recommendations. Apply BR-DELETE-002 at first commitment of destructive Mirror work, require new Review on a stale saved pair and preserve accepted receipts. Never infer permission or absence from failed reads. Use the existing scheduler cadence to return waiting slots without expiring work. Shared deployments require the same build on all roles. Drain active work first. Historical job migration is outside the supported scope. Retain all authoritative proof and jobs until explicit, previewed cleanup. Only replace derived checkpoints. Never clear a baseline or resubmit work to recover uncertain evidence.

## Stages

For every stage run a Release solution build and affected tests using the commands below with a class filter as appropriate. Record results here. Continue automatically after review and passing checks. Stop dependent work on a failed safety assertion, fix it and retest. Each rollback point is the preceding verified source state, with services quiesced together and all evidence preserved. Document each changed contract in 15F.

### 15A · Implementation and regression tests · C1

Separate strict reservation inspection in IJobStore and FileSystemJobStore from tolerant display listing. Under the dispatch gate include recently settled jobs and verify active dispatch evidence. Retry incomplete startup. Lock job.json between two conflicting submissions and verify no dispatch, then restore readability and confirm exclusion. Preserve legitimate report-only jobs and disjoint reservations. Risk is treating unknown as free or discarding a recent settlement.

### 15B · Implementation and trust tests · H1 and H2

Share the endpoint monitor decision across execution, preparation, import, deep verification and settlement. Bind manifest headers to operation identity. Carry the created root's journal identity through subsequent signed work and final observation. Test readable denied roots, mismatched manifests, replacement and replay. Fail closed without advancing a generation. Preserve approved recreation and deliberate absence.

### 15C · Implementation and recovery tests · H3, M1 and M2

Give failed submit claims and incomplete endpoint startup scans a retry owner. Reconcile receipts, owner and job before requeue. Bound two-way observation and avoid repeated scratch imports. Release heavy operation state at safe settlement. Test outages, retries, duplicate suppression, completed batches and healthy-job progress. Preserve shutdown and durable active work.

### 15D · Implementation and contract tests · M3 and M4

Project receiver volumes from approved actions into progress and rebuild outdated derived state. Report diagnostic ownership and validate published reports from both readers. Test right-to-left and mixed directions, interrupted publication and local reports. Preserve admission calculations and report formats.

### 15E · Implementation and UI tests · M5 and Mirror

Keep stored pair identity and effective policy distinct from fresh saved settings. Resolve prior-run commands through current definition identity. Revalidate destructive Mirror settings before first commitment. Test custom IDs, stale edits, receipt retry and mandatory fresh Review. Preserve existing named job Run.

### 15F · Review, documentation and verification · L1

Review changed boundaries and source readers. Align comparison, claim order, retries, deployment and status documentation. Build, run the full suite and local isolated service and scale checks. Rebuild the acceptance kit and verify its evidence. Keep installed-host acceptance separate.

## Final User Test Instructions

Run these commands from the repository root in PowerShell with the .NET 11 SDK.

```powershell
dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false
dotnet test AegisSync.slnx -c Release --no-build -m:1 -nodeReuse:false
```

The standard run should pass 1,250 tests with seven opt-in skips on this revision. Use the extra commands in the completion log for five of those tests. The remaining two desktop tests need an available interactive session.

### Windows acceptance candidate

Use disposable data and separate test service accounts. From the repository root check the setup before transferring the same file to FIREBIRD and AEGIS.

```powershell
$kit = 'artifacts/acceptance-installer/20261214T100231Z-b1bd1acd'
Get-FileHash -Algorithm SHA256 -LiteralPath "$kit/AegisSync-Acceptance-0.95.0-beta-win-x64-20261214T100231Z-b1bd1acd.exe"
```

Expected SHA-256 is `BD9449163B1D3F6764D2E591D9E85028D8E8CFC5BC1B76AEAFAA0DDF8FC34F63`. Check both installed copies of `build-info.json` for `20261214T100231Z-b1bd1acd`. This working-tree build replaces the earlier 0.95 beta candidate for these tests.

1. Drain any active work first. Follow [installation and replacement](../../../docs/AegisSync-AcceptanceInstallation.md). Start endpoints first and the Orchestrator last. Run `.\Cli\aegissync.exe maintenance check` from the installation directory. Confirm the roles and both spools are ready. Complete the linked two-way checklist, then continue here.
2. Run Keep in each direction and Synchronise with writes on both sides. Compare destination free space with the receiving volumes. Recreate a reviewed missing root and check the new generation and destination checksums. The automated replacement test must leave the preceding generation intact.
3. Prepare a saved Mirror job with a disposable destination extra. In a second session change to Keep and save before the first submission. The old destructive plan must be refused and the extra retained. Use **Run again** on a prior run and confirm the current definition opens a new Review without submitting. Check the original Review still shows the historical pair and policy.
4. With the test services idle, make the test spool unavailable to the Orchestrator and restart it. Confirm the service reports the outage or refuses startup and no unapproved scan, dispatch or settlement occurs. Restore the original permissions and check recovery. Use the automated denied-writer test for the readable but unapproved case.
5. Interrupt one role at a time during transfer or verification using the [operator guide](../../../docs/AegisSync-Operations.md). Check that a conflicting submission cannot bypass active work. Verify the same run resumes once, completed writes stay complete and the report agrees with the job identity, status, coordinator and revision. Record healthy-job delay during outages and memory after repeated large runs.
6. Retain the build ID, run IDs, role logs, endpoint proofs, action journal, `<JobsRoot>\<runId>\job.json`, both files under `reports\` and the baseline generation. Restore test permissions, allow active work to settle and use the installation guide for removal. Preserve all evidence. Record any failure before retrying.

Installed lifecycle, real SMB permissions and sustained separate-host load are pending.

## Completion log

- 2026-12-14 · Plan prepared after checking the review against current sources, solution and active plans. No overlapping Phase 15 plan. Start 15A.
- 2026-12-14 · 15A verified. IJobStore, FileSystemJobStore, submission and recovery now inspect reservations strictly, check dispatch shape and retry incomplete startup. Locked job.json during both conflict tests and startup. First focused run exposed an error-message ordering regression. Restored revision-first rejection. Release build (--no-restore) and filtered solution tests (OrchestratorHttpContractTests|OrchestratorJobRecoveryServiceTests|OrchestratorPlanSubmissionServiceTests|OrchestratorHostedServiceStartupTests|FileSystemJobStoreTests|TwoWayServiceTests|OrchestratorEngineHttpContractTests, FullyQualifiedName~ per class) passed 149, zero failures. Continue to 15B.
- 2026-12-14 · 15B verified. Shared availability now gates worker and manifest reads, including execution observations. Manifest identity is mandatory. CreatedRootEvidence reads the signed creation and journal before later phases. The endpoint pins and checks new identities and settlement checks them again. Verified Release build and EndpointManifestImporterTests|FileEndpointRunPreparationWorkerTests|TwoWayServiceTests|EndpointWorkServiceTests|RunPreparationDirectorTests|EndpointDeepVerificationServiceTests (104 passed). Added actual directory replacement before settlement, reran RootRemovalCanRestore (both variants passed, including unchanged baseline on replacement). Used validated in-memory reads for execution to eliminate repeated scratch imports early. Continue to 15C.
- 2026-12-14 · 15C verified. The exclusive queue owner reconciles inactive claims every five seconds, excluding active workers. Endpoint startup retries incomplete scans with capped backoff. Managed probes return pending, large two-way jobs sample routed terminal evidence and completion releases batch references. Added tests for locked and live claims, repeated pickup, four pending observations with a fifth healthy one and scoped cache release. Updated the obsolete topology assertion after the first run. Release build and EndpointWorkRecovery|EndpointHostedService|OrchestratorHostedService|DeferredRunObserver|OrchestratorJobRecoveryService|FileEndpointRunPreparationWorkerTests|FileEndpointExecutionWorkClientTests|TwoWayServiceTests|SubmitProtocolTests|CurrentServiceTopology passed 83. Throughput over real shares remains an acceptance check. Continue to 15D.
- 2026-12-14 · 15D verified. Progress checkpoint v3 derives receiving roots from approved actions. Status deduplicates volume labels. ReportBuilder labels CLI diagnostics, both JSON consumers verify identity, revision and terminal status. CLI streams checked reports and labels interim output. Added mixed direction, ignored action, provenance and stale file cases. Release build and ExecuteCommandTests|OrchestratorHttpContractTests|ReportBuilderTests|JobProgress|JobDetailsViewModelTests|AdaptiveEta passed 108. Continue to 15E.
- 2026-12-14 · 15E verified. Saved-job plan writer, reader and review revision capture pair and effective one-way policy. Admission rechecks Mirror before sealing, preserves committed retries. Run again resolves current settings by ID, honors inline save and requires fresh Review. Added custom pair, renamed and replaced job, stale Mirror and receipt cases. Release build and NewJobWizardViewModelTests|JobDetailsViewModelTests|OrchestratorEngineHttpContractTests|GetJobDefinition|JobAdmissionService|JsonSyncPlan|WizardEngineService passed 159. Existing roadmap numbered future diagnostics 15. Preserve that scope as Phase 16 to make room for this requested phase. Continue to 15F.
- 2026-12-14 · 15F complete. Checked the ten findings against the changed paths and reviewed ownership, code, UI bindings and documentation. No new dependency direction or endpoint command. A full-suite contract test caught local cache cleanup on the endpoint execution port. Separated IJobOperationCache and kept the contract test intact. Extended reservation coverage to corrupt metadata, incomplete dispatch evidence and settlement during sampling. Aligned comparison, claim order, retries, report provenance, deployment and Review guidance. The former future diagnostics and documentation phase is now Phase 16.
- Release build passed with zero warnings and errors. The final standard suite passed 1,250 with zero failures and seven opt-in skips. Separately passed the 2,000-pair verification sample and four WPF tests including two using isolated local services. These exercise the Run again button, fresh Review and real two-way transfers. Total distinct passed 1,255. The two WpfSmokeTests requiring the interactive desktop were left for an available session.
- Built the self-contained Windows x64 candidate with Inno Setup. Verified the installer against its .sha256 file and the desktop, CLI and service executables against build-info.json. Build 20261214T100231Z-b1bd1acd identifies 56366f6 plus working-tree changes. No installation, service registration or live synchronisation was performed. Next gate is the installed acceptance checklist above.

### Local verification commands

Run from the repository root with .NET 11 and restored dependencies. Stop on any failure. The last line requires Inno Setup 6 and generates a new build identifier. Use the recorded build for this acceptance run.

```powershell
dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false --no-restore -v:q
dotnet test AegisSync.slnx -c Release -m:1 -nodeReuse:false --no-build --no-restore
$env:AEGISSYNC_RUN_PERF_TESTS='1'
dotnet test tests/AegisSync.Infrastructure.Tests -c Release --no-build --no-restore -m:1 -nodeReuse:false --filter FullyQualifiedName~DeepVerificationPerformanceTests
$env:AEGISSYNC_RUN_UI_TESTS='1'
dotnet test tests/AegisSync.Presentation.Wpf.Tests -c Release --no-build --no-restore -m:1 -nodeReuse:false --filter "FullyQualifiedName~RunPreparationViewModelSmokeTests|FullyQualifiedName~JobsViewDefinitionTests"
Remove-Item Env:\AEGISSYNC_RUN_PERF_TESTS, Env:\AEGISSYNC_RUN_UI_TESTS
& ./installer/build-installer.ps1
```
