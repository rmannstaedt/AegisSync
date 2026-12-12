# Implementation Plan: Endpoint identity, recovery, and operator workflows

Status: Completed
Created: 2026-12-12
Last updated: 2026-12-12
Baseline: `fbc6061`
Owner: AegisSync / Codex

## Goal

Correct the operational, safety, and ownership findings from the whole-solution architecture review. Complete the high-priority execution and recovery stages before the operator-facing and maintainability stages.

Use `AGENTS.md`, `README.md`, and the project guide, design, requirements, numbered safety rules, system architecture, resume and recovery design, CLI reference, and UI behavior docs under `docs/`. Apply the architecture, persistence, service, coding, and UI standards under `.agents/standards/` and the decisions under `.agents/context/`. Use `plan-runner`, `refactor-planning`, `code-review`, `architecture-review`, `ui-review`, and `documentation-refresh` for their applicable planned checks.

## Decisions and constraints

- FIREBIRD reads the authoritative left tree. AEGIS verifies and finalizes on the right. Reject a conflicting endpoint assignment before managed preparation or execution. Standalone CLI diagnostics remain available.
- Pause immediately signals in-flight file work to stop. The durable UI state changes to Paused only after worker settlement. All authorized shared-workstation GUI operators may submit, stop, clear, and edit jobs. Keep private service storage within its service boundary.
- New beta artifacts may require regeneration. The owner confirmed there are no historical jobs to migrate. Coordinate replacement of all three roles when changing the plan or endpoint protocol. Unsupported artifacts must fail clearly and before dispatch.
- Use one-way copy and endpoint-local checksum/verified same-volume finalization throughout. Two-way sync, deletion phases, installer work, and the deferred 500,000-action memory measurement remain outside this plan.
- Keep current run and group presentation, review semantics, partial pair preparation, and polling behavior unless corrected by a finding. Implementations and tests can proceed with isolated storage. Physical H: and separate-machine acceptance are post-implementation checks.
- Preflight found no unresolved user decision. The visible topology and product decisions above determine the behavior. Preserve the existing active H: acceptance plan while running this implementation plan.

## Stages

All stages are authorized for automatic continuation. After each implementation stage, inspect the affected boundaries, run the focused regression checks, and record exact results here. Stop dependent work only for a documented failing invariant or concrete inaccessible prerequisite. Use independently buildable stage diffs as rollback points and preserve user work.

### 1. Bind preparation, approval, dispatch, and recovery to the same endpoints

- **Implementation.** Centralize the fixed beta topology. Validate submitted profiles, bind endpoint IDs with the left/right roots in the plan contract and approval revision, and retain the binding in the sealed plan and dispatch evidence. Reject missing or mismatched bindings where managed work is admitted, dispatched, or recovered. Bind CLI-produced plans consistently with the supported default while preserving standalone use. Review Domain, plan generation, JSON adapters, admission, staged execution, and recovery.
- **Exit evidence.** Validate compatible and mismatched profiles, persisted plan round trips, approval revision changes, and dispatch and recovery rejection without endpoint work publication. Run Application, Infrastructure plan, CLI, and Service admission tests affected by the new contract.

### 2. Resolve exchanged artifacts and staged data in the consuming role's namespace

- **Implementation.** Derive manifest and source-proof artifact locations from signed operation identities and configured local views of the exchange roots. Represent endpoint-local data roots and the source's writable view of destination staging explicitly. Keep the existing local deployment and add checked translation for separate-machine deployments. Bind mapping inputs to execution and recovery evidence. Keep finalization on the destination and preserve storage/path checks and proof correlation.
- **Exit evidence.** Test distinct namespace views, manifest lookup and proof import through local spool locators, staging path translation, path policy rejection, and recovery with a mismatched root. Run the existing endpoint execution and deferred completion fixtures.

### 3. Make endpoint spool ownership exclusive through shutdown and restart

- **Implementation.** Acquire one cross-process lease per physical spool before startup recovery. Hold it until in-flight worker loops have drained during shutdown. Use the same lease for separate and combined endpoint hosts. Prevent the same root from being used by two endpoint roles.
- **Exit evidence.** Start competing owners against an isolated spool, show that the second cannot reclaim live claims, and verify recovery after release. Cover cancellation and orderly worker drain.

