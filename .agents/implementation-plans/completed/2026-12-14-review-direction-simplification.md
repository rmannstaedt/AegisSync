# Implementation Plan — Simplify Review choices and action direction

- **Status** Completed. Attended and separate-machine acceptance pending.
- **Created and last updated** 2026-12-14
- **Owner/context** Ruben and Codex, investigation following [Review direction overrides](../completed/2026-12-14-review-direction-overrides.md)
- **Plan file** `.agents/implementation-plans/completed/2026-12-14-review-direction-simplification.md`

## Refactor verdict

**Justified, in small steps.** Start by fixing the lost Skip on a Refresh retry. A saved direction,
the evidence required for Review and the receiving side of a particular write answer three different
questions. A single pair can have writes in both directions. Represent that variation as data.
Use the existing row inheritance for the one question that genuinely depends on the kind of row,
namely what the operator clicked.

This is an investigation and proposed work. No implementation stage has started.

## Goal

Keep the same choices attached to the right pair and item across retries. Make the default easy to
distinguish from the approved effect. Share common comparison and execution rules where callers need
the same guarantee. Keep endpoint proof and baseline handling explicit.

## Non-goals

No new sync modes, menu items, inheritance tree for jobs, universal planner, service registrations,
schema migration, installer changes or restructuring of endpoint work. Keep Verify Only, CLI behavior
and historical artifacts compatible. Do not convert every ordinary run to a full two-way scan.

## Assumptions and references

- Inspected the working tree on `dev` at `3af51f5c` **including** the uncommitted direction changes.
  Recheck Git status, current source, tests, decisions and active acceptance work before execution.
  Line numbers below are investigation anchors. Symbols take precedence after edits.
- [Project guide](../../../docs/PROJECT-GUIDE.md), [business rules](../../../docs/AegisSync-BusinessRules.md)
  BR-ONEWAY-001–005 and BR-COMPARE-001–005, [safety requirements](../../../docs/AegisSync-SafetyRequirements.md)
  SR-FILE-001, [UI behavior](../../../docs/AegisSync-UIBehaviour.md) UI-PLAN-004, and
  [decisions](../../context/decisions.md) ADR-013 and ADR-020–022 govern the recommendations.
