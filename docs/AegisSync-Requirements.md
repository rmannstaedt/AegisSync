# AegisSync Requirements

## 1. Purpose

AegisSync shall provide verified, reviewable, resumable synchronization for controlled Windows
folder pairs, initially between FIREBIRD and AEGIS.

## 2. Scope

In scope:

- named profiles and folder pairs;
- preflight, compare, plan review, execution, endpoint verification, and reports;
- UI control surface;
- orchestrator service;
- endpoint services on FIREBIRD and AEGIS;
- file-based endpoint-work requests, progress, and result artifacts;
- checksum verification and deep verification;
- previewed setup cleanup and local maintenance checks;
- fair scheduling of approved submissions and observation of deferred work;
- Windows x64 acceptance packaging for the control machine and endpoint services.

Out of initial scope:

- naive two-way sync;
- deletion without explicit plan approval;
- calendar-based unattended job submission;
- general distribution of a production installer.

## 3. Terminology

- **UI**: WPF control and observation surface.
- **Orchestrator**: service role that owns policy, safety, durable jobs, endpoint dispatch,
  recovery/reconciliation, progress aggregation, and reports.
- **Endpoint**: service role that owns local filesystem work for one machine/root set.
- **Endpoint-work root**: local file artifact root used by an endpoint process.
- **Endpoint-work request**: signed JSON request written by the orchestrator for endpoint-local work.
- **Endpoint item state**: durable per-action endpoint progress/retry state inside an endpoint
  batch.
- **Source proof sidecar**: durable endpoint artifact proving source content/payload evidence for a
  planned action.
- **Terminal endpoint result**: completed or failed result artifact written by an endpoint.

## 4. Functional requirements

### FR-001 - Named job definitions

The system shall allow users to define named synchronization profiles.

### FR-002 - Multiple folder pairs

A profile shall support multiple folder pairs.

### FR-003 - Folder pair mapping

Each folder pair shall map exactly one left root to exactly one right root.

### FR-004 - Active folder pairs and per-run Skip

Every folder pair listed in a saved job shall be active. The user shall be able to choose **Skip**
for a folder pair in Review to exclude it from the current run without changing the saved job.

### FR-005 - Folder pair display

The UI shall present folder pairs clearly enough for review and operator trust.

### FR-006 - Synchronization modes

The system shall support one-way left-to-right, one-way right-to-left, and reviewed two-way
synchronization. Two-way synchronization uses the per-pair verified baseline described in FR-009.
The separate deep-verification workflow checks file contents.

### FR-007 - Copy left-to-right behavior

Left-to-right mode shall use the left version and apply changes on the right by default, including
proposed removals of right-only files. Operators may select the opposite direction in Review
to copy a right-only file back.

### FR-007A - One-way mirror behavior

Each saved one-way job shall compare file and directory paths for each
pair. The plan shall list the destination-only files and directories proposed for removal. **Run** in Review
shall approve the included actions. The receiving endpoint shall use the Recycle Bin when available and permanently
delete approved files when recycling is unavailable. Approved directory removals shall be nonrecursive.

### FR-008 - One-way right-to-left behavior

Right-to-left mode shall use the right version and apply changes on the left by default.
It shall enforce the same approval, path, capacity, checksum, and recovery rules as
left-to-right. Review shall propose removal of left-only items and allow the operator to copy
them back by choosing left-to-right.

### FR-009 - Two-way baseline requirement

Two-way sync shall capture complete endpoint inventories for a named job and its stable folder
pair. Review shall require explicit resolution when the available evidence cannot determine a
direction. For two versions of the same file, Review may compare both checksums with the latest
applicable verified one-way copy for that pair and path.
Verified one-way copies shall retain the observed volume and directory IDs of both configured
folders when available. With a matching pair of folder IDs, confirmed absence on one side,
and an unchanged surviving copy, Review shall propose a file removal for approval.
Subsequent runs shall compare each side to its recorded state, expose conflicts and removals, and
advance the baseline only after verified settlement. The Orchestrator shall preserve the start
time of the selection scan and derive the next baseline from the reviewed inventories and verified
action results. Completion shall check the identity of each root without scanning its contents again.
Unchanged and explicitly skipped items retain the per-side observations used in Review.
Switching from Fast to Checksum shall start a fresh content comparison for equal-size counterparts.
The prior metadata remains applicable to missing and differently sized counterparts.
Unavailable or unreadable storage shall block
the affected two-way run.

