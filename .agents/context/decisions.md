# AegisSync Decision Context

This file records durable decisions that should guide future implementation.

## ADR-001 - UI Controls, Services Execute

Decision: WPF is a control and observation surface. Backend work belongs to the orchestrator and
endpoint services.

Rationale: Long-running filesystem work must be resumable, auditable, and independent of UI
lifetime.

Implications:

- ViewModels call Application services or orchestrator control ports.
- WPF code-behind remains WPF-only.
- Transfer, hashing, verification, finalization, persistence, and sync-policy decisions do not
  belong in the UI.

## ADR-002 - Three-Role Runtime Topology

Decision: The durable topology is:

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

Rationale: Both machines perform endpoint-local work. The policy and presentation responsibilities
are separate from endpoint execution.

Implications:

- The orchestrator coordinates two endpoint services instead of behaving as a special endpoint.
- Endpoint roots are addressed by endpoint id.
- Public service roles are `orchestrator` and `endpoint`.

## ADR-003 - File-Based Endpoint Work

Decision: Endpoint communication uses file-based endpoint-work request, progress, and result
artifacts rather than HTTP/HTTPS endpoint calls.

Rationale: SMB-visible files are simpler for the current environment and avoid firewall complexity.

Implications:

- Orchestrator startup requires endpoint root mappings for `firebird` and `aegis`.
- Each endpoint process has one local `--jobs <folder>` root.
- Endpoint-work artifacts must be durable, inspectable, and safe after restart.

## ADR-004 - Trusted-Orchestrator Authorization

Decision: Endpoint-work requests must be signed by the configured trusted orchestrator and matched
to the local endpoint id before endpoint-local I/O.

Rationale: Endpoint services must not become general remote execution agents.

Implications:

- Missing, malformed, mismatched, or invalid signatures fail closed.
- Optional restricted-path policy applies after authorization and before local path access.
- Endpoint services write durable failure artifacts for rejected work where safe.

## ADR-005 - Plan Before Execution

Decision: Sync plans are first-class artifacts that must be generated and reviewed before execution.

Rationale: Operators need visibility into what will change before any mutation occurs.

Implications:

- Destructive operations require explicit planned actions and approval.
- Suspicious-plan gates run before runnable work is submitted.
- CLI and service paths must not bypass plan review semantics.

## ADR-006 - Checksum Proof Before Success

Decision: Copy completion is not success. Destination finalization requires endpoint-local checksum
verification, and reports must distinguish copy, verification, finalization, and failure.

Rationale: Network copies can complete without proving destination content.

Implications:

- Destination endpoints hash staged payloads locally.
- Destination preconditions are rechecked before finalization.
- Failed payloads and failed endpoint operations leave durable evidence.

## ADR-007 - Same-Volume Staging

Decision: Large destination payloads should stage on the same volume as the final destination.

Rationale: Same-volume finalization can use atomic or near-atomic filesystem operations and avoids
cross-volume move surprises.

Implications:

- Staging path resolution is a neutral Application helper.
- Staged payloads use AegisSync-reserved names.
- Plain `.part` semantics are not trusted because real files may use that suffix.

## ADR-008 - Resume Without Time-Based Staleness

Decision: Startup recovery classifies durable artifacts by explicit state and ownership evidence,
not by age alone.

Rationale: Long transfers may legitimately take a long time, and wall-clock thresholds can create
false abandonment.

Implications:

- Orchestrator recovery needs durable dispatch proof and endpoint result proof.
- Endpoint recovery treats claimed endpoint-work artifacts according to ownership and terminal
  artifacts.
- Cleanup remains explicit, previewed, and reportable.

## ADR-009 - Fail Closed On Safety-Affecting Artifact Values

Decision: Invalid enum/status/policy values in profiles, plans, jobs, and endpoint-work artifacts are
errors, not permissive defaults.

Rationale: Silent defaulting can turn corrupt or unfamiliar data into unsafe actions.

Implications:

