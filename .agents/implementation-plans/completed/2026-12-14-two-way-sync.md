# Phases 12 and 13 — Two-way sync

- **Status** Phases 12 and 13 are implemented and verified locally. Live two-host acceptance is pending.
- **Created and updated** 2026-12-14.
- **Owner** Franz Ruben Mannstaedt sets product policy. Codex prepares the design and verification.

## Goal and boundaries

Phase 12 captures both sides of each two-way folder pair at its first comparison and records the
state needed to identify each side's changes since the last successful synchronization. Phase 13
compares current inventories against the saved baseline and produces one plan for Review. FIREBIRD
owns the left paths and AEGIS owns the right paths. A two-way run can carry changes in both directions.

The profile editor already offered **Synchronise** before preparation and admission supported it.
Phase 13 binds direction and proof to each applicable action and operation. It reuses staging,
verification, reporting, and endpoint recovery while preserving one-way source protection, Keep
and Mirror, Verify Only, and the job control contracts. Two-way sync covers file contents and folder structure.

Project references include the [product roadmap](../../../docs/AegisSync-ImplementationPlan.md),
[two-way business rules](../../../docs/AegisSync-BusinessRules.md#two-way-sync-rules),
[requirements](../../../docs/AegisSync-Requirements.md),
[architecture](../../../docs/AegisSync-SystemArchitecture.md),
[safety requirements](../../../docs/AegisSync-SafetyRequirements.md),
[recovery design](../../../docs/AegisSync-ResumeRecoveryDesign.md),
[Review behaviour](../../../docs/AegisSync-UIBehaviour.md), and
[artifact standards](../../standards/persistence-and-artifacts.md).

## Recorded decisions

1. **Phase 12 — First comparison.** Capture an initial snapshot on both sides before running a
   two-way pair for the first time. **Fast** compares file size and last-modified time. **Checksum**
   compares file contents by checksum. Use the selected comparison mode per pair. One-way sync
   runs without a baseline. If the first comparison finds differences, Review lists the differing
   files with a reason and offers **Left-to-right sync**, **Right-to-left sync**, and
   **Keep last modified** at folder and file level. **Keep last modified** chooses the edited file
   when its counterpart was deleted. The operator can cancel and handle conflicts manually.
   A switch from **Fast** to **Checksum** without a valid checksum baseline starts a fresh baseline
   comparison for the whole pair. This also applies when **Run with deep verify** selects Checksum.
   Publish the new baseline after the approved run succeeds and is verified.
2. **Phase 12 — Approval and Rescan.** The combined run waits until the operator has resolved every
   conflict. **Rescan** refreshes Review after manual changes. Cancelling or rescanning before
   approval keeps the last successful baseline in force. Reconsidering partial progress belongs in
   the [backlog](../../../docs/AegisSync-ImplementationPlan.md#backlog).
3. **Phase 13 — Conflicting edits.** When both endpoints changed a file, offer the same three
   choices in Review. **Keep last modified** uses the later file modification time when both
   versions exist. If one side deleted and the other edited, that choice restores the edited
   version on the side where the file is absent. If the files differ and modification times tie,
   identify the tie in Review and keep the conflict open until the user chooses a direction or
   resolves it manually and clicks **Rescan**.
4. **Phase 13 — Deletion propagation.** If one side deleted a previously tracked file and the
   other side's file is unchanged under the selected comparison mode, plan removal of the survivor.
   Review lists each proposed file deletion. The operator can change an individual deletion to a
   copy from the surviving file back to its missing counterpart. **Run** approves the resulting
   copies and removals. Use the endpoint account's Recycle Bin when available and delete permanently
   when recycling is unavailable. Record the disposal outcome.
   A directional choice also sets the result when its source is missing. **Left-to-right sync**
   then deletes the right file, with the symmetric result for **Right-to-left sync**. Show that
   deletion explicitly in Review, including during a baseline comparison or a delete-versus-edit
   conflict.
5. **Phase 13 — First release.** Represent renames as deletion of the old path and addition of the
   new path. An unavailable drive requires the operator to restore the drive or correct the folder
   pair, then run **Rescan**. A confirmed missing folder on a reachable drive counts as a deletion
   and is propagated under the normal rules, including removal of the counterpart configured root
   itself when its contents qualify for deletion. Keep the saved folder pair even when both roots
   are absent. When either root reappears, the next run plans creation of the missing counterpart,
   including for an empty folder. True rename handling and scheduled jobs belong in the
   [backlog](../../../docs/AegisSync-ImplementationPlan.md#backlog).

## Comparison and review semantics

Compare a relative path against its last recorded state on each side. The table applies after the
initial comparison, with complete observations and a usable baseline.

| Observed state | Result in Review |
| --- | --- |
| Both versions match under the selected comparison mode | No file row. Include their observed state in a successfully settled baseline. |
| Added or edited on one side and the other side stayed at its previous state | Show a copy into the other side. Name the receiver and any overwrite. |
| Both sides edited or added different versions at the same path | Require a Review choice. Flag equal modification times when **Keep last modified** cannot resolve the conflict. |
| One side deleted and the other side edited | Require a Review choice. **Keep last modified** restores the edited version. |
| One side deleted and the survivor stayed at its previous state | Show an individual deletion on the surviving side for approval. Offer a copy back from that side as a Review choice. |
| Both sides deleted | Record confirmed absence on both sides at successful settlement. |
| Previously synchronized folder confirmed missing on one side of a reachable pair | Apply deletion logic to the previously tracked tree. If the missing folder is a configured root, include the surviving root itself when eligible. Surface edited or newly added descendants as conflicts. Remove any approved directory only after its approved contents are settled and the directory is empty. |
| Both configured roots absent after verified deletion | Keep the named job and folder pair. Record confirmed root absence on both sides. |
| One configured root reappeared after both were absent | Plan creation of its missing counterpart and any eligible contents for Review approval. |
| Drive unavailable, folder unreadable, or inventory incomplete | Show the preparation problem. Give the operator a chance to correct it and rescan before approving the run. |

Review applies a folder choice to differing descendants within that folder and lets
individual file choices override it. The displayed action identifies the chosen direction, the exact
paths affected, and any deletion or overwrite. A file kept by conflict resolution or by changing a
deletion to a copy back also keeps every parent folder containing it, including the configured root.
Recompute folder removals and any needed parent creations when the operator changes a file action.
Other file deletions stay in the plan as individual actions for approval. The Orchestrator checks
capacity on the receiver of each revised copy and requires approval of the revised actions.
**Rescan** reloads the saved folder pair and creates a fresh plan revision against the current baseline. Reuse an earlier choice only
for a row whose observed state and conflict are unchanged. Revalidate approval against the new
revision. The Orchestrator enforces the unresolved-conflict gate even when another client submits
a plan directly.

Fast and Checksum define comparison evidence. The existing destination-local checksum verification
still applies to copied payloads. Removal requests bind the reviewed survivor's current identity and
checksum so the receiving endpoint can reject a change after Review. Suspicious mass deletions still
require the existing safety assessment. Establish absence through the expected endpoint and volume or
share, with accessible path evidence. Unavailable, replaced, or inaccessible storage blocks deletion.

For `Test Sync 2`, assume `H:\Sync Test\Left-A` and `H:\Sync Test\Right-A` completed a two-way sync.
If `Left-A` is deleted and the surviving tree is unchanged, the next Review includes removal of
`Right-A` itself and lists each file proposed for deletion. If the operator changes a file's action
to **Right-to-left sync**, Review keeps `Right-A`, plans creation of the needed folders on the left,
and leaves the other file removals available for approval. If the operator approves removal of the
entire tree, the saved pair is scanned when either folder is recreated, and the next approved plan
can recreate the other folder.

## Ownership and durable state

- Application owns reconciliation rules, admission, and baseline advancement. Domain describes a
  pair identity, a versioned baseline snapshot, observed path states, and approved effects. Infrastructure
  persists inspectable JSON metadata and streamed JSON Lines entries under Orchestrator-owned state,
  outside sync and endpoint staging roots. Endpoints produce local inventory and verified outcome evidence.
- Bind each baseline to the saved definition and stable pair IDs, endpoint IDs, expected volumes and
  physical roots, and tracked scope. Persist each side's relative path, item kind, size and last-modified
  time, with algorithm and digest when captured. Include configured root presence on each side,
  directory entries, complete scope coverage, and the comparison mode that produced the evidence.
  Record the generation and settlement run identity. Track the configured path independently of whether
  a directory currently exists there, so absence and reappearance at that path keep the saved pair identity.
  Re-check the folder-pair binding on reopen and execution. Changed roots, endpoint bindings, or scope
  require a fresh initialization.
- Persist each fresh baseline comparison as a per-side snapshot for Review, even when the sides differ.
  Settle the baseline from the verified result of the approved run. Publish a complete new generation
  atomically against the expected previous generation after success.
  A cancelled or failed pair retains its last successful baseline. Recover publication idempotently
  after restart and serialize updates to the same physical pair. Keep generations referenced by in-flight
  approvals, recovery, or retained reports. Include the store in cleanup previews.
- Bind the reviewed revision to the baseline generation, both root identities, exact source and receiver,
  pending conflicts, and approved path preconditions. For two-way pairs reserve both physical roots as
  potential writes and reserve capacity on each actual receiving volume, including staging and recovery
  files. Untrusted, incomplete, aliased, or conflicting evidence blocks the affected action or pair.
- Two-way runs start in the saved job's combined Review. The CLI can inspect status and reports.
  Endpoints accept signed work for their assigned role and path. Use matching Orchestrator and
  endpoint builds for the new format. Unsupported versions are rejected before publishing or
  processing write work. Existing one-way history requires no baseline import.

## Stages and verification

Once implementation is requested, the `plan-runner` may advance between stages when verification
passes and the decisions needed for the next stage are recorded.

### Phase 12 — Verified baseline

**Status** Implemented and verified on 2026-12-14. The execution gate was lifted in Phase 13B.

- Implement pair binding, snapshot schema, atomic publication and recovery in Domain, Application, and
  Infrastructure. Prepare the initial per-side comparison and Review with the selected Fast or Checksum
  mode. Implement folder and file choices, **Rescan**, and the whole-run conflict gate. Keep two-way
  execution behind admission until Phase 13 implements and verifies all approved effects.
- Verify classification, serialization, volume identity, and publication faults. Cover differing initial
  trees, Fast-to-Checksum reinitialization, timestamp ties, rescan after manual edits, a blocked combined run, interrupted
  publication, stale generations, copied jobs, root remaps, and missing or damaged baselines.
- Review the artifact lifecycle and explicit reset behaviour before enabling a planner that consumes it.
  Roll back by disabling baseline setup and retaining captured snapshots for inspection.

### Phase 13A — Three-way planner and conflict review

**Status** Implemented and verified on 2026-12-14.

- Generate comparison results and one reviewed plan with explicit directions, copy preconditions,
  conflict choices, tracked deletions, and old-path/new-path rename handling. Integrate with
  `RunPreparationDirector`, approval revision checks, and the combined Review view models. Keep dispatch
  behind admission until execution honours the reviewed actions. Document API and schema changes.
- Test the comparison table, equal dual edits, delete-versus-edit, missing drive versus missing folder,
  approved deletion of a configured root, and recreation from either side. Test folder retention when
  conflict resolution keeps a file and when the operator changes a deletion to a copy back. Verify
  recalculation of the parent folders and receiver. Cover a root appearing after
  Review, an old baseline from changed roots, path-kind and case collisions, tampering, and unresolved rows.
  Check keyboard access and side-specific labels.
  Roll back by keeping the two-way execution gate closed.

### Phase 13B — Dispatch, disposal, and settlement

**Status** Implemented and verified locally on 2026-12-14. Live acceptance remains pending.

- Adapt admission, signed bucket dispatch, pause/resume/cancel, reconciliation, and capacity reservation
  to the approved action roles. Recheck both file identities before writes. Verify destination payloads
  and reuse reviewed disposal with the permanent fallback when recycling is unavailable. Enforce
  suspicious-batch checks across both endpoints. Publish baseline updates from terminal verified results.
- Exercise service integration using real disposable roots and both endpoints. Cover both directions in
  one pair, overlap with other jobs and staging, stale data after Review, an unavailable Recycle Bin,
  reversed endpoint proofs, restart after finalization and before snapshot publication, and a second run
  that tries to reuse the old baseline. Run the solution build and tests, then focused `architecture-review`,
  `code-review`, `ui-review`, and `documentation-refresh`. Update requirements, recovery, safety, and the
  user guide with approved and implemented behaviour. Rollback must first settle or recover active work
  with the producer version and retain its durable evidence.

## Final User Test Instructions

Live acceptance is pending. For separate machines, deploy the same build with the
[Windows acceptance installation guide](../../../docs/AegisSync-AcceptanceInstallation.md).
For a local development run, build and launch matching binaries from `D:\Visual Studio\AegisSync`
using the [isolated test stack](../../../docs/PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h).
Wait for the Orchestrator status to read **Ok**. Save an isolated job with **Sync** set to
**Synchronise** and use disposable folders with both matching and differing files.

1. Prepare initial two-way runs using both Fast and Checksum pairs. Check that Review lists differing
   files with reasons and both folder and file choices. For a test file only on the right, choose
   **Left-to-right sync** and verify that Review shows a deletion. Modify another test file manually,
   click **Refresh** in the updated Review, and verify the differences and choices reflect the new scan. Resolve the differences
   and approve the run. Try the choice buttons with Tab and Space after selecting a file or folder
   with the arrow keys.
2. Edit one file on the left, another on the right, and a third differently on both sides. Check that
   Review proposes opposing arrows and keeps **Run** disabled until the conflict is resolved. Use equal
   modification times on the differing copies of the third file in a Checksum pair. Check that Review
   flags the tie with **Keep last modified** selected. Choose a direction and approve the plan. Confirm
   the content and the new baseline on both sides.
3. Remove a previously tracked file on one side with its counterpart unchanged. Verify the planned
   deletion and the reported Recycle Bin outcome or permanent fallback on the affected host. Repeat
   with a delete-versus-edit conflict and choose **Keep last modified** to verify restoration.
4. After a successful sync, delete one disposable configured root on a reachable drive. Verify that
   Review lists the exact counterpart root and each eligible file for removal. Change one file to a
   copy back. Verify that Review removes the deletion of its parent folders, shows the copy in the
   chosen direction, and still lists the other proposed file deletions. Click **Run** and verify that
   both copies of the saved file exist and the approved deletions occurred. In a separate test, approve
   removal of the complete tree and confirm both roots are absent and the same pair remains configured.
   Recreate an empty root on one side and approve the counterpart creation in Review. Repeat from the
   other side with a file in the recreated root. Separately test an unavailable drive, which blocks the
   run. Restore the drive or save a corrected path in **Jobs**, then select **Refresh** and inspect the
   new Review. Repeat on the separately hosted test setup.
5. Switch a Fast pair with no valid saved checksum baseline to Checksum. Check that Review shows a
   fresh baseline comparison. Resolve differences, approve the run, and verify that the settled
   snapshot contains valid checksums. Repeat using **Run with deep verify** from a Fast baseline.
6. During a large copy, pause and resume, then restart an endpoint. Restart the Orchestrator around
   final settlement. Confirm successful copies are verified and the baseline advances once. Cancel
   a separate run and confirm the last verified generation remains current.

Find `report.md` and `report.json` in the run's `Jobs/<runId>/reports/` directory. Find the
verified generation under `Jobs/_two-way/pairs/<pair-key>/generations/` and check its ID against
the current pointer and the report. Record run IDs, baseline generations, and report hashes. Stop
the isolated test processes and remove only the disposable acceptance roots once the evidence is saved.

## Completion log

- 2026-12-14. Scoped both phases and recorded recommended defaults for owner review.
- 2026-12-14. Recorded the owner's baseline, Review, conflict gating, deletion, and first release decisions.
- 2026-12-14. Closed the four product questions and updated the acceptance scenarios.
- 2026-12-14. Confirmed approved deletion and recreation of configured roots while retaining the saved pair.
- 2026-12-14. Confirmed per-file deletion overrides and retention of parent folders for surviving files.
- 2026-12-14. Implemented endpoint-proven root observations, immutable Review inventories, versioned baseline publication,
  initial directional choices and Rescan, and the execution gate. `dotnet build AegisSync.slnx -m:1 -nodeReuse:false`
  and `dotnet test tests/AegisSync.Infrastructure.Tests/AegisSync.Infrastructure.Tests.csproj --no-build -nodeReuse:false --filter FullyQualifiedName~TwoWayBaselineTests`
  passed with four focused tests. Recovered a complete generation from the old publication pointer and rejected stale,
  damaged, or physically remapped evidence. Live two-host acceptance remains pending.
- 2026-12-14. Added three-way comparison, per-action direction, tracked folder changes, and recalculation after Review choices.
  The solution build and all eight `TwoWayBaselineTests` passed. Tests covered opposing edits, equal edits, rename as
  removal and addition, delete-versus-edit, restoration, root removal and recreation, path collisions, and plan tampering.
- 2026-12-14. Enabled reviewed two-way dispatch, destination-local verification, permanent removal fallback,
  and restart-safe baseline publication. Service tests covered both directions, stale file and root evidence, overlapping
  runs, reversed endpoint roles, and recovery after verification without replaying writes. WPF tests covered keyboard
  access, the conflict gate, and Rescan with corrected roots and a retained deep-verify choice.
- 2026-12-14. `dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false` passed with zero warnings and errors.
  `dotnet test AegisSync.slnx -c Release --no-build -m:1 -nodeReuse:false` passed 1,215 tests, with seven opt-in
  skips. Both `RunPreparationViewModelSmokeTests` passed separately with `AEGISSYNC_RUN_UI_TESTS=1`.
  The two-way smoke ran the Orchestrator and both endpoints as separate local processes, copied in both directions,
  and confirmed the published baseline in the report. Live acceptance on FIREBIRD and AEGIS remains pending.