### FR-010 - Compare modes

Fast shall compare relative path, file size and modified timestamp only. Preparation, Refresh,
direction changes and history comparisons shall neither request content reads nor use available
hashes to classify Fast differences. A different timestamp shall remain visible in Review.
One-way and two-way Checksum shall hash only same-path, same-size counterparts and omit
matching content regardless of modification times.
When a counterpart is absent or its size differs, both modes shall use size and modification time
against recorded history. Neither preparation nor execution shall hash a file solely to remove it.

### FR-011 - Verification modes

The receiving endpoint shall verify every transferred file by checksum before finalization.
In Jobs, `Run` shall prepare every listed pair using Fast comparison. `Run with deep verify`
shall prepare every listed pair using Checksum comparison.

### FR-012 - Preflight stage

Preflight shall validate profile shape, root accessibility where practical, endpoint configuration,
and destination-space proof when a plan is supplied.

### FR-013 - Compare stage

Compare shall produce a diff from manifests without mutating source or destination roots.

### FR-014 - Sync plan generation

Plan generation shall produce first-class JSON plan artifacts.

### FR-015 - Action reasons

Plan actions shall carry reasons sufficient for UI review and reports.

### FR-016 - Plan review stage

Operators shall review generated actions before execution.

### FR-017 - Plan filtering

The UI should support filtering and grouping to make large plans reviewable.

### FR-018 - Plan editing

Plan review may allow skipping or approving actions, but edits must remain explicit and auditable.

### FR-019 - Rename incoming file

Rename-incoming/keep-both behavior is future work and must be explicit when implemented.

### FR-020 - Sync execution stage

Approved execution shall be initiated and authorized by the orchestrator service for service-host
runs. After plan approval, the orchestrator shall durably dispatch the signed endpoint work buckets
needed for the approved run so endpoints can continue local execution without the orchestrator
remaining live.

### FR-021 - Plan revalidation

Execution shall revalidate safety-affecting plan state before mutating destinations.
Approval applies to the exact reviewed plan revision and action choices. A suspicious-batch
override applies to the findings reviewed for that revision. The Orchestrator shall dispatch
from an approved snapshot and require a new review if the revision or overridden findings
change. Every approved overwrite requires the plan-time destination size and timestamp,
which execution must recheck before replacement.

### FR-022 - Safe copy

Copy actions shall use streaming operations and shall preserve enough metadata for verification and
reporting.

### FR-023 - Temporary and staged files

Destination payloads shall stage safely before finalization and use AegisSync-reserved staged names.

### FR-024 - Quarantine

Quarantine behavior is future work and must preserve traceability when implemented.

### FR-025 - Delete safety

Deletion shall never be default behavior and shall require explicit approved actions.

### FR-026 - Verification stage

Verification shall prove content correctness, not merely file existence or copy completion.

### FR-027 - Local endpoint verification

Endpoint services shall perform endpoint-local hashing/verification where practical.

### FR-028 - Modified/new file verification

Modified and new files shall be checksum-verified by default.

### FR-029 - Run with deep verify

The selected comparison shall apply to the current run and its Review refreshes without changing
the saved job. Neither action shall mutate either side during preparation or plan review. If the
checksum review produces actions, the operator may approve and run the resulting normal sync plan.

### FR-030 - Checksum mismatch reporting

Checksum mismatches shall be reported with enough detail to diagnose the file and operation.

### FR-031 - Final report

Each run shall produce a final report covering planned, copied, verified, finalized, skipped, and
failed work.

### FR-032 - Report formats

Reports should be available as human-readable Markdown/HTML and machine-readable JSON where useful.

### FR-033 - Manifest persistence

Manifests should be JSON Lines where practical and inspectable by humans.

### FR-034 - Endpoint service roots

Each endpoint service shall own one local endpoint-work root. The orchestrator shall address
endpoint roots by endpoint id.

### FR-035 - Endpoint operations