### 4. Check the real destination capacity and reserve it across runs

- **Implementation.** Resolve Windows volume, mount point, and SMB storage identities through Infrastructure. Separate free-space probing from local admission locking. Persist capacity commitments with dispatch evidence and account for other nonterminal runs under the same gate as path reservations. Rebuild commitments after restart and release them at settlement. Reuse resolved storage identity for overlap checks, with explicit behavior when physical identity is unavailable.
- **Exit evidence.** Cover UNC and mounted-folder capacity, overlapping aliases, two disjoint runs sharing capacity, storage already consumed by staged work, and an unavailable share with unrelated edits and submissions proceeding. Verify that insufficient or unknown capacity fails safely.

### 5. Settle interrupted and timed-out preparation operations

- **Implementation.** Reconcile orphaned wizard tasks on startup and persist pending endpoint cancellation per target. Record abandonment before a timed-out work request can be forgotten. Preserve usable pairs when a peer cannot prepare. Ensure Clear Setup and new preparation see unsettled work until endpoint evidence arrives.
- **Exit evidence.** Exercise abrupt restart with and without cancellation already recorded, queued pickup timeout, partial-pair results, absent endpoint followed by reconnection, and eventual Clear Setup eligibility.

### 6. Isolate deferred recovery and bound degraded progress

- **Implementation.** Give ready deferred runs individual reconciliation scheduling with bounded concurrency. Preserve independent endpoint controls. Serve compact progress in the normal path and schedule one bounded journal projection rebuild per run when the checkpoint is unavailable. Use the durable outcome while the ETA is unavailable.
- **Exit evidence.** Hold one recovery probe and demonstrate another run reaching its next pass and publishing final reports. Prove concurrent status reads do not independently load large plans or replay the journal, then verify the rebuilt totals and ETA.

### 7. Make single submission, named-job history, and settings safe to retry or edit

- **Implementation.** Bind one-pair submissions to a durable request identity and receipt, preserving one-run interaction and creating a distinct identity for a later explicit run. Use immutable server-owned job definition IDs for run history while retaining readable names. Require the displayed settings revision on save and surface stale edits through the configuration UI.
- **Exit evidence.** Exercise response loss and retry, concurrent equal and changed request contents, delete/recreate/reopen with persisted history, and two configuration editors saving from the same revision. Check the durable files and the observed GUI state.

### 8. Give standalone CLI work and report opening clear ownership

- **Implementation.** Assign diagnostic staging to the run and record a durable interrupted outcome. Share verified completion behavior where compatible with standalone execution. Serve standard and deep-verification reports over the authorized control channel for local opening, retaining the existing safe explicit folder reveal behavior and displaying retrieval errors.
- **Exit evidence.** Exercise cancellation during actual staging, terminal file and CLI status inspection, and two distinct staging names. Open a published report through a client without direct service-folder access, and check missing and stale report outcomes.

### 9. Separate endpoint operation handling, clarify health, and update docs

- **Implementation.** Keep one endpoint claim, trust, and settlement lifecycle. Extract cohesive operation work from the broad coordinator along existing state boundaries. Label spool reachability separately from service readiness. Refresh current bounded concurrency, role setup and namespace paths, revision and retry behavior, report access, CLI outcomes, recovery, and durable format documentation.
- **Exit evidence.** Review affected architecture, implementation, and GUI boundary paths. Validate references and the solution's plan entry. Run the endpoint behavior and WPF/Presentation regressions, then the full build and default suite.

## Verification and release acceptance

Use `dotnet build AegisSync.slnx -nodeReuse:false` and `dotnet test AegisSync.slnx -nodeReuse:false` at integrated closure. Record focused and integrated results separately. Exercise persisted transitions rather than relying solely on source checks. Report hardware, inter-machine, or interactive scenarios that remain open after implementation.

## Final User Test Instructions