- Parsers reject unknown safety-affecting values.
- Reports and failed artifacts preserve diagnostic reason text.
- Format changes require documentation and tests.

## ADR-010 - Compatibility Is Not Preserved

Decision: The current cleanup does not preserve transitional aliases, old artifact schemas, or
singular endpoint-root assumptions.

Rationale: There is no production durable history to migrate, and simplifying the topology reduces
future safety and maintenance risk.

2026-12-11 architecture plan decision. The owner confirmed there are no historical jobs. The
architecture hardening stages may require current-format job and queue records, with no migration
or compatibility reader for earlier job data. Retain any existing test evidence.

2026-12-12 confirmation. No existing data or in-flight operations require cross-version support.
Endpoint recovery uses version 2 finalization intents and preserves payload files when an unsupported version is read.

Implications:

- New docs and tests should describe only the three-role topology.
- Old compatibility-only tests and commands should not be reintroduced.
- Future work should build on endpoint-work contracts.

## ADR-011 - Endpoint-Owned Volume Lanes For Preparation Work

Decision: Endpoint services should own endpoint-local scheduling for preparation scan/hash work by
local volume. Work on the same endpoint-local volume is serialized. Work on different endpoint-local
volumes may run concurrently.

Rationale: The endpoint has the best local knowledge of its disks and must remain in control of
endpoint-local resource use. The orchestrator should decide what work is needed, but not micromanage
local disk concurrency.

Tradeoffs:

- This adds an endpoint-local scheduler and a volume identity abstraction.
- It may serialize more than strictly necessary when volume identity cannot be resolved.
- It avoids misleading orchestration-level assumptions about disk locality.

Implications:

- Windows volume identity is the preferred lane key when it can be resolved.
- Drive root, UNC/share root, or a conservative normalized root key may be used as fallback.
- Metadata scan work uses a distinct priority lane and does not wait behind content hashing for the
  same volume.
- Heavier content-hash, transfer, and verification work remains bounded by endpoint I/O lanes.
- Application owns the scheduler contract; Infrastructure owns concrete Windows volume identity
  resolution.
- Implemented in the endpoint preparation path on 2026-06-07.

## ADR-012 - Preparation Progress Separates Metadata Scan From Content Hash

Decision: Preparation progress should distinguish metadata scanning from content hashing. UI text
must not label metadata enumeration as file content being read.

Rationale: Fast compare only needs path, size, and modified timestamp metadata. Calling that work
`Read` suggests payload bytes were read, which is false and confusing. Checksum compare and deep
verification are the flows that read file content to hash it endpoint-locally.

Implications:

- Fast compare progress should use terms such as `Scanning metadata` and `Scanned metadata`.
- Checksum compare progress should use terms such as `Hashing content` and `Hashed content`.
- One preparation ETA should remain, but it should be based on the active preparation work model.
- The UI must warn about skipped failed folder pairs before `Run` can be used, including when Plan
  review is automatically revealed after preparation.
- Implemented in the run-preparation path on 2026-06-07.

## ADR-013 - Checksum Preparation Hashes Only Plan-Relevant Counterparts

For named jobs on the desktop, `Run` selects Fast and `Run with deep verify` selects Checksum for
all enabled pairs. Refresh retains the selection. Neither button changes the saved definition.

One-way and two-way Fast use size and modification time to select copies. One-way and two-way Checksum hash
same-size counterpart files where the hash can affect whether the generated plan contains a copy or
no-op action. Missing counterparts and size-different counterparts are known mismatches and are not
hashed during preparation merely to prove that they differ.

Rationale: Hashing missing or size-different pairs cannot change the plan decision and wastes time,
especially for large files. Same-size counterpart files can still match even when modified
timestamps differ, so their hashes can affect the plan.

Implications:

- Destination-missing files in checksum roots skip preparation hashing and become copy actions.
- Size-different counterpart files skip preparation hashing and become copy/overwrite actions.
- Same-size counterpart files are hashed during checksum preparation, including files where only
  modified timestamp differs.
- Run with deep verify uses the same normal plan-review path with checksum compare temporarily
  applied to every enabled folder pair.