Endpoint services shall support local file stats, enumeration, hashing, source proof, destination
verification, finalization, progress, per-item state, source proof sidecars, and terminal result
artifacts.

### FR-036 - Endpoint trust and optional path restrictions

Each endpoint service shall accept work only from its configured trusted orchestrator. Optional
restricted-path policy shall constrain local source, payload, and destination access when enabled.

### FR-037 - Changed-during-read detection

Source proof shall detect source changes during read where practical and avoid false success.

### FR-038 - Error handling

Per-file errors shall be recorded without unnecessarily aborting the whole job when safe.

### FR-039 - Repair plan

Repair planning is future work and shall be based on verified failure evidence.

### FR-040 - Orchestrator service

The orchestrator service shall own approved job execution and durable job state independently of the
UI process.

Grouped submissions shall be admitted atomically. Retrying the same request identity and reviewed
content shall return the same accepted group. Each admitted child shall retain its own outcome.

### FR-041 - UI-to-service control

The UI shall communicate with the orchestrator over the configured control surface and shall not
perform backend execution directly.

Every GUI operator admitted by the workstation's Windows control policy may submit, stop, clear,
and edit jobs, including jobs created by another operator. Plan approval, endpoint trust, and
previewed cleanup rules apply to every operator. The Windows named pipe enforces the configured
operator entitlement. Shared deployment verification requires separate operator and service accounts.

### FR-042 - Destination-volume staging

Destination payloads should stage on the same volume as the final destination.

### FR-043 - Source hash during transfer

When source-side endpoint work reads a source file for transfer/proof, it shall compute source hash
evidence where practical. If an approved preparation checksum already exists for the copied source
file, execution may reuse that checksum as source proof instead of hashing the source file again.

### FR-044 - Endpoint-work request protocol

The orchestrator shall publish signed endpoint-work requests only after required operation metadata
is known. Endpoints shall process only valid signed requests addressed to their endpoint id. For an
approved execution bucket, the orchestrator shall publish both source-side and destination-side work
up front; destination work shall wait for matching source proof/payload instead of requiring the
orchestrator to be live after source staging completes.

### FR-045 - Endpoint verification and finalization

Endpoint services shall verify staged payload checksums locally and recheck destination preconditions
before finalization.

### FR-045A - Endpoint-owned execution batches

The orchestrator shall submit approved endpoint work in batches rather than as one-file
micromanagement. Endpoint services shall own local ordering and resource scheduling inside an
approved batch while the orchestrator remains responsible for policy, safety gates, progress
aggregation, and terminal reconciliation.

### FR-045B - Autonomous endpoint bucket recovery

Endpoint services shall recover valid signed claimed work after process restart. Completed rows
shall remain completed. Process-down recovery shall not count as a per-row failure attempt.
Retryable copy and verification failures have three total attempts per row. A repeatable
pin or volume lookup failure before publication shall leave independent rows runnable.
If storage goes offline before publication, either endpoint shall record the affected
row's next retry, preserve its remaining attempts and continue independent work.
An outage alone shall neither start a file-lock wait nor renew an existing one.
An unresolved destination rename must be reconciled before another attempt is charged.
Mirror validates each mutation once and rejects changed or unsafe preconditions immediately. Interrupted changes
require journal reconciliation. Malformed, untrusted, wrong-endpoint, wrong-policy, or unsafe claimed work shall fail
closed.

Each endpoint shall defer locked files while independent operations proceed. Report
waiting paths immediately and include candidate local applications and process IDs
when available. The minimum per file defaults to ten minutes within its endpoint batch.
Use a separate minimum for transfer records (default two minutes). Enforce the earlier
deadline when both affect one row. Allow zero for either minimum.
When other work ends, expire each unresolved wait at its deadline or immediately if
already due. Fail the affected row or block the affected scan pair. The expired action
shall never access the file again, even after restart.

For an ordinary Mirror source, a missing, inaccessible or non-directory root shall end
the check without authorizing destination changes. Preserve two-way evidence of an
approved missing root. While a root lock prevents work, publish an advancing wait
notice. Retire it when access returns or the operation settles. Restart shall preserve
the original deadline.

### FR-046 - Failed staged files

Failed destination payloads shall be preserved or recorded in structured failed evidence areas where
safe.

