# AegisSync Business Rules

## Workflow rules

### BR-WORKFLOW-001 - Staged workflow

AegisSync workflow is preflight, compare, plan review, sync execution, endpoint verification, and
report.

### BR-WORKFLOW-002 - No compare-and-copy shortcut

The system must not skip plan generation/review for normal sync execution.

### BR-WORKFLOW-003 - Reports complete the run

A run is not complete from the operator perspective until a report is available.

## Profile and folder-pair rules

### BR-PROFILE-001 - Profiles group folder pairs

Profiles collect the folder pairs and policy settings for a named job.

### BR-FOLDERPAIR-001 - Folder pairs are one-to-one mappings

Each folder pair maps one left root to one right root.

### BR-FOLDERPAIR-002 - Every listed folder pair is active

Each new run prepares every folder pair listed in the job. Choosing **Skip** for a pair in
Review excludes its actions from that run only. Removing the pair from the saved job excludes
it from future runs. A legacy `isEnabled` value cannot suppress a listed pair. Reading the
definition does not rewrite it or add actions to any previous approval.

### BR-FOLDERPAIR-003 - Internal model uses left/right terminology

The internal model uses left/right terminology independent of machine names.

## Compare and verification rules

### BR-COMPARE-001 - Fast compare definition

Fast compares files at the same relative path using only file size and modified timestamp.
Both values must match. Available checksums cannot override either result.

### BR-COMPARE-002 - No filesize-only compare mode

Filesize-only compare is not an accepted compare mode.

### BR-COMPARE-003 - Checksum compare definition

Checksum compare uses file sizes and content hashes. Across sync types, Review omits counterparts
with matching sizes and comparable content hashes. Their modification times may differ.

### BR-COMPARE-004 - Fast comparison uses metadata

Fast preparation, Refresh and Review direction changes use metadata only in one-way and
two-way jobs. Compare changes against earlier verified copies using size and modification
time. Changing a direction must preserve unrelated timestamp differences. Every transfer,
including an overwrite, requires verified content proof.

### BR-COMPARE-005 - Checksum preparation hashes only decision-relevant counterparts

One-way and two-way Checksum preparation hash only files with the same relative path and
size on both sides, regardless of timestamp. For missing or differently sized counterparts,
compare each survivor with its recorded size and modification time. A copy without a comparison
digest produces its SHA-256 while staging. A file removal requires no content read.

### BR-VERIFY-001 - Verification is separate from compare

Compare decides what appears different. Verification proves copied or existing content.

### BR-VERIFY-002 - Default verification scope

Default verification covers modified and new files.

### BR-VERIFY-003 - Run with deep verify scope

In Jobs, Run selects Fast and Run with deep verify selects Checksum for all pairs in the job.
Refresh keeps the current run's mode. Both choices require the same review, approval and
transfer verification. The saved profile's comparison field does not govern these desktop actions.

### BR-VERIFY-004 - Copied payloads require source and destination proof

Every copied file requires source-side checksum proof and destination-local staged-payload checksum
verification. Source-side checksum proof is produced exactly once for the copied payload: execution
reuses an approved preparation checksum when one exists for that source file, otherwise the source
endpoint hashes while staging. The destination endpoint always verifies the staged payload locally
before finalization.

An accepted result must identify the approved operation, endpoints, direction, action, relative
path, translated staging and final paths, file size and SHA-256 algorithm. Require 64 hexadecimal
digits and compare the verified destination digest with the approved source digest or the
matching source handoff. Matching values supplied solely by a receiver are insufficient.
Use these rules for live results, saved items, restart and two-way settlement. Proof checks
never require opening the old overwrite target, a deletion candidate or a file in Fast Review.

Only a settled, verified result can advance a two-way baseline. If transfer evidence is incomplete
or contradictory after every writer has stopped, publish `Unverified` immediately. Preserve the
reason and the last known baseline. Do not retry file operations to reconstruct proof.

## Plan rules

### BR-PLAN-001 - Sync plans are first-class artifacts

Plans are durable, inspectable JSON artifacts.

### BR-PLAN-002 - Plan actions require reasons

Plan actions carry reasons that can be shown in UI and reports.

### BR-PLAN-003 - Execution uses approved actions only

Execution must not run actions that were not approved.

### BR-PLAN-004 - Safe plan editing

Plan review edits must be explicit and auditable.

### BR-PLAN-005 - Destructive actions are first-class

Destructive actions require first-class plan actions and approval.

## One-way sync rules

### BR-ONEWAY-001 - Left-to-right default

Left-to-right uses the left version and directs the default changes to the right.

### BR-ONEWAY-002 - Right-to-left default

Right-to-left uses the right version by default. AEGIS reads the right side and FIREBIRD applies
approved changes on the left.

### BR-ONEWAY-003 - One-way Review proposes removals on the receiving side

Left-to-right proposes removal of right-only items. Right-to-left proposes removal of left-only
items. Choosing the opposite direction on a removal row copies the item back.

### BR-ONEWAY-004 - Explicit direction overrides in Review

The saved direction supplies the default for unselected items. Review can select the opposite
direction or use the verified two-way baseline comparison for selected items. Each resulting
write targets its reviewed receiver and requires approval.

### BR-ONEWAY-005 - Mirror cleanup is explicit