- Fast preserves timestamp differences even if transfer hashes are available. When a file is absent
  or sizes differ, both modes compare survivors with their recorded size and time.
- Deep Review omits counterparts with matching sizes and comparable content hashes regardless of
  modification times. See [ADR-027](#adr-027---keep-fast-review-independent-of-transfer-verification).

## ADR-014 - Copied Payload Source Proof Is Produced Exactly Once

Decision: Every copied file requires source-side checksum proof and destination-local staged-payload
verification. Source-side proof is produced exactly once for the copied payload: execution reuses an
approved preparation checksum when one exists for that source file, otherwise the source endpoint
hashes while staging. The destination endpoint always verifies the staged payload locally before
finalization.

Rationale: Source rehashing after checksum preparation provides no additional proof for the same
approved source content and can be expensive. Destination-local verification is still required
because copy completion alone is not proof.

Implications:

- Plans/actions must carry enough checksum evidence for execution to reuse approved source hashes.
- Destination verification remains mandatory for copied payloads.
- Source proof reuse must not weaken source-drift checks around approved preparation evidence.

## ADR-015 - Endpoint Execution Batches Are Endpoint-Owned

Decision: The orchestrator submits approved execution work in endpoint-owned batches, usually by
folder pair. Endpoints own local ordering and resource scheduling within approved batches. The
orchestrator observes progress and reconciles terminal evidence instead of submitting one file at a
time.

Rationale: Endpoints have the local disk/resource context and should be able to optimize work
without the orchestrator micromanaging file order. This preserves the topology while improving
throughput and responsiveness.

Implications:

- Orchestrator remains policy owner: plan generation, approval, safety gates, and terminal
  reconciliation stay orchestrator-side.
- Endpoint progress/result artifacts need item-level state so the UI can show what the endpoint is
  currently processing.
- Future endpoint scheduling changes should stay inside endpoint-owned execution boundaries.

## ADR-016 - Review Plan Is The Primary Run Inspection Surface

Decision: Normal sync execution stays on the retained Review plan surface before, during, and after
submission. The planned Action column remains stable. The State column shows plan reasons before
submission and execution state after submission.

Rationale: Users need to see both what was planned and what happened without switching to a
separate run details screen that loses plan context.

Implications:

- Per-action execution states should map onto retained plan rows.
- Long copy/verify states may show State-cell progress bars; short operations should remain text
  only.
- Technical artifact commands belong behind secondary actions such as `More`, not in the primary
  inspection path.

## ADR-017 - Endpoints Execute Authorized Buckets Autonomously

Decision: After the user approves and runs a plan, the orchestrator signs and publishes all source
and destination endpoint-work buckets needed for the approved folder-pair/root work up front.
Endpoints execute and recover those already-authorized buckets autonomously. Destination buckets wait
for matching source proof/payload before verification and finalization.

Rationale: The orchestrator is a policy, dispatch, observation, reconciliation, and reporting role.
It should not have to remain live for already-approved endpoint-local work to continue. This also
supports future multi-endpoint topology where endpoints may be scattered across different machines,
storage devices, or network locations.

Implications:

- Endpoints do not decide sync policy or create new destination work.
- Endpoint work remains signed, endpoint-id scoped, and path-policy checked before local I/O.
- Per-item endpoint state and source proof sidecars are durable recovery artifacts.
- Completed rows stay completed across restart.
- Process-down recovery does not count as a row processing failure attempt.
- Real row processing failures retry twice, for three total attempts, before becoming failed.
- Orchestrator recovery/reconciliation may synthesize job action events from durable endpoint item
  state/result proof, but must not invent success without endpoint proof.

## ADR-018 - Pause interrupts active file work

Pause requests immediate interruption of active copy and verification and holds further file work.
Resume can restart the interrupted stage. Durable completed work is retained, and pausing preserves
the failure retry budget. The UI distinguishes the request from endpoint acknowledgment.
See the [accepted pause design](../../docs/AegisSync-ResumeRecoveryDesign.md#operator-pause-and-resume).
The Orchestrator persists operator intent. The endpoint watcher interrupts scheduled copy or
hash I/O and acknowledges the same command revision at a durable boundary.

## ADR-019 - Shared Workstation Job Control

Anyone with access to the AegisSync GUI on the workstation can submit, stop, clear, and edit jobs.
Job creator identity adds no authorization restriction. Plan approval, trusted endpoint work, and
cleanup safeguards apply to every operator. See [FR-041](../../docs/AegisSync-Requirements.md#fr-041---ui-to-service-control).
The Windows named pipe enforces the operator group. Shared configuration checks distinct
service writers. The owner accepted the shared-workstation verification gate for plan closure
on 2026-12-11. The recorded Windows test used one account.

## ADR-020 - ETA Learns During Normal Sync

Progress estimation learns from normal job execution. It needs no benchmark, calibration run, or
extra scan of the sync set. The Orchestrator should maintain aggregate progress from worker counters
and learn separate costs for copy, verification, and file handling. Matching history can seed a
provisional estimate while fresh samples accumulate. See the
[adaptive ETA design](../../docs/AegisSync-Performance-Evaluation-Design.md#28-adaptive-eta-from-normal-runs).
The Orchestrator serves compact progress snapshots and bounded journal pages. The endpoints
publish monotonic timing for copy and verify in the existing file-size buckets. Only eligible
normal work seeds the matching route's history. Unproven overlap uses a conservative sum.
Single-route two-way history follows the approved copies. Mixed routes still produce run
measurements, and mixed or older undirected samples are excluded from ETA seeding.

## ADR-021 - Saved direction supplies the Review default

FIREBIRD owns the left and AEGIS owns the right. The saved mode supplies the direction for
items without an explicit Review choice. On a one-way pair, the first direction override uses
the managed two-way inventory path, with the original defaults bound to the review snapshot.
Unselected items retain their Keep or Mirror defaults. This reuses the per-direction dispatch
proof, capacity checks and destination checksums for both receivers. The saved pair keeps
its default direction and policy. **Run** approves each included removal.
Filters affect display only. Folder direction and Skip commands cover the full subtree. Refresh
keeps compatible choices on previously reviewed items per pair and gives new differences the
saved job default. A partial failure retains the latest compatible choices for retry.

## ADR-022 - Review belongs to a specific saved pair

A saved one-way plan records the reviewed pair ID and effective deletion policy in its revision.
Before first commitment of destructive Mirror work, the Orchestrator rechecks the saved definition
under the profile write gate. Changes to the pair, roots, direction or policy require a fresh Review.
An accepted receipt retains its approved semantics through retries. Historical views use the original
plan. Run again resolves the current saved definition by identity and starts a fresh Review.

## ADR-023 - Retain ownership across interrupted publication

A published source proof transfers responsibility for the closed stage to the receiving endpoint.
Recover the source row from matching proof, even after the receiver consumes the stage. Validate
the saved identity and outcome against the signed request before using a row. A running job with
missing dispatch evidence keeps its reservations until the original work can be reconciled.
A pre-job submission failure belongs to the admission history in the jobs store. Clearing the
queue alone preserves that history. See [recovery design](../../docs/AegisSync-ResumeRecoveryDesign.md).

## ADR-024 - Planned endpoint selection and commercial capacity

**Updated scope, 22 December 2026.** [ADR-031](#adr-031---prioritize-deployment-evidence-and-engineering-communication)
supersedes the plan to build and enforce commercial capacity. The license terms and
the decision to support arbitrary endpoints stand.

[Phase 16](../implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md)
will let each folder pair select its left and right endpoints from a registry. Each approved
action must retain its selected identities. ADR-021 through ADR-023 still govern direction,
Review and publication. The current build continues to use FIREBIRD and AEGIS.

The owner chose endpoint-based licensing. The free desktop, CLI and Orchestrator do not
consume endpoint capacity. Professional covers three endpoints plus purchased additions.
Count each reused endpoint once. Personal use, nonprofit operations, education and evaluation
are free under the Community terms. Distributed forks must credit the original author
and supply matching source under those terms. The owner adopted both
[licenses](../../LICENSE) on 2026-12-15. Count mixed-use endpoints once and exempt those
used solely under Community terms. The choice of shop affects sales only.

The owner confirmed that the terms also applied to the **0.98 beta** distribution
and its accompanying guides. The fixed pair remains in 1.0 RC1.

## ADR-025 - Derive the two-way baseline from Review and verified outcomes

On 16 December 2026 the owner chose to remove the final full scan for both Fast and Checksum.
A run verifies the approved operations. Unrelated edits during Review or a transfer belong to
the next comparison. Preserve the selection start time and per-file metadata through publication.
Only apply finalized changes backed by the execution journal, including matching SHA-256 evidence
for copies and recorded holding paths for removals. Check both root identities without enumerating their contents.
Retain the prior generation if evidence is missing or the run fails or is cancelled.
See [two-way settlement](../../docs/AegisSync-ResumeRecoveryDesign.md#two-way-settlement-and-recovery).

## ADR-026 - Approve file removals by path and metadata

On 17 December 2026 the owner chose the same deletion policy for Fast and Deep in either direction.
An approved removal applies to the path with its reviewed size and timestamp. A replacement with
identical metadata can be removed. Retain the source absence check, identity checks, verified move,
holding journal, recovery and safety gates. Bind this choice to new plans and signed endpoint items.
Older approvals retain their content checks. See [SR-FILE-006](../../docs/AegisSync-SafetyRequirements.md#sr-file-006---destructive-operations-are-explicit).

## ADR-027 - Keep Fast Review independent of transfer verification

On 17 December 2026 the owner confirmed that Fast uses only relative path, size and
modification time. This applies to one-way and two-way preparation, Refresh, history and
direction overrides. Direction edits use captured inventories without contacting endpoints.
Only Deep compares content during Review preparation. A previous transfer's digest cannot
hide a Fast difference or turn equal metadata into a difference.

Fast verifies the transferred bytes by hashing during staging and independently checking the
closed staged payload on the receiver. An overwrite checks the old target's reviewed metadata
and filesystem identity at replacement. Fast does no preliminary read of its contents.
Edits preserving both size and timestamp can escape Fast detection. For two-way overwrites
the signed request explicitly authorizes this target check. Deep retains any required
reviewed target hash. Saved reviews record comparison rules explicitly. Older approvals
replay their original UUID v4 or v7 rules until Refresh creates a new review.

## ADR-028 - Endpoints own file lock expiry

Ruben chose independent waits per endpoint batch. Defer only dependent operations and
report observed paths and possible local file users. Allow ten minutes per file and
continue retries during other work. Expire unresolved waits as soon as both conditions
hold. No component may reopen an expired file for that action, even to check whether
it has become accessible. A new sync requires its own approval and identity.

Persist the original observation. The Orchestrator observes and reconciles results.
An expired scan blocks the affected comparison. Transfer checksums, signed requests,
reviewed preconditions, restricted paths and durable commit evidence remain mandatory.
Internal job records have a separate two-minute contention budget with about 50 ms
between attempts. Always protect reservations when a journal cannot be read.

## ADR-029 - Automate engineering acceptance

The owner chose automatic compiler checks, an independent read-only Codex review and
an optional local hook for the proposed index. Missing or incomplete review blocks
acceptance. The implementing agent resolves findings and repeats the checks. The
owner decides material design changes and has no routine reviewer role.
Windows CI repeats build and test checks without a reviewer credential.
See [automated review](../standards/automated-review.md). Metrics prompt inspection.
They do not authorize a boundary violation or justify automatic decomposition.

On 2026-12-18 Ruben selected focused review of each fix and the behavior it affects.
Recheck corrections including added files. Review the entire solution at the end of the list.
Ordinary test additions in isolation need deterministic checks only. Independently review
changed tests for lost coverage and always review test infrastructure. Use focused local
stage checks with full fallback, complete integration at Stage 14 and full Windows CI.
Every acceptance needs fresh evidence.

On 2026-12-19 Ruben requested focused checks by default for local incremental updates.
The gate selects affected suites and checks version-only edits in the compiled hosts.
Core sync changes, shared configuration, gate changes, unknown scope, final integration
and CI still require the full suite. See the [selection rules](../standards/automated-review.md#local-test-selection).

On 2026-12-20 Ruben separated saving a revision from engineering acceptance. Git and
Visual Studio commits run no AegisSync checks by default. Codex verifies its own work
and may opt in for a single authorized commit. Installer and illustrated guide changes
use focused checks. Windows CI retains full coverage on push and pull request.

On 2026-12-22 Ruben limited documentation-only changes to consistency and link checks.
This includes this decision record, architecture notes and completed plans. The gate
checks the whole proposal before skipping code verification. Windows CI uses the same
rule when it can identify the full change. Mixed changes retain their code checks.

On 2026-12-18 Ruben chose direct read-only inspection of the full proposed solution and Git
diff. Keep the clean export matched to the build. Include unchanged files and dependencies
in the reviewer's reach. Keep the initial instructions independent of the change size.
On Windows explicitly select native isolation for the reviewer process only. An unavailable
sandbox remains an acceptance blocker.

## ADR-030 - Keep one active job and limit automatic recovery

Ruben chose one active job per Orchestrator and one per endpoint, including disjoint jobs.
Pairs and independent files within one launch can continue concurrently. A dropped connection,
failed status read or completed action cannot establish that all writers have stopped.
Keep the reservation until each potential writer is accounted for.

Settings → Configuration sets whole hours per interruption for newly approved jobs.
Default to 24 for new installations and legacy work. Zero disables automatic recovery.
Exclude deliberate pauses. After genuine progress each later interruption gets a fresh window.
Each endpoint applies the deadline independently. After a crash use the last reliable
checkpoint. Without reliable evidence, prevent automatic execution. A retry or restart
cannot renew the deadline. Closing the desktop after approval leaves the services running.
Uninterrupted work and completed results have no age limit. ADR-028 continues to apply
to each lock. Expired work can be reconciled from records only.

Ruben confirmed that an endpoint with queued or working requests is still outstanding,
even after a crash. Show elapsed wait after a quiet interval. Once all writers are confirmed
stopped, missing or contradictory transfer evidence immediately means `Finished (unverified)`.
Never wait through another recovery interval, retry files or advance a two-way baseline
to resolve that outcome.

An unsubmitted Review belongs to its desktop session. If the owner exits or crashes,
discard that Review and require fresh preparation. Confirm abandonment and cessation
before cleanup. Preserve a committed submission across desktop loss.
See the [remediation plan](../implementation-plans/completed/2026-12-18-whole-solution-remediation.md#recorded-decisions)
for implementation status and the distinction between unverified and successful work.

## ADR-031 - Prioritize deployment evidence and engineering communication

On 22 December 2026 Ruben chose to focus on practical use and demonstrating engineering
judgment. The [roadmap](../../docs/AegisSync-ImplementationPlan.md#project-direction)
sets the priorities. Simpler setup, reproducible measurements, a professional case study,
a short demonstration video and a clear GitHub presentation take priority. Continue live
two-PC acceptance, arbitrary endpoints, performance, scalability and recovery work.

The [Community and Professional licenses](../../LICENSE) remain unchanged, including
Professional coverage for production outside the Community permissions. Continue to
ship both texts and make them accessible offline. Suspend commercial licensing
infrastructure, endpoint payment enforcement and shop and payment integration until
the owner explicitly reopens them. Keep these out of the endpoint registry, job
admission, recovery and technical acceptance.

This keeps deployment and reliability work useful without investing in sales systems
before demand is established. Phase 16 goes directly from 16E to 16H. Endpoint trust,
operator authorization, storage capacity, approval and verification remain mandatory.