### FR-047 - Job-level resume

Jobs shall be resumable at job level after service restart.

Pause shall interrupt active copy and verification when the endpoint receives the request. New
file operations wait for Resume. A pause intent survives service restart and stays pending until
the affected workers acknowledge it. See [operator pause and resume](AegisSync-ResumeRecoveryDesign.md#operator-pause-and-resume).

### FR-048 - Persistent action state

Action state transitions shall be durable and inspectable.

### FR-049 - Bounded remote write access

The orchestrator shall write only endpoint-work artifacts and staged payloads required for approved
work. Endpoints shall not expose arbitrary remote command execution.

### FR-050 - Ransomware propagation guard

Suspicious mass-change plans shall be blocked or escalated before execution, including scheduled
runs when scheduling exists.

### FR-051 - Failed submission durability

Unreadable or unsafe submit claims shall move to durable failed-submission records instead of
remaining active work.

### FR-052 - Live progress and ETA

The Orchestrator shall expose live progress and a cautious ETA based on actual work and compatible
observations from normal runs. Aggregate and paged row reads must use bounded projections. Adaptive
timing must avoid extra payload reads and schedule learning during normal copy and verification.

### FR-053 - Setup-data cleanup

Setup cleanup shall be previewed, explicit, conservative, and limited to owned artifacts.
Unreadable work records shall block cleanup. The operator shall be able to inspect current
work, recovery and spool observations without requesting deletion or approving a run.

## 5. GUI requirements

- GUI-001: Manage named jobs/profiles.
- GUI-002: Manage folder pairs.
- GUI-003: Start compare/preparation flows.
- GUI-004: Present a reviewable plan grid.
- GUI-005: Show action summaries.
- GUI-006: Allow explicit action approval/skipping where supported.
- GUI-007: Start approved runs through the orchestrator.
- GUI-008: Show progress and verification state.
- GUI-009: Open reports.
- GUI-010: Warn on dangerous actions.
- GUI-011: Show orchestrator service status and endpoint root map.
- GUI-012: Preview and clear setup data.
- GUI-013: Configure service/UI runtime settings.

Clear setup requires confirmation of the current preview for the selected areas. Accepted
pending work, active runs, and active wizard tasks block cleanup. The Orchestrator records the
scope and outcome of each confirmed cleanup.

## 6. CLI requirements

The CLI shall support scan, inspect-file, compare, plan, profile, preflight, verify, execute,
report, submit, status, maintenance check, maintenance preview and pairing-key generation commands. Removed compatibility commands shall
not be documented or reintroduced.

## 7. Non-functional requirements

- Use streaming file operations.
- Use cancellation tokens for long-running work.
- Prefer inspectable artifacts.
- Preserve Clean/Layered Architecture and MVVM boundaries.
- Keep tests focused on safety and contracts.
- Do not downgrade target frameworks to satisfy local environment constraints.

## 8. Data requirements

- Profiles, plans, jobs, endpoint-work artifacts, and reports shall carry schema/version information
  where useful.
- Safety-affecting unknown values shall fail closed.
- Reports shall preserve enough information for audit and troubleshooting.

## 9. Safety requirements

- SR-001: A write shall target the receiver for its approved action. The job direction supplies
  the default receiver and Review may override it with evidence from both endpoints.
- SR-002: Endpoint services shall reject work that is not authorized by the configured trusted
  orchestrator.
- SR-003: Copy completion shall not be treated as verification.
- SR-004: Destination finalization shall require checksum match.
- SR-005: Destructive operations shall require explicit approved actions.
- SR-006: Suspicious mass-change plans shall be blocked or escalated.
- SR-007: Endpoint services shall not verify or finalize staged payloads unless the work is
  authorized by a valid signed endpoint-work request.

## 10. Initial acceptance criteria

- Local CLI scan/plan/execute/report path works.
- Service topology starts as Orchestrator + Endpoint firebird + Endpoint aegis.
- WPF can connect to orchestrator `/health`.
- Endpoint-work artifacts are signed, claimed, progressed, and completed/failed durably.
- Destination finalization is blocked when checksum verification fails.
- Setup cleanup preview excludes source/destination roots.