- Follow [composition and inheritance](../../standards/coding-standards.md#composition-and-inheritance),
  the [system architecture](../../../docs/AegisSync-SystemArchitecture.md), [recovery design](../../../docs/AegisSync-ResumeRecoveryDesign.md)
  and repository UI, artifact and service standards. Use `refactor-planning` and `architecture-review`
  for diagnosis, `plan-runner` for implementation, then `code-review`, `ui-review` and `documentation-refresh`.

## Current problem and evidence

### High — A skipped Mirror removal returned to Process after a failed pair recovered

In `NewJobWizardViewModel.RefreshReviewAsync` (1465–1472), the first Refresh captures a draft.
`RememberPreparedPairResults` (700–728) keeps successfully prepared pairs editable. A failed
two-way pair blocks Run and preserves the entire earlier draft (1667–1669). A subsequent local Skip
(1528–1532) edits the displayed plan. The next Refresh reuses the earlier draft. Conversely, a first
direction change (1514–1524) replaces the whole draft, including context needed by absent pairs.

Reproduced with the Release `NewJobWizardViewModel`, the test project's fake Orchestrator client
and changing action IDs. Pair A was a left-to-right Mirror, B a two-way pair.

| Step | A, removal of `keep-me.txt` | Run |
| --- | --- | --- |
| Both plans loaded | Process, id-1 | Available |
| Refresh, B returns SkippedFailed / EndpointUnavailable | Process, id-2 | Blocked |
| Click – on A | Ignore, id-2 | Blocked |
| Refresh, B succeeds | **Process, id-3** in both Review and `ToApprovalRequests()` | Available |
| Control with both Refresh calls successful | Ignore, id-3 | Available |

The operator could approve a removal they had skipped. This is a draft correctness bug under
UI-PLAN-004. The probe stopped before submission. No deletion or approval bypass was observed.
Fix the retry state first, independently of any hierarchy changes.

### Medium — Changing one file's direction changes the comparison of a second file

The first arrow on a one-way pair requests both inventories (`RunPreparationDirector.PrepareAsync`,
50–65). Ordinary `ChecksumComparer.ClassifyPair` treats different modification times as a difference
even with identical size and hash. `TwoWayPlanner.Generate` (137) checks `TwoWayInventory.Matches`
using size and hash before it looks for an override.

In memory, two 5-byte files existed on both sides. `times.txt` had equal SHA-256 values and a one-hour
time difference. `reverse.txt` had different hashes. `OneWayPlanGenerator` and `OneWayMirrorPlanner`
proposed two overwrites. With the same inventories and only `reverse.txt` reversed,
`TwoWayPlanner` proposed just the reverse overwrite. Reproduced for both defaults with Keep and Mirror.
These are planner results, separate from a live desktop test.

ADR-013 explains why same-size files with different timestamps are hashed. Equal size and matching
content hashes now define the intended Review result for every sync type. Stage 2 applies this
decision without changing the metadata preconditions that detect changes after Review.

### Medium — A filter changes which descendants a folder Skip affects

Ordinary one-way folder Skip enumerates `FilteredActions` in `WizardStepViewModels.cs` (2220–2235).
A folder resolution in a plan that uses two-way review evidence applies to the whole subtree
through `TwoWayReviewService.MergeChoices` and `TwoWayPlanner.ChoiceFor`. Consequently, with
`draft.flac` visible and `final.flac` filtered out in the same folder, an ordinary folder Skip can
leave `final.flac` included. Stage 3 makes folder operations and Skip independent of filters.

### Medium — Rebuilding the tree retains old file rows

`FileSyncRowViewModel` subscribes to `Action.PropertyChanged` in `SyncPlanReviewViewModel.cs` (283).
`WizardStepViewModels.cs` clears the collection (1955, 2436) and constructs fresh rows (2496–2504)
on rebuild. The step detaches its own handlers. Discarded file rows stay subscribed to a live action.
With one visible file, the number of file-row handlers on that action was 4 on initial load, 24 after
10 filter set/clear cycles and 104 after 50, even after collection. This demonstrates retention and
redundant notifications during Review. No claim about lifetime after closing the job is needed.
Detach rows when removing them and test that notifications stay bounded.

### Medium — Opposite copy routes share performance history

`SyncMode.SourceSide()` falls back to Left for TwoWay. `SyncPlan.SourceRoot` therefore describes
a fixed ordering in that case. `PerformanceHistoryKeyBuilder.TryBuild` (23–36) uses those plan
properties. `PerformanceObservationBuilder.Complete` (36–88) aggregates the run into one sample.
For two synthetic TwoWay plans with opposite copy directions, both keys described
`D:\Left` to `E:\Right`. The initial progress checkpoints correctly identified different receiving roots.
This can mix ETA samples under ADR-020. It provides no evidence of a misdirected transfer.
Use the approved copy route for comparable samples. Keep dispatch and reservation identities stable.

### Low — Repeated decisions and conflicting guidance

- `ReviewRefreshChoices` stores pair identity, skip choices, prior revisions, direction eligibility
  and pending changes in separate maps. `NewJobWizardViewModel` also tracks plan and pair index in
  parallel lists. The mapping is particularly fragile after a partial result or a reorder.
- `SyncPlanDtoMapper` (46) exposes an `AllowsSkip` capability. The draft uses it to infer whether
  a one-way pair is already using two-way evidence. `RunPreparationDirector` parses the pair twice
  and joins two more maps. Make these distinctions explicit once at each boundary.
- Four private `IsRunnableCopyAction` methods check for an approval other than Ignore.
  `PlanExecutionAdmission.IsApprovedWrite` and the space scheduler require Process. Admission
  rejects unsupported approvals. This is potential drift, with no demonstrated admission bypass.
- `README.md` (70), `docs/AegisSync-Design.md` (26–27) and UI-FOLDERPAIR-003 still imply a
  fixed direction for the whole pair. Align these with ADR-021, BR-ONEWAY-004 and UI-PLAN-004.

## Desired end state and design alternatives

| Concern | Smallest useful design | Alternative considered |
| --- | --- | --- |
| Selected row | Give `SyncPlanRowViewModel` one typed target member. Folder headers supply a folder path. Action rows supply the action's actual path and kind, including directory operations. | Repeating type tests in the wizard and step loses the distinction between row appearance and operation. Avoid adding unrelated virtual flags. |
| Direction | Carry default, comparison evidence and resulting write separately. Use the existing `DirectionalReviewDefaults`, `TwoWayReview` and `TwoWayOperations.SourceFor` wherever their contracts fit. | Left-to-right, right-to-left and two-way job subclasses cannot express two receivers in one plan without a second dispatch mechanism. |
| Comparison | Share the path traversal in `FastComparer` and `ChecksumComparer`. Keep the paired-file rules explicit. | A template-method base class could own the loop. A shared function with two small classification rules needs less public API and no extra object lifetime. |
| Verification | Both deep verification services duplicate status classification, summary aggregation and path equality adapters. Share pure calculations if still worthwhile. | Keep CLI streaming and endpoint scan/import lifecycles independent. They have different cancellation, trust and error boundaries. |
| Execution | Keep the existing common executor and distinct ordering, operation IDs and recovery evidence for Mirror and two-way work. | Merging every planner or deriving an endpoint class for each direction would couple independent policies to I/O. |

## Correct ownership and boundary

The nine production projects preserve the expected reference direction. Domain owns value types.
Application depends on Domain. Presentation and Infrastructure depend inward. The WPF, CLI,
Orchestrator and two endpoint executables compose their roles. The two endpoint builds share service
code. Neither needs to decide sync policy. This is a strength worth preserving.

| Operation | Authoritative source and change | Next reader and failure behavior |
| --- | --- | --- |
| Save or reopen a job | Saved definition and stable pair ID under the profile write gate. Review edits only the draft. | Preparation reads current settings. Run again starts fresh. A historical view keeps its original plan. |
| Prepare and Refresh | Presentation owns local choices. The Orchestrator owns new plans, immutable inventories and revisions. | Reconcile by job, pair binding, path and kind. Server validates generation, root identity and effect before reuse. A failed scan supplies no deletion evidence. |
| Approve and admit | `WizardEngineService`, `JobAdmissionService` and `PlanExecutionAdmission` validate the revision, profile, conflicts and included actions. | Submission reserves the required roots and records a durable receipt. Reject stale or incomplete work. Retries honor accepted receipts. |
| Dispatch and recover | `EndpointCoordinatedStagedExecutor` derives approved routes. Endpoints validate signed requests and optional path restrictions, verify closed payloads locally and record outcomes. | Recovery and reconciliation use dispatch proof, operation IDs and durable results. An interruption or failed hash cannot count as finalization. |
| Settle and display | `JobCompletionService` records completion intent. `TwoWayRunVerification` and `FileTwoWayBaselineStore` check and publish verified generations. | Reports read action evidence. Checkpoints and ETA history are projections. Recovery must preserve the prior generation if verification fails. |

**Coverage.** Checked project references, WPF bindings and control client, CLI execute/submit and
verification paths, service registrations, endpoint role configuration, setup scripts, request trust,
preflight, admission, scheduling, space checks, staged writes, cancellation, recovery, failed artifacts,
baseline publication, history and reporting at source level. No layer violation identified on these
paths. No database or new external service is involved. The first override currently prepares all
enabled pairs. Measure fan-out and hash requests before considering a narrower refresh. No measured
network speedup is assumed.

## Behavior-preserving boundary and risks

- Preserve the three-icon menu, accessible names, separate Skip, multi-selection, current filters,
  tree state, stale-popup checks, and unresolved-conflict blocking. Keep job and endpoint identity
  stable if a configured directory disappears. An unavailable volume cannot prove a removal.
- Keep ordinary Fast preparation metadata-only, ordinary Checksum selective, Mirror removal proof,
  and full two-way evidence where required. Apply proven content equality in Review where both
  current hashes are available. Preserve parent retention, explicit destructive approval,
  suspicious-batch checks, verification before finalization and cancellation semantics.
- Highest risk is confusing stored root order with a reviewed write. Never globally flip
  `SyncPlan.SourceSide`. Preserve schema 2/3 JSON, enums including legacy values, IDs, revisions,
  CLI contracts, receipts, logs, report readers, proof routes and restart behavior.
- Stages 1–3 implement the confirmed Review decisions below. Folder operations use the complete
  scope within the selected pair, with the existing eligibility and destructive approval checks.
  Protocol and persisted-format changes require a separate decision.

## Execution control and runner state

Use [plan-runner](../../skills/plan-runner/SKILL.md) when implementation is requested. Recheck
assumptions when starting the run. The two open product questions and Refresh behavior are resolved.
**Implementation complete.** All seven stages passed their implementation checks on 2026-12-14.
The installed two-machine acceptance cases below are pending.

Each stage is an independent change and rollback boundary. Run the checks named in that stage plus
the build below for source changes. Record files, test results, deviations, unresolved risks and the
next stage here. Retain regression fixtures when reverting a production change. Preserve unrelated
work and existing artifacts. Continue automatically after each successful checkpoint where the next
prerequisites hold. Commit only on request.

## Review stop points

Review the resulting approval payload after Stage 1, comparison output after Stage 2, the WPF
interaction after Stage 3, and revision, proof and recovery compatibility after Stages 4–5.
Stop dependent changes on unexplained differences, changed safety guarantees, contract, ownership
or topology changes, or a required unresolved product decision. Independent stages can proceed.

## Implementation stages

### Stage 1 — Preserve the latest choices through a partial retry

**Completed · Regression fix.** First add the failing two-pair example
above to `NewJobWizardViewModelTests`. Assert both the displayed decision and new approval ID.
In `ReviewRefreshChoices` and `NewJobWizardViewModel`, capture current edits for each successful
pair before Refresh or the first direction override. Retain prior choices only for compatible
pairs that failed to produce a plan. Distinguish an empty successful result from a failed result.
Drop obsolete entries after removal or rebinding. Reuse an immutable review reference only through
the existing server checks. Never reuse an earlier action ID for a fresh plan.

Cover repeated failure, cancellation, normal success, adjusted directions, copy versus removal,
reordered pairs and replaced roots. Include a previously failed pair whose own choices must survive.
After Refresh, check that compatible prior choices still apply under an active filter, obsolete
rows disappear, and a newly appearing descendant of a previously edited folder uses the saved
job default. Pass Presentation tests with Run blocked until required pairs recover. If the payload
diverges, isolate the retry fix before reorganizing the lists.

2026-12-14 — `ReviewRefreshChoices` now captures the newest choices from each visible plan and
holds earlier drafts only for absent, compatible pairs. Successful results consume their drafts
even when empty. Rebinding discards old revisions. The two-pair regression failed before the
fix and both retry cases passed afterward, including a reordered pair list and fresh approval ID.
Release solution build passed with zero warnings and errors. The Release Presentation suite
passed all 301 tests. Stage 2 can proceed.

### Stage 2 — Omit files with proven matching content from Review

**Completed · Comparison fix.** Remove the timestamp-only mismatch from
`ChecksumComparer`. Require both checksums for same-size files in Checksum mode and retain the
conflicting-size safety error. Apply the same Review exclusion across left-to-right, right-to-left,
Mirror and two-way plans, including the first override. When Fast preparation already obtains
comparable hashes for both current versions, use them to omit proven matches from Review. Keep
the size-and-timestamp comparison for Fast when hash evidence is unavailable. Leave baseline
classification and post-review drift checks in their existing roles.

Add the two-file example to `ChecksumComparerTests`, one-way plan and Mirror tests, and
`TwoWayBaselineTests`. Include two-way Fast where the selective proof pass finds equal hashes on
same-size files with different timestamps. Assert absence from both Review and the executable plan.
Verify Application, Infrastructure and CLI tests for unequal content, missing or unusable hashes,
unstable observations and contradictory evidence. Keep this change independent from Stage 6.

2026-12-14 — `ChecksumComparer` compares same-size counterparts by content. Fast Review uses
available SHA-256 proof for both files. New review snapshots use version 7 UUIDs in the existing
ID format, while existing version 4 snapshots replay the original Fast comparison for validation.
The Release solution build passed with zero warnings and errors. The Application (504),
Infrastructure (216) and CLI (28) tests passed, with two opt-in scale tests skipped. A follow-up
targeted check passed both saved Keep and Mirror cases. Stage 3 can proceed.

### Stage 3 — Apply folder choices to the full subtree and simplify Review rows

**Completed · Folder scope fix and Presentation cleanup.** In
`WizardStepViewModels.cs` resolve folder commands against all eligible actions within the
selected pair and subtree. Use the existing subtree semantics in the Orchestrator for
directional revisions. A single-file choice targets that file. Keep the approval payload, Run
eligibility and destructive-action checks independent of filters and tree expansion.

Verify text, type, reason and decision filters, collapsed folders, duplicate paths across pairs
and mixed file/folder selection. Assert the submitted effect for hidden and visible descendants
for all three arrow choices and for Skip where available, including ordinary Mirror. Test a file-level exception
after a folder choice and verify that an unrelated folder retains its own choices. Verify that
applying or clearing a filter alone leaves every approval unchanged.

In a separate edit move `ReviewTarget.From` into the existing row family. Preserve the root
`.`, action-backed directories, file exceptions, pair identity and folder precedence. Detach
discarded file rows on reset and rebuild in `SyncPlanReviewViewModel.cs` and
`WizardStepViewModels.cs`. Verify notification counts after 50 filter cycles and collapse,
expand and reload. Keep the stale-click guard and selection restoration. Use
`WizardStepViewModelsTests`, `PlanReviewStateProgressRowTests` and wizard tests for behavior and
accessible commands. Keep the filtering fix independently reversible from the row cleanup.

2026-12-14 — Folder commands use the complete Review plan within their pair and subtree. Review
row types now supply their own targets. Reset and rebuild detach discarded file rows. The
Release solution build passed with zero warnings and errors. The Presentation suite passed
306 tests, including all four filter cases and 50 row rebuilds. The standard WPF suite passed
15 tests with eight opt-in tests skipped. Stage 4 can proceed.

### Stage 4 — Represent the saved pair and the prepared review explicitly

**Completed · Structural change.** Replace parallel plan/index bookkeeping with one ordered collection
using `SyncPlanReviewSource` where practical. Index drafts by stable pair identity. In Application
keep one per-pair preparation value for saved defaults, effective scan settings and requested changes.
Convert at the existing DTO boundary in `RunPreparationDirector` and `SyncPlanDtoMapper`. Derive
eligibility from the pair and review evidence once. Keep the wire distinction between absent
`DirectionChoices`, an empty list retaining directional review and explicit changes.

Test native two-way, promoted Keep and Mirror, ordinary one-way and Verify Only in Presentation,
HTTP contract and service tests. Compare request shapes, selected hash paths, plan round trips,
prior revisions and baseline binding. Roll back each layer separately if compatibility changes.

2026-12-14 — The wizard stores `SyncPlanReviewSource` entries and captures Refresh drafts by
saved pair ID. `RunPreparationDirector` parses each pair once, binding scan settings, saved
defaults, prior revision and explicit changes in one preparation value. DTO fields and the
empty versus absent direction-list semantics are preserved. Release solution build passed with
zero warnings and errors. The full standard suite passed 1,312 tests with ten opt-in skips,
including all 149 Service tests. Stage 5 can proceed.

### Stage 5 — Share approved-copy checks and correct ETA attribution

**Completed · Application policy and estimation fix.** Characterize Process, Ignore,
legacy approvals, unresolved rows and non-copy actions before consolidating the four predicates
in the executor, submission service, progress calculator and performance observation builder.
Use `PlanExecutionAdmission` for approved writes and `TwoWayOperations.SourceFor` for actual
direction. Keep validation of malformed input separate from filtering already admitted actions.
Check capacity, dispatch, recovery, reconciliation and progress for identical approved sets.

Separately test `PerformanceHistoryKeyBuilder`, `PerformanceObservationBuilder`, admission and
`FileSystemJobStore` for left-only, right-only, mixed and skipped copies. Make key and description
agree for a single route. Avoid seeding a directional estimate from pooled mixed runs or ambiguous
older keys. Prefer no historical seed where attribution is impossible. Preserve live progress,
old readers and evidence. Verify estimate lookup after reopening a job, operation IDs, receipts
and recovery in Application, Infrastructure and Service tests. Roll back ETA changes independently.

2026-12-14 — Admission, dispatch, recovery, capacity, progress and performance now share
the approved-copy predicate. ETA history keys follow the approved single copy route.
Mixed directions still produce report timing totals. Mixed and old undirected history cannot
seed ETA. A staged admission retry compares its approved child data independently of the
diagnostic history key. The Release build passed with zero warnings and errors. The full
standard suite passed 1,315 tests with ten opt-in skips, including an HTTP test of matching and
opposite routes, reopening a checkpoint, and a legacy history record. Stage 6 can proceed.

### Stage 6 — Consolidate only identical comparison and reporting work

**Completed · Independent cleanup.** Share conflict handling, dictionary traversal, missing entries
and unstable-file handling behind the existing Fast and Checksum entry points. Preserve ordering,
error messages, scan-error checks and public signatures. Keep two-way inventory validation and
baseline classification separate. Run comparer, planner, CLI and serialization tests.

Optional separate change after parity tests in `DeepVerificationServiceTests` and
`EndpointDeepVerificationServiceTests` — share pure entry classification and summary totals.
Check algorithm names, side-specific metadata, errors and cancellation. Remove redundant
`StringComparerAdapter` wrappers only after confirming equivalent `RelativeFilePath` equality.
Leave discovery, hashing and endpoint import in their current owners. Drop this optional work
if it requires a new service hierarchy or changes report output.

2026-12-14 — Fast and Checksum now share manifest traversal and unstable-file handling.
`DeepVerificationReportBuilder` uses the same pure report calculations for local and endpoint
verification. Their discovery and hashing workflows remain in their respective services.
Verification covers case-insensitive paths, per-side hashes and algorithm labels, summary totals
and errors. Release build and the full standard suite passed.

### Stage 7 — Review, document and verify

**Completed · Review and documentation.** Run the checks below. Use `code-review` for retries,
approvals and old artifacts, `ui-review` for selection and row lifetime, and `architecture-review`
for Application ownership and service boundaries. Use `documentation-refresh` for confirmed changes.
Reconcile the final instructions, record remaining acceptance separately, and move this plan and
its solution entry together only when complete. Reopen any stage whose evidence fails review.

2026-12-14 — Reviewed the changed paths from draft capture through approval, revision replay,
dispatch and report. The verification covered an older Review artifact and checkpoint, the
approved action set, and retry after partial preparation. Checked project references and
configuration for layer and topology drift. Reviewed row lifetime, selection scope and current
WPF bindings. Aligned the project guide, UI and comparison rules, CLI reference, ETA guidance,
and agent context with the verified behavior.

- `dotnet build AegisSync.slnx -c Release --no-restore -m:1 -nodeReuse:false -v:q` passed
  with zero warnings and errors.
- `dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false`
  passed 1,316 tests with ten opt-in skips.
- With `AEGISSYNC_RUN_UI_TESTS=1`, the Release WPF test project filtered to
  `FullyQualifiedName~RunPreparationViewModelSmokeTests` passed all four cases against isolated
  local service processes. One case verifies a filtered-out descendant and a newly discovered
  file against actual endpoint output after Refresh.
- With `AEGISSYNC_RUN_PERF_TESTS=1`, both Infrastructure scale checks passed. The cases
  verify matching files in a 2,000-file sample and streamed report evidence at up to 500,000 rows.
  Four window automation tests remain unrun. Installed-service behavior on separate machines
  remains pending.

## Overall verification strategy

From the repository root with .NET 11, build and run the relevant test projects after each
implementation stage. Run the entire suite before closure.

```powershell
dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false
dotnet test tests/AegisSync.Presentation.Tests/AegisSync.Presentation.Tests.csproj -c Release --no-build -nodeReuse:false --filter "FullyQualifiedName~NewJobWizardViewModelTests|FullyQualifiedName~WizardStepViewModelsTests"
dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false
git diff --check
```

Check warnings and test counts. Use isolated fixtures for actual services and the existing WPF
smoke scenario `ReviewOverridesOneWayDefaultAndKeepsChoicesThroughRefresh`. Add retry coverage
because the existing scenario exercises success. Verify JSON snapshots and restart against old
fixtures. Run opt-in desktop and scale checks separately when their environments are available.

## Final user test instructions

For acceptance, use matching builds from the updated source on the desktop, Orchestrator,
FIREBIRD and AEGIS. Use only disposable test data. Save build and run IDs and screenshots of
Review. The existing v0.96 beta installer predates these fixes. Keep these cases with
[installer acceptance](../active/2026-12-14-acceptance-installer.md).

1. Create a saved job with a left-to-right Mirror pair A and a two-way pair B on separate test
   roots. Put `keep-me.txt` only on A's right. Prepare the job and check the proposed removal.
   In the controlled test environment make only B's test storage unavailable. Keep both services
   reachable. Refresh. Check the warning and blocked Run. Skip A's file with **–**. Restore B
   and Refresh. The same file must remain skipped. If it returns to Process, close without running.
2. On a Checksum Keep pair place identical copies of `times.txt` with different modification times
   and different contents in `reverse.txt` on each side. Check that `times.txt` is absent from
   Review before and after changing the direction of `reverse.txt`, and after Refresh. Repeat with
   Mirror, the opposite default and a saved two-way pair.
3. Use a left-to-right Keep pair with `Album/draft.flac` and `Album/final.flac` only on the left.
   Filter for `draft`, and click **–** on `Album`. Clear the filter and check that both files
   are skipped. Prepare a fresh Review with different contents on each side for both files.
   Filter for `draft` again, select **←** on the folder, and clear the filter. Check that both
   files are set to copy to the left. Confirm that changing the filter alone leaves those
   decisions in place.
4. Skip one child of the reversed folder and add a third file on the left in that folder on disk.
   Refresh. Check the two previous choices and verify that the new file follows the saved Keep
   default. On a separate two-way conflict, check **↔** and resolve the remaining conflicts.
5. Approve only intended operations. Check receiver contents and hashes, the retained file and
   parent, skipped entries and actual directions in the report. Record any unexpected history
   labels. Save reports before retiring only the disposable job and test data.

Separate-machine and attended acceptance of this future work remains pending. Exercise service
restart and recovery under the existing acceptance plans. A simulated response is sufficient to
reproduce the draft bug when a real outage prevents all pairs from preparing.

## Follow-on reviews and documentation impact

Stage 7 covers the follow-on reviews. Align README, Design, UI behavior and the project guide with
the distinction between default and reviewed effect. Check FR-010, BR-COMPARE-005, the CLI reference
and ETA guidance against the implemented decisions. Update decisions, progress and handoff only
for actual changes. No change to deployment or engineering standards is proposed.

## Confirmed decisions

- **Identical files.** When both current files have equal byte sizes and matching content hashes,
  omit them from Review for every sync type, regardless of modification times.
- **Filter scope.** Filters control display. A folder direction or folder Skip applies throughout
  that folder, including nested files and files hidden by the current filter. An individual file
  selection targets that file.
- **Refresh.** Carry forward compatible choices for previously reviewed items. Apply the saved
  job default to newly discovered differences, including new descendants of an edited folder.

## Completion log

- 2026-12-14 — Investigated the uncommitted direction changes. Release build passed with zero
  warnings and errors. The standard suite passed 1,298 tests across seven projects, with eight
  opt-in desktop tests and two scale tests skipped. Ran in-memory probes of draft retry and its
  control, planner comparisons, row subscriptions and performance history keys. No live job was
  submitted by these probes. Installed services, real network outages and separate hosts were
  outside this investigation. Created this active plan. Implementation remains pending.
- 2026-12-14 — Ruben confirmed the rules for identical files, folder operations with active
  filters, and Refresh. Updated Stages 1–3 and their acceptance cases.
- 2026-12-14 — Implemented and verified all seven stages. Archived the completed plan and recorded
  pending release acceptance.
- 2026-12-14 — Final retry review caught a folder direction request that was replayed after its
  preparation failed. New requests are now scoped to that preparation attempt. Refresh keeps
  the last successfully reviewed choices and gives a new difference the saved default. Reproduced
  the failure with a targeted test and reran the Release build, standard suite, and four
  local service smoke cases successfully.
