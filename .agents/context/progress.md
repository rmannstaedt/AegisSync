# AegisSync Progress Context

Updated: 2026-12-22

## Current state

### Project direction

The [roadmap](../../docs/AegisSync-ImplementationPlan.md#project-direction) and
[ADR-031](decisions.md#adr-031---prioritize-deployment-evidence-and-engineering-communication)
record the owner's priorities. Both existing licenses remain in force. Commercial
licensing infrastructure, payment enforcement and online sales integration are suspended.
Phase 16 retains arbitrary endpoints and proceeds from 16E directly to 16H.

The README introduces the field laptop and office PC, then links to the [recovery case study](../../README.md#engineering-case-study).
The [local measurement](../../docs/AegisSync-Performance-Evaluation-Design.md#reproduce-the-rc1-preparation-measurement)
records five passing Release runs of `TwoWayServiceTests.ScanEfficiency_LargerMirrorTiming`
at `f29d0bc6`. Two-PC acceptance, installation improvements, network measurements
and a recorded demonstration remain open. No application or license change was made.

### RC1 publications

The [publication index](../../README.md#user-guides-for-10-rc1) pairs the illustrated
PDFs with their Markdown sources. The 16-page User Manual follows a photo archive
from practice copy to recovery. The 34-page Administrator’s Guide includes a two-PC
setup, role examples and incident procedures.

The eight-page landscape [Product Brochure](../../docs/AegisSync-ProductBrochure.md)
and 20-page [Engineering Case Study](../../docs/AegisSync-EngineeringCaseStudy.md)
follow a field laptop and an office PC exchanging survey readings and a revised
brief. The illustrations show the proposed changes, each computer's role and how
the receiver can confirm an earlier transfer after a restart. The study separates
controlled test evidence from pending installed acceptance. Both publications
remain separate from the installer.

The publication checks covered rendered pages, local links, PDF navigation, 18 PowerShell
examples and three JSON role examples. The Installation Guide’s links now point into
the new editions. Its 11 rendered pages and text are unchanged. No installer was rebuilt.

### Endpoint regression checks

On 20 December, the clean `dev` baseline at `378cc7f2` passed 187 endpoint cases.
Adding only the Praxis test patch reproduced 14 failures in 205 cases. Six involved
two-way pins, four staging-volume lookup, two ordinary Mirror source checks and two
root wait samples. The four additional controls passed. Production changes were
developed against this checkout. No historical correction patch was used.

The endpoint now charges repeatable precommit access failures to the affected row,
protects uncertain renames and rejects an unusable ordinary Mirror source before
receiver dispatch. The active claim preserves a root wait across restart. Preparation
and execution readers clear it on settlement. See the [recovery rules](../../docs/AegisSync-ResumeRecoveryDesign.md).

Independent review of the first proposal identified a lost lock deadline when the first
wait write failed. Tests reproduced the extra root probe with and without process loss,
and premature terminal progress for a group with another root waiting. Admission now
records a conservative probe start. Before any further probe the endpoint must publish
the retained wait or settle on expiry. Preparation waits for all roots to finish.

Follow-up review found a signed Pause could arrive during the first blocked root
probe. The endpoint now records the lock before acknowledging Pause, including when
that write must be retried after restart. A late Resume settles from evidence alone.

On 21 December, three new cases exercised Pause during Mirror source directory pinning.
All three failed against the earlier implementation from proposal `4160efa8` and passed
with the fix. They cover a late Resume on the same worker, after restart, and after
the first wait write failed and the worker restarted. Each case checks that the endpoint
neither reopens the expired root nor authorizes a change.

Staged review found a destination outage could defer the whole claim. The same
interruption also stalled later source rows and the receiver waiting for their proofs.
Pin and volume tests reproduced both directions. Each endpoint now journals the affected
row's retry without charging an attempt. The receiver can use a matching source wait
to reach later proofs. Tests also cover a pending rename, mixed waits, restart during
the outage and recovery without repeating successful work.

Local Release runs passed 229 endpoint tests and 130 focused Infrastructure cases.
Evidence under `artifacts/endpoint-rc1/` includes `baseline`, `praxis-red`,
`journal-red`, `multi-red`, `pause-red`, `mirror-pause-red`, `mirror-pause-all`,
`outage-red`, `outage-proof-red`, `outage-all` and `reader-pause`. The latter two cover recovery, signed cancellation,
deadline expiry, retry counts, progress readers and the Orchestrator's withheld Mirror
dispatch. The solution build passed with zero warnings and errors. The independent
acceptance record is the matching staged gate receipt described in the
[handoff](HANDOFF.md#current-objective). The owner authorized packaging RC1 and committing
locally. Push, live two-PC tests and installed-service checks remain outstanding.

### Earlier remediation and RC1

The [whole-solution remediation plan](../implementation-plans/completed/2026-12-18-whole-solution-remediation.md)
is complete for local engineering acceptance. Stage 1 closed H1 and R2, protecting active writers and settling failed payload locations.
Stage 2 closed H2 by requiring consistent transfer evidence on live and recovery paths.
Stage 3 closed H3 by binding pending reports and baseline publication to the reviewed outcomes.
Stage 4 addressed overlapping writers in `9eb3f3b0`. Verified settlement chronology in `1ba0f9b4`. Commit `7aec1200` closed the remaining H1 and H10 cases for expired recovery and historical copy evidence.
Stage 5 closed M3, M4 and R1. Live waits and published terminal counts survive checkpoint loss.
Stage 6 closed H4, M1 and M2. Endpoints distinguish file locks and blocked transfer records.
Stage 7 closed H6, M8. Parked scans release capacity and transfer retries revisit pending rows.
Stage 8 closed M9, M14. Admission rechecks busy definitions and writes reject unsupported schemas.
Stage 9 closed H5, M13. Editor windows own independent revisions. Every listed pair participates in fresh preparation and Skip applies to the current Review.
Stage 10 closed H7, H8, M6. Desktop ownership, conservative recovery and identity-checked cleanup now protect preparation and Review. A rejected Refresh preserves the visible draft.
Stage 11 closed H9, M10, L1. Definite rejection unlocks editing. An uncertain reply retains the same request and a published report records the actual job outcome. The ownership refusal fix in `ed613c93` applies to single and grouped Review submissions.
Stage 12 closed M5, M7. Sound settings are restored for both observers and incomplete scans return exit code 2.
Stage 13 closed M11, M12, L2. Recovery and dispatch require evidence. Desktop components use narrower control contracts. The unpaired authorization substitute has been removed.
The [completion log](../implementation-plans/completed/2026-12-18-whole-solution-remediation.md#completion-log)
records direct read-only reviews and the per-interruption recovery setting. All 14 stages passed the local checks. Matched two-machine and installed-service acceptance remain pending. Ruben authorized the RC1 acceptance installer build. See [ADR-030](decisions.md#adr-030---keep-one-active-job-and-limit-automatic-recovery).

Engineering acceptance now has a [build analyzer and independent review gate](../standards/automated-review.md).
The architectural starting measurements are separate from the remediation evidence.

Endpoints own lock waits for preparation, transfers and Mirror. A row wait affects its
action and a root wait affects its signed operation. Never access a file for an expired action. A known job journal with
temporarily unavailable metadata continues to protect reservations. See
[ADR-028](decisions.md#adr-028---endpoints-own-file-lock-expiry).

Fast uses metadata only across preparation, direction changes, Refresh and history. The
receiver verifies the staged payload for every copy and overwrite. See
[ADR-027](decisions.md#adr-027---keep-fast-review-independent-of-transfer-verification).

On 17 December the owner refined the comparison and removal rules after the scan plan.
Deep hashes only same-size counterparts. New one-way and two-way removals verify path
and metadata and retain identity and recovery checks. Transfers always require SHA-256.
See [ADR-026](decisions.md#adr-026---approve-file-removals-by-path-and-metadata).

On 17 December, `e532563d` captured the Jobs and Review changes, shared run folders, guides
and regression tests. The standard Release suite passed 1,356 tests with 15 opt-in skips.
The [scan efficiency and progress accuracy plan](../implementation-plans/completed/2026-12-17-scan-efficiency-and-progress-accuracy.md)
is complete. Each affected checksum pass uses one fewer recursive walk. The preparation summary
shows confirmed hash counts and bytes. The standard Release suite passed 1,376 tests with 16 opt-in
skips. The full suite passed 1,392 tests with desktop, performance and extended disk timing enabled.
Attended two-host acceptance remains pending. See the [handoff](HANDOFF.md).

On 16 December the desktop Run buttons took over comparison selection for the whole job.
Both modes now build two-way baselines from selection inventories and verified action results.
The Release build and all 1,359 tests passed, including desktop, performance and extended disk
tests. Two-host acceptance with the updated 0.98 beta installer remains pending.

AegisSync is centered on:

```text
UI -> Orchestrator -> Endpoint firebird + Endpoint aegis
```

The current source version is **1.0 RC1** (`1.0.0-rc.1`).

The [RC1 User Manual](../../docs/AegisSync-UserManual.md) explains when to use AegisSync,
how to match it to your computers and how to prove a first job. The
[RC1 User Reference](../../docs/AegisSync-UserReference.md) covers controls, states, reports
and recovery. Both use [WPF captures](../../docs/screenshots/1.0-rc1) from a disposable practice run.
The [README guide index](../../README.md#user-guides-for-10-rc1) links the printable editions.
The [Installation Guide](../../docs/AegisSync-InstallationGuide.md) covers a two-PC setup.
The [Administrator's Guide](../../docs/AegisSync-AdministratorsGuide.md) explains how to
operate and troubleshoot RC1. The installer with guide edition `1.0-RC1`
ships all four PDFs and their shortcuts for every role. Local placement checks covered
the three presets and a custom selection. Installed Windows services and separate hosts
still need acceptance.

The solution targets .NET 11. The NuGet upgrade restored stable dependencies and passed the
standard automated suite, which now uses xUnit v3 through VSTest. The live endpoint restart
acceptance test remains pending.

The [Review simplification](../implementation-plans/completed/2026-12-14-review-direction-simplification.md)
fixes Refresh retries, applies folder choices across filters, omits proven matches in Review and
attributes ETA samples to the actual copy route. Release verification passed 1,316 standard
tests, four separately enabled smoke tests using isolated services on one machine, and two
opt-in scale tests.
Attended and separate-machine acceptance of these changes remain pending.

Implemented for the current product surface:

- core scan, compare, plan, local execute, report, and diagnostic CLI flows;
- WPF control surface for profiles, folder pairs, preparation tasks, combined plan review, run
  approval, live retained-plan execution state, reports, and setup cleanup;
- console-runnable service host with `orchestrator` and `endpoint` roles;
- endpoint-id-rooted file-based endpoint-work protocol;
- signed trusted-orchestrator endpoint-work requests;
- endpoint-local file stats, enumeration, hashing, source proof, destination verification, and
  finalization;
- endpoint-work progress, activity, item-state, source-proof, completed result, failed result,
  failed payload, and item-result artifacts;
- orchestrator durable job state, recovery, reconciliation, progress aggregation, reports, and
  failed-submission handling;
- destination-space proof before copy-action execution;
- suspicious-plan guards and explicit reviewed approval for suspicious batches;
- fail-closed profile/plan parsing and terminal `Failed` job state;
- Visual Studio launch profiles for Orchestrator plus a local endpoint-pair helper that hosts both
  Endpoint.Firebird and Endpoint.Aegis in one endpoint console.

## Recent implementation progress

- [Phase 15B](../implementation-plans/completed/2026-12-14-phase-15b-code-review-remediation.md) addresses
  all 13 code review findings. It validates replay and cancellation evidence, protects two-way
  root continuity, selection changes and cleanup, preserves failure reasons and streams reports.
  Release passed 1,289 standard tests and six opt-in checks. The owner reported both attended
  desktop smoke tests passed on v0.96 beta. Installed and two-host acceptance remains open.
- Review acceptance found the missing reload control for one-way jobs. Refresh now prepares a
  fresh draft and keeps applicable file and folder choices in the same pair. Folder inclusion
  commands apply only within their selected pair. Release passed 1,292 standard tests and five
  opt-in WPF checks, including a refresh and submission through local services. Build
  `20261214T132207Z-59640011` includes the fix. Installed acceptance is pending.
- The owner confirmed Refresh works. The Review action menu shows three icons with hover labels.
  The saved direction supplies defaults and the selection can use either direction or the
  two-way baseline comparison. Refresh retains applicable overrides and skips. Release passed
  1,298 standard tests and six opt-in WPF checks. Installed acceptance for build
  `20261214T152402Z-05417054` is pending.

- [Phase 15](../implementation-plans/completed/2026-12-14-architecture-and-safety-hardening.md) hardens
  reservation checks, endpoint storage approval, two-way root identity, claim recovery and worker
  capacity. It corrects receiver progress, report provenance and prior-run identity. Run again
  opens fresh Review. Release passed 1,250 standard tests plus five opt-in checks.

- [Phase 14B–D](../implementation-plans/completed/2026-12-14-operational-hardening.md) adds
  fair submission and observation scheduling, health samples and read-only CLI maintenance
  commands. Release passed 1,240 tests with seven skips and both local service smokes passed
  separately. The published console stack passed maintenance and restart checks.

- Phase 14A adds native Windows service hosting, the selectable x64 acceptance installer, and
  service registration under dedicated accounts. Installed-service lifecycle and separate-host
  acceptance remain pending. [Phase 14A plan](../implementation-plans/active/2026-12-14-acceptance-installer.md)
- [Phases 12 and 13](../implementation-plans/completed/2026-12-14-two-way-sync.md) implement **Synchronise**
  with per-side baselines, three-way Review, directional choices, Refresh, and verified settlement.
  The Release build, 1,215 standard tests, and both opt-in isolated service smoke tests passed.
  The two-way store lives under the Orchestrator's Jobs root. Separate-host acceptance remains pending.
- [Phase 11 right-to-left](../implementation-plans/active/2026-12-13-one-way-right-to-left.md) is implemented.
  Both one-way directions now propose removals in Review. Each pair's receiver determines staging,
  capacity, verification, and finalization. The Release build and 1,191 standard tests passed, with six
  opt-in skips. The owner deferred live Phase 11 and remaining Mirror/recovery acceptance.

- The [whole-solution review fixes](../implementation-plans/completed/2026-12-12-whole-solution-review-fixes.md) are complete. The comment audit, focused path and capacity review, and all seven fixes passed the .NET 11 build and 1,150 standard tests. The isolated preparation smoke and verification sample passed. Physical endpoint restart and SMB acceptance remain pending.
- The [endpoint identity, recovery, and operator workflows plan](../implementation-plans/completed/2026-12-12-endpoint-identity-recovery-and-operator-workflows.md) is complete. It binds roles and paths to approval, guards spool ownership and shared capacity, settles interrupted preparation, and keeps progress reads bounded. Single-run retries, saved-job identity, settings conflicts, diagnostic cancellation, and authorized report opening are covered. The .NET 11 build and 1,141 default tests passed, followed by the isolated preparation smoke test and opt-in deep-verification sample. Manual H: and separate-machine SMB acceptance remain pending.

- The four [run coordination and endpoint recovery fixes](../implementation-plans/completed/2026-12-11-run-coordination-and-endpoint-recovery.md)
  are complete. Dispatch reserves paths across runs. Interrupted source staging waits and
  retries. Preparation cancellation settles endpoint work, and control delivery proceeds per
  endpoint. The build, 1,119 default tests, and an isolated preparation smoke test passed.

- The eight architecture review fixes are complete. The [follow-up plan](../implementation-plans/completed/2026-12-11-architecture-review-follow-up.md)
  records group conflict protection, endpoint transition and activity changes, revision-checked job
  editing, durable command replies, bounded UI activity, and the sole Orchestrator batch copy path.
  The .NET 11 build, the 1,110-test integrated run, and the isolated preparation smoke test passed.

- The architecture hardening and adaptive progress plan is complete and archived under
  `.agents/implementation-plans/completed/2026-12-11-architecture-hardening-and-adaptive-progress.md`.
  Integrated verification passed all 1,104 tests, including the opt-in WPF and performance
  fixtures. The owner accepted the shared-workstation verification gate. Physical H: acceptance
  is pending. See the [launch and test instructions](../implementation-plans/completed/2026-12-11-architecture-hardening-and-adaptive-progress.md#final-user-test-instructions).
- The endpoint preparation pipeline plan is complete and archived under
  `.agents/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`.
- Active implementation plan:
  `.agents/implementation-plans/active/2026-06-14-endpoint-autonomous-restore-recovery-plan.md`
  remains active for physical recovery acceptance, including long-running two-pair jobs.
- Endpoint preparation now runs as a folder-pair/root-granular pipeline:
  - endpoints schedule scan/hash work through endpoint-owned volume lanes;
  - metadata enumeration uses a distinct priority lane and does not wait behind content hashing for
    the same endpoint-local volume;
  - heavier content-hash, transfer, and verification work remains bounded through endpoint I/O
    lanes;
  - Fast pairs advance from metadata only;
  - Checksum pairs hash only same-size counterpart files where hash can affect the plan;
  - failed pairs are returned as skipped pair results, omitted from generated review plans, and
    shown before `Run` in the preparation summary / Plan review warning surface.
- Preparation progress separates metadata scanning from content hashing. Metadata-represented bytes
  are shown separately from hashed-content bytes so progress bars do not treat discovered metadata
  as completed content hashing.
- Normal sync execution now submits endpoint-owned action batches instead of micromanaging one file
  at a time. Endpoints report item-level progress/results so the orchestrator and UI can show
  per-file execution state.
- Approved sync execution now dispatches signed source and destination endpoint buckets up front
  after plan approval. Endpoints execute valid signed buckets autonomously and recover claimed work
  after endpoint restart. Destination buckets wait for source proof/payload and do not require the
  orchestrator to be live after source staging completes.
- Completed rows remain completed across restart. Process-down recovery does not count as a row
  failure attempt. Real row processing failures retry twice, for three total attempts, before the
  row is marked failed.
- The Orchestrator follows deferred batches after the initial observation window and after
  startup recovery. It publishes the final Markdown and JSON reports before terminal status,
  including when Review is closed.
- Copied payload proof hashing now distinguishes preparation compare evidence from execution proof:
  source-side proof is produced exactly once for a copied payload, reusing an approved preparation
  checksum when available and hashing while staging otherwise. Destination staged-payload
  verification remains mandatory before finalization.
- `Run with deep verify` now uses the normal run preparation and plan-review flow with every enabled
  folder pair temporarily overridden to checksum compare. The saved job definition is not mutated.
- Prepared runs with reviewable actions now auto-reveal Plan review and keep preflight/plan context
  in a compact expandable preparation summary band.
- Normal sync execution stays on the retained Review plan surface. The planned `Action` column stays
  stable; the `State` column shows review reasons before submission and execution state after
  submission.
- Review plan State cells can show inline progress bars for longer copy/verify operations. Short
  operations remain text-only; rows expand only while a progress bar is visible and shrink back when
  the active operation leaves that progress state.
- Retained and live Review plan views can show a compact overall execution-progress strip near the
  filter controls. The strip uses the orchestrator/Application execution-progress snapshot, including
  checksum-proof copy/verify byte progress, current and rolling one-minute throughput, and cautious
  ETA text.
- Performance history is stored as inspectable per-saved-job sidecars under
  `<ProfilesFolder>\performance\<profileId>.performance.json`. Records are keyed by saved job,
  folder pair, sync direction, source/destination root identity, hash algorithm, and transfer mode
  so different roots and storage backends do not contaminate each other's estimates.
- Historical performance is advisory only. It can seed early ETA text until live speed is measured,
  but live current and rolling one-minute rates outrank history once available.
- Run reports use schema version `7` and may include additive performance summaries with copy/verify
  throughput, overhead measurements, prior-history comparison, and anomaly notes.
- The Jobs page still has a summary/details pane for selected runs and technical diagnostics, but
  Review plan is the primary normal-run inspection surface.
- Orchestrator HTTP job/event polling opportunistically reconciles non-terminal retained jobs from
  durable endpoint item/result evidence and serializes reconciliation per run to avoid duplicate
  synthetic recovery events.
- Orchestrator HTTP event polling treats request cancellation during shutdown/client disconnect as
  a client-closed response instead of surfacing a developer exception.

## Recent documentation progress

- Business rules now record selective checksum preparation, execution proof hashing, and
  endpoint-owned execution batches.
- Design, requirements, architecture, UI behavior, standards, decisions, progress, and handoff
  context were refreshed to match the implementation contract above.
- The performance evaluation design now distinguishes the implemented Review-plan progress/history
  slice from deferred Phase 17 diagnostics and finished-solution user/admin documentation.

## Known future work

[Phase 16](../implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md)
is planned. It covers arbitrary endpoint registration, pair selection and recovery.
The [Community and Professional licenses](../../LICENSE) remain unchanged. The current
build still uses the fixed pair.

- Backlog test for a 500,000-action run. Measure time to open Review and peak WPF memory.
  With WPF closed, measure Orchestrator peak memory and the time from the final verified action
  to publication of both final reports and terminal status.
- quarantine and rename-incoming policies
- live checks of the latest acceptance installer and service lifecycle
- advanced bucket-weighted ETA, richer anomaly dashboarding, and benchmark/performance diagnostic
  commands. Benchmark commands and complete finished-solution user/admin documentation are deferred
  to Phase 17 in `docs/AegisSync-ImplementationPlan.md`;
- possible naming cleanup so the Jobs summary/details pane is not confused with the old separate
  Run details screen.

## Verification expectations

Codex follows [automated acceptance](../standards/automated-review.md) for its own work.
Local checks select affected suites. Ordinary Git and Visual Studio commits stay independent
of verification. Windows CI retains full coverage.

Opt-in WPF smoke tests require:

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = "1"
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```

Recent Stage 8 verification for the performance-progress plan passed:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS = "1"
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```
