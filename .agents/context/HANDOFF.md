# AegisSync Handoff

## Current Objective

### 2026-12-17 · Scan efficiency and progress accuracy

**Resume at [Stage 1 of the active plan](../implementation-plans/active/2026-12-17-scan-efficiency-and-progress-accuracy.md#stage-1--reproduce-the-costs-and-accounting-error)** when implementation is requested.
Planning is complete. No scan or progress changes have been made. The baseline is `e532563d`
on `dev`, including the shared run folders, per-pair activity, hover controls, layout reset,
updated guides and associated tests.

- Recreate the disposable fixtures in `OrchestratorHttpHostFixture`. A two-way pair with one
  new left file previously took 3 left and 1 right walks in Fast, 3 on each side in deep.
  A Fast mirror hashed one 5-byte extra but reported two files and 1,005 bytes.
- Trace `ScanService`, `EndpointPreparationWork`, `FileEndpointRunPreparationWorker` and
  `RunPreparationDirector`. Keep full manifest totals distinct from successful hash totals.
  Remove only the progress estimate walk. Preserve drift checks, reviewed removals, SHA-256
  transfer verification and [root-only settlement](decisions.md#adr-025---derive-the-two-way-baseline-from-review-and-verified-outcomes).
- The plan also covers a failed-payload test gap and measurement of admission and history costs.
  No design decision blocks Stage 1. The installer predates `e532563d`. No package was built here.

**Baseline verification on 17 December** · From the repository root, the following build had
zero warnings and errors. The standard run passed 1,356 tests, failed none and skipped 13 desktop
and 2 performance cases. Extended disk timing was off. The earlier full run is recorded below.
The new traversal tests, installation and two-host acceptance remain pending.

```powershell
dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false -p:UseSharedCompilation=false --verbosity quiet
dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false --logger 'trx;LogFilePrefix=baseline' --results-directory artifacts/scan-plan/baseline
```

## Previous milestones

### 2026-12-16 · Run history and report folders

Jobs shows one row per launch and one recent file activity table with a Pair column.
More opens the selected run's folder and offers the individual pair reports. New multi-pair
runs keep their complete Orchestrator job folders under the committed group directory.
See [Submit admission](../../docs/AegisSync-SystemArchitecture.md#submit-admission).

The development setup was cleared at the owner's request. Create fresh named jobs for testing.
The Release build passed and all 1,371 tests passed, including desktop, disk and performance tests.
Results are in `artifacts/run-root/full/`. The existing installer predates these changes.

### 2026-12-16 · Two-way completion without a second tree scan

Fast and deep runs preserve the initial selection time and apply verified results to the Review
inventories. The final probes check only the roots. Unrelated edits remain for the next comparison.
[Recovery](../../docs/AegisSync-ResumeRecoveryDesign.md#two-way-settlement-and-recovery) reuses the
staged generation. The updated User Manual explains the timing on page 8.

The Release build passed with zero warnings and errors. All 1,359 tests passed with no skips.
Results are under `artifacts/job-comparison/baseline-full/`. Use a clean 0.98 beta installer built from
the revision containing both the Run button and baseline changes. Installed-service and two-host acceptance remain pending.

### 2026-12-16 · Comparison for named desktop jobs

The Jobs pane and job editor no longer offer a Compare column. Run uses Fast, and Run with deep
verify uses Checksum for the whole run, including Refresh. Transfer checks and reviewed removal
checks remain mandatory. A deep two-way comparison after Fast asks for a decision on differences
when there is no checksum baseline. See the [User Manual](../../docs/AegisSync-UserManual.md#choose-a-comparison).

The Release build passed with zero warnings and errors. All 1,353 tests passed with no skips,
including the new two-way case and WPF tests. Results are in `artifacts/job-comparison/release-2/`.
The installer built for the mirror recovery fix predates these changes and the updated guides.

### 2026-12-16 · Mirror recovery before installation

The intermittent right-to-left failure led to a reproducible race in both directions. The receiving
endpoint completed reviewed removals while the Orchestrator recorded a failure and omitted the
restoration path. [Mirror recovery](../../docs/AegisSync-ResumeRecoveryDesign.md#mirror-removal-recovery)
now distinguishes signed, published work from new dispatch. Windows resolves a confirmed missing
directory through its surviving physical ancestor. Use a clean 0.98 beta build containing this fix
for acceptance on both hosts. Earlier kits predate the fix.

The Release build passed with zero warnings and errors. All 1,351 tests passed with no skips,
including WPF, performance and extended disk timing. All 72 additional eight-worker mirror cases
matched the endpoint evidence, recovery paths and destination contents. Local results are under
`artifacts/mirror-fix/`. Installed-service and two-host acceptance remain pending.

### 2026-12-15 · 0.98 beta acceptance kit and licensing

The owner resumed [installer work](../implementation-plans/active/2026-12-14-acceptance-installer.md).
Use a complete 0.98 beta kit built from the committed revision for both hosts. Check the
setup SHA-256 sidecar, matching build IDs and `includesWorkingTreeChanges: false` in
`build-info.json`. The interrupted build `20261215T204030Z-aaabe598` is unusable.
Keep the [Phase 16 plan](../implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md)
separate from installer acceptance.

The root [LICENSE](../../LICENSE) contains the adopted Community and Professional 1.0 terms.
See [ADR-024](decisions.md#adr-024---planned-endpoint-selection-and-commercial-capacity).
Professional includes three endpoints plus paid additions. Count mixed use once and exempt
Community-only use. Payhip clarification or a different shop affects sales only.
The running design still binds FIREBIRD and AEGIS. No Phase 16 code has been implemented.
The owner confirmed the new terms for the 0.98 beta distribution and its three guides.
See the [guide index](../../README.md#guides-for-098-beta) for the Markdown sources and PDFs.
Update both formats together. The guides describe the fixed pair and current acceptance kit.
Phase 17 still covers diagnostics and revisions for the finished solution.

The illustrated edition has 34 pages and [14 WPF captures](../../docs/screenshots/0.98-beta).
The sample copy used isolated console roles and disposable local storage on H:.
The sample source and destination SHA-256 digests matched. The removal and reverse copy
screens show Review choices only. Service configuration checks accepted all three examples
with a temporary test key and rejected their placeholders. All three PDFs install under
`docs` with shortcuts in the AegisSync Acceptance group for every component selection.
The [verification procedure](../../docs/AegisSync-AcceptanceInstallation.md#install-the-components)
checks each PDF against its recorded hash. Installed-service and two-host acceptance remain pending.

**Verification** · `dotnet build AegisSync.slnx -c Release --artifacts-path artifacts/license-verification -m:1 -nodeReuse:false -p:UseSharedCompilation=false --verbosity quiet`
passed with zero warnings and errors. The isolated Release WPF test run filtered to
`FullyQualifiedName~AboutWindowTests` passed (1/1). Checked the Domain NuGet package,
16 build copies of LICENSE, document links, solution entries and `git diff --check`.
The subsequent installer verification passed 1,334 standard tests on rerun after one
right-to-left mirror failure. All six related cases passed separately. The isolated WPF
check passed seven opt-in cases and the About test. See the Phase 14A log for scope.

### Prior acceptance history

[Phase 15B implementation](../implementation-plans/completed/2026-12-14-phase-15b-code-review-remediation.md) is complete.
The earlier Phase 15B acceptance uses v0.96 beta Windows x64 build `20261214T152402Z-05417054` on both machines.
It contains Review Refresh and per-item direction overrides after `3af51f5c`. Verify the setup against its
SHA-256 sidecar. Follow the [acceptance checklist](../implementation-plans/completed/2026-12-14-phase-15b-code-review-remediation.md#final-user-test-instructions) with this build ID.
The owner reported both attended desktop smoke tests passed on v0.96 beta. Installed service
lifecycle, actual SMB accounts, restart and sustained throughput on FIREBIRD and AEGIS still
require acceptance. Preserve evidence and drain jobs before replacing roles.
The owner confirmed Refresh works. The Review menu now shows three direction icons with hover
labels. The saved job direction supplies the default. Operators can override it for selected
files and folders. Verify the menu and mixed-direction execution in the
[direction override walkthrough](../implementation-plans/completed/2026-12-14-review-direction-overrides.md#final-user-test-instructions).
The current source also includes the [Review simplification](../implementation-plans/completed/2026-12-14-review-direction-simplification.md).
The checks cover the partial Refresh retry, proven content matches and a filtered folder override
through real local service processes. Use matching builds from the updated source for the new
[acceptance cases](../implementation-plans/completed/2026-12-14-review-direction-simplification.md#final-user-test-instructions).
The acceptance kit listed above predates these fixes.
When a running job loses its dispatch proof, new reservations may be blocked even for unrelated
work. Preserve the job and endpoint spools until the original evidence is available. See the
[recovery design](../../docs/AegisSync-ResumeRecoveryDesign.md#5-orchestrator-recovery).

[Operator guide](../../docs/AegisSync-Operations.md) ·
[14B–D verification](../implementation-plans/completed/2026-12-14-operational-hardening.md)

Phase 11 right-to-left implementation is complete. Its original Keep and Mirror choices have
since been replaced in the desktop by explicit mirror direction labels and per-run decisions
in Review. The Jobs pane and job editor open Sync choices on hover, click, or keyboard activation.
Review uses the same Mirror left to right, Mirror right to left, and Synchronise labels.
At the time, Keep and Mirror, direction-aware staging and
control, Review, and local CLI execution passed the Release build and the 1,191-test standard
suite with six opt-in skips. The owner deferred live acceptance. Use the
[Phase 11 checklist](../implementation-plans/active/2026-12-13-one-way-right-to-left.md#final-user-test-instructions).

Phases 12 and 13 implement verified baseline capture, three-way Review, and signed two-way execution.
Review can approve removal or recreation of a configured root while the saved pair remains in the job.
Live acceptance on FIREBIRD and AEGIS remains pending. Use the 0.98 beta installer candidate for the
separate-machine checks. [Two-way acceptance instructions](../implementation-plans/completed/2026-12-14-two-way-sync.md#final-user-test-instructions)

The architecture hardening and adaptive progress plan is complete and archived at
`.agents/implementation-plans/completed/2026-12-11-architecture-hardening-and-adaptive-progress.md`.
Integrated verification passed, and the owner accepted the shared-workstation verification gate.
The owner confirmed that historical job-data compatibility is unnecessary. The physical run
uses the [H: launch and recovery checklist](../implementation-plans/completed/2026-12-11-architecture-hardening-and-adaptive-progress.md#final-user-test-instructions).

The endpoint preparation pipeline plan is complete and archived:

`.agents/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`

The endpoint-autonomous restore/recovery plan is active:

`.agents/implementation-plans/active/2026-06-14-endpoint-autonomous-restore-recovery-plan.md`

Live endpoint restart acceptance is pending. The .NET 11 and NuGet upgrade is complete and the
standard automated suite passed. See the completed upgrade plan for verification:

`.agents/implementation-plans/completed/2026-12-10-dotnet-11-and-nuget-upgrade.md`

The current application version is **0.98 beta** (`0.98.0-beta` package metadata).

## Architecture State

- UI controls and observes through the Orchestrator's Windows local control pipe.
- Orchestrator owns policy, safety gates, durable jobs, endpoint routing, preparation
  coordination, recovery, reconciliation, progress aggregation, setup cleanup, and reports.
- Endpoint services own endpoint-local filesystem work and write endpoint-work progress/result
  artifacts.
- Endpoint-work requests are signed by the trusted orchestrator and validated by endpoint id before
  local I/O.
- Optional restricted-path policy remains endpoint-local and fail-closed.
- Destination finalization requires destination-local checksum verification and destination
  precondition recheck.
- Run preparation is folder-pair/root granular. Endpoints schedule scan/hash work through
  endpoint-owned volume lanes. Metadata enumeration uses a distinct priority lane and does not wait
  behind content hashing for the same endpoint-local volume.
- Fast preparation is metadata-only.
- Checksum preparation and `Run with deep verify` hash same-size counterpart files where hash can
  affect the plan. Missing counterparts and size-different counterparts are known mismatches and
  skip preparation hashing.
- Approved sync execution is submitted as endpoint-owned action batches, normally by folder pair.
  Endpoints own local ordering/resource scheduling; the orchestrator observes progress and
  reconciles terminal evidence.
- Copied payloads require source-side proof and destination-local staged-payload verification.
  Source-side proof is produced exactly once: execution reuses an approved preparation checksum
  when available, otherwise the source endpoint hashes while staging.
- Normal sync execution stays on the retained Review plan surface. The planned `Action` column
  remains stable; the `State` column shows plan reasons before submission and execution state after
  submission.

## Recent Completed Work

- Public service roles are `orchestrator` and `endpoint`.
- WPF uses `--orchestrator-url`.
- Orchestrator service configuration uses endpoint root maps.
- Endpoint role runs endpoint-work processing and recovery only.
- Setup cleanup and reports describe endpoint-work artifacts.
- The Configuration gear starts the status bar. `About AegisSync` is the last gear-menu item.
- Endpoint preparation pipeline stages 1-6 were implemented and archived.
- Preparation progress distinguishes metadata scanning from content hashing and warns about skipped
  failed folder pairs before Plan review.
- `Run with deep verify` now prepares a normal reviewed plan with checksum compare temporarily
  applied to every enabled folder pair.
- Endpoint-coordinated execution now uses endpoint-owned batches and item-level progress/result
  reporting.
- The retained Review plan is the primary normal-run inspection surface, with stable planned
  actions and live/retained execution state.
- Review plan State cells can show progress bars for long copy/verify operations and shrink back
  when the active progress state ends.
- Orchestrator event polling cancellation during UI shutdown/client disconnect no longer surfaces
  as a developer exception.

## Important Files

- `AGENTS.md`
- `README.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-BusinessRules.md`
- `docs/AegisSync-UIBehaviour.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/ui-mechanics.md`
- `.agents/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`
- `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
- `src/AegisSync.Application/Services/EndpointWorkService.cs`
- `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
- `src/AegisSync.Infrastructure/Endpoint/FileEndpointExecutionWorkClient.cs`
- `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
- `src/AegisSync.Presentation/ViewModels/JobsViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- `src/AegisSync.Presentation.Wpf/Views/JobsView.xaml`
- `src/AegisSync.Presentation.Wpf/Views/NewJobView.xaml`
- `src/AegisSync.Service/Http/OrchestratorHttpEndpoints.cs`
- `tests/AegisSync.Application.Tests/Services/EndpointCoordinatedStagedExecutorTests.cs`
- `tests/AegisSync.Infrastructure.Tests/Endpoint/FileEndpointExecutionWorkClientTests.cs`
- `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
- `tests/AegisSync.Presentation.Wpf.Tests/PlanReviewStateProgressRowTests.cs`
- `tests/AegisSync.Service.Tests/OrchestratorHttpCancellationTests.cs`

## Verification Already Performed

For Phases 12 and 13, the .NET 11 Release build passed with zero warnings and errors. The standard
suite passed 1,215 tests with seven opt-in skips. Both isolated service smoke tests passed when
enabled separately, including two-way copying and baseline publication from separate local processes.

For the earlier architecture hardening plan, the full solution passed 1,104 tests
with the desktop, deep-verification performance, and disposable 2 GiB checks enabled. The
explicit CLI run passed 10 tests. The locked 500,000-row fixture served compact progress with the
estimator both enabled and disabled. The documented three-service commands passed local startup
and health checks with disposable roots.

Recent verification before this documentation-only handoff included:

- Application test project passing.
- Infrastructure test project passing with the known skipped test.
- Opt-in WPF tests passing.
- Focused service cancellation test passing.
- Service tests passing when excluding known output-location characterization failures.
- Solution build passing with a temporary output directory.

Documentation-only refresh after those source changes used consistency searches and `git diff --check`;
no build was required for the documentation edits themselves.

## Known Risks / Gaps

- The Jobs page still contains a summary/details pane for selected runs. The old separate Run
  details inspection path should not be reintroduced as the primary workflow; Review plan is the
  normal-run inspection surface.
- Full service tests using a temporary output directory can fail characterization tests that expect
  repository-relative files next to normal build output. Treat this as a test-harness/output-location
  caveat unless reproduced in normal output.
- Quarantine and rename action phases remain future work. Mirror is implemented and target-storage
  acceptance remains pending.
- Two-way sync requires matching Orchestrator and endpoint builds. Actual separate-host storage,
  Recycle Bin behavior under the endpoint account, and process restart acceptance remain pending.
- The 0.98 beta installer candidate and illustrated guides are available. Live installation, Windows
  service restart, and removal verification remain pending.
- Restart running app/service processes after code changes before judging UI behavior; several
  issues during testing were stale-binary observations.

## Recommended Next Steps

- First read [AGENTS.md](../../AGENTS.md), the [project guide](../../docs/PROJECT-GUIDE.md)
  and the [scan plan and its reference list](../implementation-plans/active/2026-12-17-scan-efficiency-and-progress-accuracy.md).
  Use `plan-runner` for the requested stages. Start with the two-way and mirror controls
  before editing production code. Keep only the regression tests and findings in this repository.

### Separate Phase 16 work

- Read [AGENTS.md](../../AGENTS.md), the [project guide](../../docs/PROJECT-GUIDE.md) and
  [Phase 16 references](../implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md#assumptions-and-related-material).
  Review the [remaining decisions](../implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md#open-questions)
  together for the requested scope. When implementation is requested, use `plan-runner`
  starting with 16A, which characterizes the existing fixed pair. Preserve approved endpoint
  identities through restart and keep commercial capacity separate from endpoint authorization.

### Installer acceptance

- Verify the Windows installation set for the desktop app, Orchestrator, and endpoint roles on a
  disposable Windows installation.
  [Phase 14A installation plan](../implementation-plans/active/2026-12-14-acceptance-installer.md)
- Use the kit for phase-specific endpoint restart, target-storage mirror, and separate-machine SMB acceptance.
  Record run IDs, final reports, hashes, and the receiver's disposal outcome where applicable.

## Pitfalls

- Do not reintroduce compatibility aliases or transitional artifact assumptions.
- Do not make WPF perform endpoint-local filesystem work.
- Do not let endpoints decide sync policy.
- Do not mark endpoint success without durable endpoint item/proof/result evidence.
- Do not call metadata enumeration `Read` in user-facing Step 1 wording.
- Do not rehash copied source files during execution when an approved preparation checksum already
  exists for the copied source payload.
