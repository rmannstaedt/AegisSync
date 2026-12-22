# AegisSync Handoff

## Current Objective

### 2026-12-22 · Project direction

Start with the [priority table](../../docs/AegisSync-ImplementationPlan.md#project-direction)
and [ADR-031](decisions.md#adr-031---prioritize-deployment-evidence-and-engineering-communication).
Retain both licenses. Commercial infrastructure, endpoint payment enforcement and shop
integration are suspended. Keep pairing, authorization and disk space checks.

The next recommended task is to observe the [RC1 setup](../../docs/AegisSync-InstallationGuide.md)
on two disposable Windows installations. Record manual steps and time to the first verified
copy before redesigning setup. Use the same candidate on both machines. Inspect the four
RC1 PDF shortcuts, role configuration and service restart behavior. This live work and
the video are pending. The [local timing sample](../../docs/AegisSync-Performance-Evaluation-Design.md#reproduce-the-rc1-preparation-measurement)
measures preparation only. See [progress](progress.md#project-direction) for the documentation changes.

The [RC1 publications](progress.md#rc1-publications) postdate the current installer.
Keep the four operational PDF filenames together for offline navigation. The Product
Brochure and Engineering Case Study are separate publications. On this workstation,
the layout sources and the distribution ZIP are in `artifacts/publications`.
Use `spreads.py` there to render the survey example in the eight-page brochure
and 20-page case study. Keep the PDFs in `output/pdf`, the copies in
`docs/publications` and the six-document ZIP in sync.
The case study records local evidence at `f29d0bc6`. Add live results only after
the two-PC exercise is observed and recorded.

If asked to work on arbitrary endpoints, use the [Phase 16 sequence](../implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md#execution-control-and-runner-state).
Start at 16A. Resolve D1–D2 before 16B. Proceed from 16E to 16H, skipping 16F–G.
No Phase 16 code has been implemented.

### 2026-12-21 · Endpoint failures and root waits on dev

The endpoint fixes are in `f29d0bc6`. The corresponding RC1 acceptance kit is
`20261221T001256Z-7031eb32`. Check the build ID and source revision in `build-info.json`
on both PCs. Older kits predate these fixes.

- Use the [recovery design](../../docs/AegisSync-ResumeRecoveryDesign.md) and
  [ADR-028](decisions.md#adr-028---endpoints-own-file-lock-expiry). A precommit pin or
  volume failure belongs to its transfer row. Check the destination intent before any
  attempt can be charged. A lost acknowledgement must reconcile to a single rename.
- For an offline subfolder, inspect the row's `WaitingForStorage` and `retryAfterUtc`.
  Independent files should finish on both endpoints before storage returns. An outage
  alone has no lock notice. A lock already recorded keeps its original deadline.
- Ordinary Mirror requires an accessible source directory before dispatch to the receiver.
  Keep the separate signed two-way missing-root contract.
- Check the signed operation's active claim for the first root lock, and progress for
  the current notice. Release and settlement clear the notice. Polling does not renew
  a lock or interruption deadline. Preserve pending intents on expiry or a blocked stop.
- If the first wait write failed, retry the journal before opening the root. A recovered
  `rootProbeStartedAt` supplies the conservative deadline when `rootWait` was never saved.
  Record a first lock before acknowledging a concurrent signed Pause. Resume cannot
  extend a file lock. The regression covers both transfer volume lookup and Mirror
  source directory pinning. Keep preparation active while any sibling root is outstanding.

The [progress record](progress.md#endpoint-regression-checks) lists the reproduction
and focused runs. To verify the local commit, compare its parent and tree from
`git show -s --format="%P %T" <commit>` with `proposal.json` and `accepted.txt` in the
same Commit run under `artifacts/architecture/runs/`. Follow the
[staged verification instructions](../standards/automated-review.md#local-test-selection)
for further authorized commits.

The next live check needs matched builds and disposable roots on two test PCs.
Exercise a real sharing violation, a disconnected share and a service restart during
the wait. Confirm that the desktop clears the wait and a missing Mirror source leaves
the other PC untouched. Keep this separate from local automated acceptance.

### 2026-12-20 · Local commits and RC1 guides

Ordinary Git and Visual Studio commits run no AegisSync checks. Codex verifies its work
using [the local selection rules](../standards/automated-review.md#local-test-selection).
Keep CI enabled. Leave the commit opt-in unset outside a single verified Git invocation.
The [RC1 guide index](../../README.md#user-guides-for-10-rc1) lists the four illustrated
guides bundled in the updated installer. Installed services and two-machine acceptance remain pending.

### 2026-12-19 · Whole-solution remediation

The [14-stage remediation plan](../implementation-plans/completed/2026-12-18-whole-solution-remediation.md)
is complete on the accepted local revision. Ruben authorized building the RC1 acceptance installer.
The next release checks require matched test machines and disposable roots. Live acceptance is pending. Read [ADR-030](decisions.md#adr-030---keep-one-active-job-and-limit-automatic-recovery),
the [recovery design](../../docs/AegisSync-ResumeRecoveryDesign.md#7-automatic-recovery-after-interruption)
and [automated acceptance](../standards/automated-review.md). Stage 1 was committed locally
as `02cf92f1` with the H1 and R2 fixes. Stage 2 closed H2 in `baba8372`.
Stage 3 closed H3 in `7762b67a`. Stage 4 initially addressed H10 in `73d1f900`. The follow-up in `9eb3f3b0` covers shared receivers and gaps in job history. Settlement timing and publication checks passed in `1ba0f9b4`.
`7aec1200` closed the remaining Stage 1 and 4 cases. Endpoint retries and cancellation observe the recovery deadline. Review verifies the published copy against the original completion evidence or a strict legacy journal replay.
Stage 5 closed M3, M4 and R1 in `df6bb341`. Stage 6 closed H4, M1 and M2 in `74f2c3aa`.
Stage 7 closed H6, M8 in `cbb6846b`.
Stage 8 closed M9, M14 in `4c95753f`.
Stage 9 closed H5, M13 in `0dd6d29b`.
Stage 10 closed H7, H8, M6 in `0686c603`.
Stage 11 closed H9, M10, L1 in `460e40f5`.
`ed613c93` confirms a rejected single or grouped submission when a different desktop owns the Review. A committed receipt still takes precedence.
Stage 12 closed M5, M7 in `f14942c0`.
Stage 13 closed M11, M12, L2 in `574f9872`.
Use the [final operator checks](../implementation-plans/completed/2026-12-18-whole-solution-remediation.md#final-user-test-instructions) for matched two-machine acceptance. Preserve the
endpoint's file-lock limits and use matched builds. No live jobs or installers are involved.

All eight suites, the whole-solution review and the 43 desktop checks are covered by the closing evidence. See the [completion log](../implementation-plans/completed/2026-12-18-whole-solution-remediation.md#completion-log)
for exact evidence. Ruben chose direct inspection of the entire proposed codebase and Git diff.
The read-only Windows MXC probe succeeded with the installed desktop CLI. Snapshot.ps1 supplies
private Git refs and Review.ps1 launches the reviewer from an empty sibling directory. The Stage 1
receipt is in `artifacts/architecture/runs/1f1892eff0b240af8b0a9c6c5a284326`. The plan records
later acceptance receipts, affected tests and release checks. Preserve read-only recovery
of a pending publication. Committed stages passed the pre-commit gate. Nothing was pushed.

### 2026-12-18 · Engineering acceptance

Follow [ADR-029](decisions.md#adr-029---automate-engineering-acceptance) and
[the automated gate](../standards/automated-review.md) before closing code work.
Staged verification also works directly from PowerShell without configuring hooks.
Local changes normally use [focused test selection](../standards/automated-review.md#local-test-selection).

### 2026-12-18 · File access resilience

[ADR-028](decisions.md#adr-028---endpoints-own-file-lock-expiry) records Ruben's
decisions. Endpoints own per-file waits within a signed batch. Independent files can
continue. An expired action must never touch its file again, even if an endpoint
restarts after a long outage. Never add a final probe. A different approved sync may
access the path. Temporary locks appear during preparation and execution. Candidate
local processes are observations only. Scan expiry blocks the affected comparison.

Job record sharing conflicts get two minutes of retries at roughly 50 ms intervals.
Admission probes release the shared gate between attempts. Missing metadata in a known
journal blocks admission. An active reservation prevents overlapping writes or reuse
of capacity already allocated to another run. Report-only work needs no such reservation.

Use matching builds. This change includes the Fast Review and UI work described below.
Installer and installed services are unchanged. The Markdown user manual
includes the lock workflow. Its standalone PDF has not been refreshed for this change.

The [implementation log](../implementation-plans/completed/2026-12-17-file-access-resilience.md)
records verification and manual acceptance steps. Release built cleanly. All 1,418
noninteractive tests passed with performance checks enabled. The 15 opt-in desktop
tests and live two-host acceptance remain pending. The isolated Windows stress probe
passed 150 reservation and 80 deferred completion repetitions with no failures.

### 2026-12-17 · Fast Review and transfer verification

Fast uses only relative path, size and modified time for preparation, Review, Refresh
and history. Direction edits now use the wizard engine and retained inventories without
access to an endpoint worker. Deep remains selective. An approved Fast transfer hashes
the source while staging and checks the closed payload on the destination. Overwrites
check prior metadata and identity at commit without first hashing the old file.
See [ADR-027](decisions.md#adr-027---keep-fast-review-independent-of-transfer-verification).

Use matching builds of the Orchestrator and endpoints. New two-way overwrite work signs
`matchDestinationByMetadata`. Reload pre-upgrade Review sessions with Refresh. Old approvals
keep their original rules for validation and recovery. No installer or service installation
was changed. Attended two-host testing is still pending.

The final Release build had no warnings or errors. All 1,415 tests passed with the
desktop and performance suites enabled. Earlier intermittent reservation and deferred
status failures passed on rerun. See the local audit in
`artifacts/reviews/AegisSync-Fast-Review-2026-12-17.md` for details.

### 2026-12-17 · Selective Deep comparison and approved removals

The owner refined the scan rules after the six-stage plan. Both directions now skip comparison
hashes for missing and differently sized counterparts. Deep hashes same-path, same-size pairs.
Two-way history uses the recorded size and modification time for other files, including after
a Fast baseline. Source staging supplies a missing copy digest and the destination always
verifies the payload. New approvals bind removals to path, size and time. See
[ADR-026](decisions.md#adr-026---approve-file-removals-by-path-and-metadata).

The Fast mirror fixture now takes 1/1 walks and hashes zero files. With a new left file the
two-way fixture takes 1/1 walks in Fast and 2/2 in Deep. The scan plan measurements below
describe the earlier revision. Use matching Orchestrator and endpoint builds for the new signed
removal items. The Release build passed with zero warnings and errors. All 1,403 tests passed
with desktop and performance tests enabled. The installed services and installer have not been
updated. Attended two-host acceptance remains pending.

## Previous milestones

### 2026-12-17 · Scan efficiency and progress accuracy

All six stages of the [scan plan](../implementation-plans/completed/2026-12-17-scan-efficiency-and-progress-accuracy.md)
are complete. A new left file in two-way preparation now takes 2/1 walks in Fast and 2/2 in deep,
down from 3/1 and 3/3. The Fast mirror fixture shows 1 file and 5 bytes hashed with 2 files and
1,005 bytes recorded in the right inventory. SHA-256 transfer verification, safe approved
removal, drift rejection and [root-only settlement](decisions.md#adr-025---derive-the-two-way-baseline-from-review-and-verified-outcomes)
remain covered. The failed-payload matrix passed. The cost measurements did not change production
admission or history lookup.

The Release build passed with zero warnings and errors. Standard verification passed 1,376 tests
with 16 opt-in skips. Full verification passed 1,392 tests with zero skips, including desktop,
performance and the 2 GiB disk sample. See `artifacts/scan-plan/standard` and `artifacts/scan-plan/full`.
The installer predates this work. For a matched desktop and service build, use the
[acceptance walkthrough](../implementation-plans/completed/2026-12-17-scan-efficiency-and-progress-accuracy.md#final-user-test-instructions).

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
when there is no checksum baseline. See the [User Reference](../../docs/AegisSync-UserReference.md#choose-a-comparison).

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
For current instructions use the [RC1 guide index](../../README.md#user-guides-for-10-rc1).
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

The current source version is **1.0 RC1** (`1.0.0-rc.1`). Live two-machine and
installed-service acceptance remain pending.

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
- The 1.0 RC1 installer candidate and illustrated guides are available. Live installation, Windows
  service restart, and removal verification remain pending.
- Restart running app/service processes after code changes before judging UI behavior; several
  issues during testing were stale-binary observations.

## Recommended Next Steps

- For scan acceptance, use the completed plan's
  [Fast, deep and Refresh walkthrough](../implementation-plans/completed/2026-12-17-scan-efficiency-and-progress-accuracy.md#final-user-test-instructions).

### Separate Phase 16 work

- Read [AGENTS.md](../../AGENTS.md), the [project guide](../../docs/PROJECT-GUIDE.md) and
  [Phase 16 references](../implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md#assumptions-and-related-material).
  Review the [remaining decisions](../implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md#open-questions)
  together for the requested scope. When implementation is requested, use `plan-runner`
  starting with 16A, which characterizes the existing fixed pair. Preserve approved endpoint
  identities through restart. Only D1–D2 are active. Skip 16F–G.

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
