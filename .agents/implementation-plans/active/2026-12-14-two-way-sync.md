# Phases 12 and 13 — Two-way sync

- **Status** Draft for scope approval.
- **Created and updated** 2026-12-14.
- **Owner** Franz Ruben Mannstaedt sets product policy. Codex prepares the design and verification.
- **Next step** Record the decisions below before scheduling implementation.

## Goal and boundaries

Phase 12 records the last verified common state of each two-way folder pair. Phase 13 compares the
current left and right inventories against that state and produces one plan for Review. FIREBIRD owns
the left paths and AEGIS owns the right paths. In a two-way pair, either endpoint can supply a file
or receive an approved change. A successful run can carry changes in both directions.

The current profile editor offers **Synchronise**, while preparation and admission reject two-way
execution. Current dispatch and recovery infer one direction per pair from `SyncPlan.SyncMode` and
`JobExecutionDispatchProof.SourceSide`. Phase 13 needs direction and proof on each applicable action
and operation. Reuse the staging, verification, reporting, and endpoint recovery mechanisms where their
evidence applies. Uphold the existing one-way source protection, Keep and Mirror policies, Verify Only,
and the job control contracts. The proposed two-way sync scope covers file contents and folder structure.

Project references include the [product roadmap](../../../docs/AegisSync-ImplementationPlan.md),
[two-way business rules](../../../docs/AegisSync-BusinessRules.md#two-way-sync-rules),
[requirements](../../../docs/AegisSync-Requirements.md),
[architecture](../../../docs/AegisSync-SystemArchitecture.md),
[safety requirements](../../../docs/AegisSync-SafetyRequirements.md),
[recovery design](../../../docs/AegisSync-ResumeRecoveryDesign.md),
[Review behaviour](../../../docs/AegisSync-UIBehaviour.md), and
[artifact standards](../../standards/persistence-and-artifacts.md).

## Decisions to approve

| Decision | Recommendation | Other viable choices |
| --- | --- | --- |
| **1. Phase 12 and 13 — First setup** | In Phase 12, create a baseline only after an explicit verification finds both trees equal. In Phase 13, offer a one-time reviewed reconciliation for different trees. Propose copies for one-sided files, surface same-path differences for resolution, and allow setup to finish only when both sides agree. Setup plans contain zero deletions. | Keep setup read-only across both phases and have the operator align the trees first, or offer a reviewed seed from a side the operator explicitly names as authoritative. |
| **2. Phases 12 and 13 — Partial progress** | Let a reviewed run apply independent safe changes while some rows remain unresolved or are skipped. At successful pair settlement, publish one snapshot containing verified changes and keep the prior record for unresolved or skipped paths. Show the unresolved count. A failed or cancelled pair retains its prior snapshot. | Require all conflicts to be resolved before running the pair, or run safe work and defer the entire snapshot until the pair has converged. |
| **3. Phase 13 — Conflicting edits** | Default to **Leave unresolved**. For file-versus-file conflicts, offer **Use left version** and **Use right version** per file in Review. Present the exact overwrite and require a verified recovery copy of the losing edit outside the sync roots before replacement. For delete versus edit, leave the conflict unresolved or allow the operator to restore the edited copy. | Ship manual resolution first, or add explicit named duplicate handling now so both versions appear in both trees. |
| **4. Phase 13 — Deletion propagation** | Default to keeping and reporting the surviving file. Offer opt-in reviewed deletions when one side is confirmed missing and the survivor matches its baseline checksum. Use the receiving endpoint's Recycle Bin. If recycling is unavailable, preserve the file and report it as blocked. Review is the approval for these exact actions. | Defer deletion propagation, or explicitly allow permanent fallback for this mode, as the operator already approved for one-way Mirror. |
| **5. Phase 13 — First release surface** | Support manual, reviewed runs for named WPF jobs. Allow independent two-way and one-way pairs in the same job. A rename appears as an addition and a separate missing-path decision. Classify case-only names and file/directory collisions as conflicts. | Include standalone CLI planning, scheduled execution, or inferred renames in the first release. Each would add its own approval, recovery, and acceptance scenarios. |

The following implementation defaults follow the existing safety model. Both roots must be verifiably
present and readable. Re-establish the baseline after a root, endpoint binding, or tracked-scope change,
or if the baseline is missing or damaged. A temporary outage blocks work on the affected pair and
preserves its baseline. Edits to names or display order retain the pair's identity. Initial verification
reads the contents of both trees using endpoint-local SHA-256. For multi-terabyte pairs, surface this
cost through preparation progress. Use metadata to schedule checks and reuse a hash only when the
endpoint can prove it still describes the observed file. Content-affecting actions require checksum evidence.

## Proposed comparison semantics

Compare a single relative path against its last common content or absence. The table assumes complete
observations and a usable baseline.

| Observed state | Proposed result |
| --- | --- |
| Both versions are present with matching checksums | The verified common state is eligible for the next snapshot without a copy. |
| A new or edited file on one side and the other side agrees with baseline | Copy towards the baseline-matching side. Review names the receiver and any overwrite. |
| Both sides edited the same path to different contents, or added different contents at the same path | Conflict. Apply only an explicit per-file resolution chosen in Review. |
| One side deleted and the other side edited | Conflict. Keep the edit unless the operator chooses a reviewed resolution. |
| One side deleted and the survivor agrees with baseline | Report the survivor, or propose a removal if reviewed deletion is enabled. Keep the prior entry until the path has a verified common state. |
| Both sides deleted | Record confirmed common absence at eligible settlement. |

## Ownership and durable state

- Application owns reconciliation rules, admission, and baseline advancement. Domain describes a
  pair identity, a versioned baseline snapshot, observed path states, and approved effects. Infrastructure
  persists inspectable JSON metadata and streamed JSON Lines entries under Orchestrator-owned state,
  outside sync and endpoint staging roots. Endpoints produce local inventory and verified outcome evidence.
- Bind each baseline to the saved definition and stable pair IDs, the endpoint IDs, resolved physical roots,
  and tracked scope. Persist the relative path, item kind, byte length, checksum algorithm and digest for
  files, along with directory entries and complete scope coverage. A path absent from a complete baseline
  had no agreed item in that generation. Record the generation and settlement run identity. Re-check
  the folder-pair binding on reopen and execution.
- Publish a complete new generation atomically against the expected previous generation after durable
  verification results. On restart, recover the same settlement idempotently. Serialize updates for the
  same physical pair. Keep the current generation and any generations needed for in-flight approvals,
  recovery, or retained reports. A cleanup preview must account for the new owned store.
- Bind the reviewed revision to the baseline generation, both root identities, exact source and receiver,
  pending conflicts, and approved path preconditions. For two-way pairs reserve both physical roots as
  potential writes and reserve capacity on each actual receiving volume, including staging and recovery
  files. Untrusted, incomplete, aliased, or conflicting evidence blocks the affected action or pair.
- UI and CLI clients submit or observe through the Orchestrator. Endpoints accept signed work for their
  assigned role and path. Match Orchestrator and endpoint builds when enabling the new format, and reject
  unsupported versions before publishing or processing write work. Existing one-way history requires no
  baseline import.

## Stages and verification

Once implementation is requested, the `plan-runner` may advance between stages when verification
passes and the decisions needed for the next stage are recorded.

### Phase 12 — Verified baseline

**Status** Pending. Depends on decisions 1 and 2.

- Implement pair binding, snapshot schema, atomic publication and recovery in Domain, Application, and
  Infrastructure. Expose read-only baseline setup/status through Orchestrator preparation and the named
  job UI. Use complete endpoint-local inventories and checksums to initialize verified matching trees.
- Verify with classification, serialization, volume identity, and publication fault tests. Cover an
  interrupted write, duplicate settlement, stale generation, copied job, root alias/remap, and missing or
  damaged baseline. Confirm the UI explains setup and a differing or offline tree causes no file writes.
- Review the artifact lifecycle and explicit reset behaviour before enabling a planner that consumes it.
  Roll back by disabling baseline setup and retaining captured snapshots for inspection.

### Phase 13A — Three-way planner and Review

**Status** Pending. Depends on Phase 12 and the remaining product decisions.

- Generate comparison results and one reviewed plan with explicit directions, copy preconditions,
  conflict choices, and optional removals. Integrate with `RunPreparationDirector`, approval revision
  checks, and the combined Review view models. Keep dispatch behind the existing admission gate until
  execution honours the approved actions. Document any draft API and schema changes alongside the plan.
- Test the comparison table, equal dual edits, delete-versus-edit, path-kind and case collisions,
  old baseline from changed roots, plan tampering, true empty roots versus inaccessible roots, and
  skipped or unresolved rows in the review and report. Check keyboard access and side-specific labels.
  Roll back by keeping the two-way execution gate closed.

### Phase 13B — Dispatch, settlement, and setup reconciliation

**Status** Pending. Depends on Phase 13A.

- Adapt admission, signed bucket dispatch, pause/resume/cancel, reconciliation, and capacity reservation
  to the approved action roles. Recheck both file identities before writes. Verify destination payloads
  and any required conflict recovery copy. Enforce suspicious-batch checks across both endpoints.
  Publish baseline updates from terminal verified results and complete reviewed setup when both sides agree.
- Exercise service integration using real disposable roots and both endpoints. Cover both directions in
  one pair, overlap with other jobs and staging, stale data after Review, an unavailable Recycle Bin,
  reversed endpoint proofs, restart after finalization and before snapshot publication, and a second run
  that tries to reuse the old baseline. Run the solution build and tests, then focused `architecture-review`,
  `code-review`, `ui-review`, and `documentation-refresh`. Update requirements, recovery, safety, and the
  user guide with approved and implemented behaviour. Rollback must first settle or recover active work
  with the producer version and retain its durable evidence.

## Final User Test Instructions

Live acceptance is planned after implementation. From `D:\Visual Studio\AegisSync`, build and launch
matching binaries using the [isolated test stack](../../../docs/PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h).
Use disposable folders with identical copies of several files and establish the baseline in the named job.

1. Edit one file on the left and another on the right. Edit a third file differently on both sides.
   Review should show opposing copy arrows and an unresolved conflict on the third file. Approve the
   independent rows. Confirm with SHA-256 that they converged and both versions of the conflict survived.
2. Resolve a conflict using the approved resolution workflow. Verify the winning content on both sides,
   inspect any promised recovery copy, and confirm the next plan has no repeating work for settled paths.
3. If deletion is included in scope, compare an opted-in removal for an unchanged survivor with a
   delete-versus-edit conflict. Check the removal outcome on the affected host. Disconnect a test root and
   verify that it cannot produce removal actions. Repeat on the separately hosted FIREBIRD/AEGIS test setup.
4. Restart an endpoint during a large copy and the Orchestrator around final settlement. Verify the
   retained Review and reports agree with the files. Record run IDs, baseline generations, and report hashes.
   Remove only the disposable acceptance roots once the evidence is saved.

## Completion log

- 2026-12-14. Scoped both phases and recorded recommended defaults for owner review.