1. From `D:\Visual Studio\AegisSync`, run the [isolated H: launcher](../../../docs/PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h). It builds .NET 11 and starts the Orchestrator, FIREBIRD, AEGIS, and WPF. Keep the launcher PowerShell session open. Populate `Left-A` and `Left-B` in the printed test root with disposable data and include files large enough to observe copy and verification. Create a saved job with the corresponding left and right folder pairs.
2. Run the two pairs once without interruption. Expect `Run succeeded.` in Review and a `Completed` state after publication of `Jobs\<runId>\reports\report.md` and `report.json` for each pair. The `completionRevision` in `job.json`, `current-state.json`, and the final reports should match. Keep the run IDs and compare selected source and destination SHA-256 values with `Get-FileHash -Algorithm SHA256`.
3. Repeat with fresh, empty destination folders inside the test root. In the launcher session run `Restart-AcceptanceService Firebird` during copy. In another run use `Restart-AcceptanceService Aegis` while destination verification is active. Expect the interrupted operation to resume or retry from its durable state, with no partially finalized file. Check the endpoint consoles or the role-specific `Logs` folders, the endpoint result artifacts, and the final run reports. Use Pause during a separate staged copy to verify it signals interruption immediately and reaches Paused after the worker settles.
4. Run preparation again and use `Restart-AcceptanceService Orchestrator` while a scan or hash is active. Expect the interrupted preparation to stop and its endpoint work to settle. Start a fresh preparation and review the current plans. For the partial-pair case, leave one endpoint path temporarily unavailable until that pair times out. Verify that usable plans remain and that cancellation for the failed pair is delivered after reconnection.
5. On separate machines follow the [namespace setup](../../../docs/PROJECT-GUIDE.md#separate-machine-paths-and-staging). Use a local AEGIS destination path and a distinct SMB view of the same volume for FIREBIRD. Remap staging as documented. Interrupt one test run's data share while a separate run with accessible storage proceeds. Check restart recovery, the source and destination path views in the signed dispatch artifacts, and the completed reports. With an authorized shared-workstation GUI account that lacks direct access to private service job files, open a completed pair report and a deep-verification report from Jobs.
6. For the diagnostic CLI, use a reviewed plan for disposable data and a dedicated jobs root. From the repository directory, run the following command and press Ctrl+C while the copy is staging. Inspect the printed run ID with the two commands below. Expect exit code `130`, status `Cancelled`, and final reports with a completion revision. Check that the incomplete copy was never installed as a final file.

   ```powershell
   $cli = Join-Path (Get-Location) 'src\AegisSync.Cli\bin\Debug\net11.0\aegissync.exe'
   & $cli execute --plan $diagnosticPlan --jobs-root $diagnosticJobs
   $LASTEXITCODE
   & $cli status --job $diagnosticRunId --jobs-root $diagnosticJobs
   & $cli report --job $diagnosticRunId --jobs-root $diagnosticJobs
   ```

   Set `$diagnosticPlan` and `$diagnosticJobs` to the isolated plan and jobs paths before executing. Set `$diagnosticRunId` to the printed ID before running the last two commands.
7. Close WPF, then stop only the isolated test consoles. Keep the dated root and role logs with the IDs and checksum evidence.

## Completion log

- 2026-12-12 Preflight reviewed the baseline and active acceptance plan, adopted the fixed role and shared-operator decisions above, and sequenced all review findings. Stage 1 is ready.
- 2026-12-12 Stage 1 complete. `ManagedEndpointRoles`, `SyncPlan` schema 2, the plan JSON adapter and revision, profile validation, preparation/deep verification, and the managed executor now agree on the approved role binding. Existing recovery revalidates the sealed plan and its approval revision. Added tests for a swapped profile, unbound JSON, and a mismatched plan at dispatch. The first sandboxed .NET attempt was blocked by registry access, and the first escalated run exposed two test fixture assumptions that were corrected. The focused `dotnet test AegisSync.slnx -nodeReuse:false --filter 'FullyQualifiedName~PlanGeneratorTests|FullyQualifiedName~ProfileValidatorTests|FullyQualifiedName~RunPreparationDirectorTests|FullyQualifiedName~EndpointDeepVerificationServiceTests|FullyQualifiedName~EndpointCoordinatedStagedExecutorTests|FullyQualifiedName~JsonSyncPlanRoundTripTests|FullyQualifiedName~OrchestratorJobRecoveryServiceTests|FullyQualifiedName~OrchestratorHttpContractTests|FullyQualifiedName~SubmitCommandTests|FullyQualifiedName~ExecuteCommandTests' --verbosity minimal` rerun passed 148 tests. Stage 2 is next.
- 2026-12-12 Stage 2 complete. The Orchestrator resolves endpoint namespace mappings from configuration and binds their revision into plan approval and redispatch. Manifest import opens the operation-specific artifact through the configured spool and validates the endpoint-local root before restoring the reviewed root. Endpoint-work schema 2 signs the source and destination path views used for proofs and finalization. The focused `dotnet test AegisSync.slnx -nodeReuse:false --filter 'FullyQualifiedName~EndpointWork|FullyQualifiedName~EndpointCoordinated|FullyQualifiedName~EndpointManifest|FullyQualifiedName~EndpointExecution|FullyQualifiedName~FileEndpoint|FullyQualifiedName~SyncPlanTests|FullyQualifiedName~JsonSyncPlan|FullyQualifiedName~OrchestratorDeferred|FullyQualifiedName~OrchestratorEngineHttp' --verbosity minimal` passed 221 tests. Verified distinct pathname views in fixtures, including source proof acceptance and rejection of an unreviewed mapping. A live separate-machine SMB deployment remains an acceptance check. Stage 3 is next.
- 2026-12-12 Stage 3 complete. Endpoint hosts take an exclusive, cleanup-protected spool lease before recovery. The worker runner drains outstanding tasks before returning the lease. Combined and Orchestrator host configuration rejects overlapping endpoint spool roots. The focused `dotnet test AegisSync.slnx -nodeReuse:false --filter 'FullyQualifiedName~EndpointHostedServiceOwnershipTests|FullyQualifiedName~EndpointWorkRunnerTests|FullyQualifiedName~EndpointWorkRecovery|FullyQualifiedName~OrchestratorControlDeliveryTests|FullyQualifiedName~SetupDataReset|FullyQualifiedName~OrchestratorHostedServiceStartupTests|FullyQualifiedName~CurrentServiceTopology' --verbosity minimal` passed 20 tests. The competing host fixture verified the second host only runs after the first finishes cancellation cleanup with the real filesystem lease. Stage 4 is next.
- 2026-12-12 Stage 4 complete. Windows capacity probes use the existing directory or share, capacity groups recognize mounted volume identity, and local aliases resolve to the same reservation path. Dispatch persists path and volume commitments inside the Orchestrator write gate and accounts for runs that settled during the capacity probe. The GUI admission path probes outside the gate and checks the durable Clear Setup revision before publishing. Capacity commitments conservatively hold the planned payload allowance until settlement. The focused `dotnet test AegisSync.slnx -nodeReuse:false --filter 'FullyQualifiedName~DestinationSpace|FullyQualifiedName~SystemFileSystemTests|FullyQualifiedName~WindowsVolumeIdentityResolverTests|FullyQualifiedName~OrchestratorPlanSubmissionServiceTests|FullyQualifiedName~OrchestratorHttpContractTests|FullyQualifiedName~OrchestratorDeferredCompletionTests|FullyQualifiedName~SetupDataReset' --verbosity minimal` passed 113 tests after the durable JSON round trip and Windows junction fixture were corrected. The end-to-end remote SMB scenario remains manual acceptance. Stage 5 is next.
- 2026-12-12 Stage 5 complete. The startup owner reconciles interrupted wizard tasks under the worker lease. Pickup timeout records a targeted stop before returning the failed pair, preserving other successful pairs and the outstanding cleanup obligation across restart. The reconnect tests also exposed overlapping claim/result settlement and a Clear Setup revision edge. Claim ownership now lasts through watcher drain, atomic JSON uses an attempt-specific temporary file, and admission detects a reset that was already in progress. The focused `dotnet test AegisSync.slnx -nodeReuse:false --filter 'FullyQualifiedName~WizardTask|FullyQualifiedName~FileEndpointRunPreparation|FullyQualifiedName~OrchestratorControlDelivery|FullyQualifiedName~OrchestratorEngineHttp|FullyQualifiedName~OrchestratorHostedServiceStartup|FullyQualifiedName~RunPreparationDirector' --verbosity minimal` passed 86 tests after those changes. Stage 6 is next.
- 2026-12-12 Stage 6 complete. Deferred attempts use independent bounded slots and healthy work gets another pass while a peer is stalled. Status requests return durable metadata when progress is unavailable and coalesce one bounded, lease-protected journal projection repair per run. Group progress waits for complete counters. The first run exposed that an observation can yield no result yet, which now schedules another pass. The focused deferred, HTTP, progress, and 500,000-action polling tests passed 72 cases using an isolated output directory under .tmp/endpoint-review-stage6. Command: `dotnet test AegisSync.slnx -nodeReuse:false -p:OutDir=<isolated workspace output> --filter 'FullyQualifiedName~DeferredRunObserver|FullyQualifiedName~LargePlanProgressProjection|FullyQualifiedName~OrchestratorDeferredCompletion|FullyQualifiedName~OrchestratorHttpContractTests|FullyQualifiedName~JobExecutionProgress|FullyQualifiedName~RetainedRun' --verbosity minimal`. Stage 7 is next.
### Stage 7 verification

- Done on 2026-12-12. A single reviewed submission commits through the durable admission receipt and stays a single run in the UI. Reuse of the same request ID returns the same accepted run. Named definitions receive a service-assigned identity on creation, and stale runtime-settings writes are rejected.
- `dotnet test AegisSync.slnx -nodeReuse:false --filter 'FullyQualifiedName~OrchestratorHttpContractTests|FullyQualifiedName~OrchestratorEngineHttpContractTests|FullyQualifiedName~NewJobWizardViewModelTests|FullyQualifiedName~JobsListViewModelTests|FullyQualifiedName~SettingsViewModelTests|FullyQualifiedName~ProfileEditorViewModelTests|FullyQualifiedName~SubmitCommandTests|FullyQualifiedName~RunPreparationDirectorTests' --verbosity minimal` passed 237 tests across Application, CLI, Presentation, and Service. Covered a lost single-run reply, a deleted and recreated definition, and two writers saving settings from the same revision. Runtime settings receive a fresh revision at service startup.

### Stage 8 verification

- Completed on 2026-12-12. Diagnostic execution owns a per-run writer and staging path. Ctrl+C publishes cancellation, state, and final reports before returning 130. The next valid diagnostic execute settles abandoned runs under the same writer lease and preserves any pending completion revision.
- Normal and deep-verification Markdown stream through the authorized Orchestrator channel. Standard reports require the published terminal revision in the Markdown header. The job detail also opens each grouped child report. Retrieval failures are visible in WPF.
- `dotnet test AegisSync.slnx -nodeReuse:false --filter 'FullyQualifiedName~ExecuteCommandTests|FullyQualifiedName~LocalSyncExecutor|FullyQualifiedName~PublishedMarkdown|FullyQualifiedName~WizardTask_DeepVerification_WritesReports|FullyQualifiedName~JobDetailsViewModelTests|FullyQualifiedName~ReportsListViewModelTests' --verbosity minimal` passed 60 focused cases. The final solution suite also checks deep-verification and group-child opening from view models whose client cannot open the service artifact path directly. The standard report integration test runs on a real Windows control pipe and checks pending and stale revisions.

### Stage 9 verification and closure

- Completed on 2026-12-12. Endpoint preparation and its progress publisher have a dedicated application service. The spool coordinator retains claims, authorization, safety checks, scheduling, and terminal settlement. The status bar reports spool reachability separately. Architecture, code, UI, and documentation checks traced the affected boundaries. The last review also pinned queued deep verification and preparation readiness to the accepted saved-job identity. Concurrent equal single submissions returned one receipt, and concurrent conflicting requests committed one run.
- `dotnet build AegisSync.slnx -nodeReuse:false --verbosity minimal` succeeded with zero warnings and errors. `dotnet test AegisSync.slnx --no-build -nodeReuse:false --verbosity minimal` passed 1,141 tests and skipped four opt-in fixtures. The isolated three-service preparation smoke test and the 2,000-entry deep-verification test passed when enabled separately, for 1,143 passing tests total. The two interactive desktop smoke tests remain pending.
- The physical H: test, the separate-machine SMB and outage test, and opening newly downloaded reports under a distinct operator Windows account remain post-implementation acceptance. The 500,000-action polling regression passed. The separate Review and report memory benchmark remains in the backlog.