One-way jobs plan destination-only removals using complete source and destination inventories.
The operator can skip an entry before approving the included actions with **Run** in Review.
Mirror preserves the parents of a retained destination-only item. Both comparison modes use the
removal checks in [SR-FILE-006](AegisSync-SafetyRequirements.md#sr-file-006---destructive-operations-are-explicit).

## Two-way sync rules

### BR-TWOWAY-001 - Two-way requires baseline state

Two-way sync uses a versioned per-side baseline bound to a named job, folder pair, and endpoint
storage. The first comparison captures both sides and requires a decision on differing files.

### BR-TWOWAY-002 - No naive two-way sync

Two-way sync must not be implemented as two one-way runs.

### BR-TWOWAY-003 - Conflicts are explicit

Conflicts are explicit in the combined Review. Every conflict requires a valid direction or a
manual correction followed by Refresh in Review before execution. A direction from a missing side approves
an explicit removal of the counterpart. A proposed deletion can be changed to a copy back.

### BR-TWOWAY-004 - Baseline updates only after verified success

The Orchestrator publishes a new generation only when the approved pair settles with verified
endpoint evidence. It applies finalized copies, removals and directory changes to the selection
inventories. It retains each side's original observations for other items, so a later comparison
can detect edits during Review or execution. Failed or cancelled runs retain the previous generation.
A missing reachable configured directory can be removed or recreated through reviewed actions
while the pair remains saved.

## Job and service rules

### BR-JOB-001 - Approved plans create durable jobs

Approved plans create durable job records.

### BR-JOB-002 - Jobs can span long periods

Jobs may run longer than one UI session.

### BR-JOB-003 - Job-level resume

Jobs can resume from durable state after service restart.

### BR-SERVICE-001 - UI controls, services execute

The UI controls and observes. Services execute.

### BR-SERVICE-002 - Orchestrator service owns execution policy and dispatch

The orchestrator service owns approved job policy, safety gates, upfront endpoint bucket dispatch,
recovery/reconciliation, progress aggregation, and reports.

### BR-SERVICE-003 - Endpoint service owns local endpoint work

Endpoint services own trusted-orchestrator authorization, optional restricted-path policy, local
stats, enumeration, hashing, source proof, destination verification, finalization, and endpoint
result artifacts.

### BR-SERVICE-004 - Endpoint service does not decide sync policy

Endpoint services execute approved local work; they do not choose sync policy.

### BR-SERVICE-005 - Automation obeys safety gates

Automation must obey the same safety gates as interactive runs.

### BR-SERVICE-006 - Endpoint execution batches are endpoint-owned

The orchestrator submits approved work in endpoint action batches, such as the actions for a
folder pair. For approved execution, it submits the needed signed source and destination buckets up
front. Endpoints own local ordering, resource scheduling, source proof production, destination
proof waiting, verification/finalization, and restart recovery inside those approved batches. The
orchestrator observes progress and reconciles durable endpoint evidence; it must not micromanage
copied files one at a time.

### BR-SERVICE-007 - Process restart is not row failure

Endpoint, orchestrator, or UI process restart does not by itself count as a row processing failure.
Valid signed claimed work is recovered. Real row processing failures retry twice, for three total
attempts, before the row becomes failed.

Sharing and byte-range locks leave the ordinary attempt count unchanged. Each endpoint
uses the configured minimum per locked file (default ten minutes) and continues independent work in the signed
batch. Once that work ends, only unresolved items whose waits have expired fail. Neither
a different batch nor the availability of the Orchestrator extends this interval.

## Staging and finalization rules

### BR-STAGE-001 - Large payloads stage on destination volume

Large payloads should stage on the same volume as the final destination.

### BR-STAGE-002 - Staged names are not final names

Staged names are reserved implementation names, not user-visible final names.

### BR-STAGE-003 - Endpoint-work requests authorize work

Endpoint-work requests are the signed declaration that endpoint-local work is approved and addressed
to a specific endpoint id.

### BR-ENDPOINT-001 - Endpoint verifies before finalization

The endpoint verifies staged payloads locally before finalization.

### BR-ENDPOINT-002 - Endpoint writes result artifacts

Endpoint services write durable completed or failed result artifacts.

## Deletion, quarantine, and rename rules

### BR-DELETE-001 - Deletion requires prior approval

The approved plan determines which destination-only items the receiving endpoint removes.

### BR-DELETE-002 - Deletion requires explicit action or configuration

At first submission the saved job and enabled pair must still match the reviewed direction,
endpoint roles and roots. A changed definition requires fresh Review. Retrying a
committed receipt retains its original authority.

Deletion requires an approved action for the specific destination-only path. The receiving
endpoint prefers the Recycle Bin and permanently deletes an approved file when recycling is
unavailable. The report records the disposal outcome.

### BR-DAMAGE-001 - Suspicious mass changes are escalated

Suspicious mass changes are blocked or escalated before execution.

### BR-QUARANTINE-001 - Quarantine preserves traceability

Quarantine must preserve traceability when implemented.

### BR-RENAME-001 - Keep-both semantics must be explicit

Keep-both or rename-incoming behavior must be explicit when implemented.

## Artifact rules

### BR-ARTIFACT-001 - Artifacts are inspectable

Artifacts should be inspectable JSON, JSON Lines, Markdown, or HTML.

### BR-ARTIFACT-002 - Artifact formats need care

Format changes need documentation and tests.

### BR-ARTIFACT-003 - Reports include both summary and detail

Reports include enough summary and detail for audit.

### BR-ARTIFACT-004 - Failed submissions are not active work

Failed submit claims are durable evidence, not active pending work.

### BR-ARTIFACT-005 - Setup cleanup is explicit and scoped

Setup cleanup is previewed, explicit, and scoped to owned artifacts.
