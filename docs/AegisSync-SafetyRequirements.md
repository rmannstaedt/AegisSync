# AegisSync Safety Requirements

## File safety

### SR-FILE-001 - Write only to the approved receiver

The saved direction supplies the default receiver. Review may select either receiver for
an item. Direction overrides require evidence from both endpoints and reserve both roots.

Admission checks resolved destination parents and the staging root against the other sync
roots. On Windows, the mutating process also pins and checks the path components it uses for
payload writes. Reparse-point redirects in these write paths are rejected in both the default
and restricted endpoint modes. The optional allowlist can further constrain the trees in scope.
For long payload paths, the native Windows file calls use extended-length syntax after the ordinary
path checks. The same component and file-identity checks apply through staging and finalization.

### SR-FILE-002 - No silent deletion

Deletion requires approval of the specific planned removal before execution.

### SR-FILE-003 - Source changes invalidate trust

If source metadata or checksum proof changes during read, the affected operation must not report
success.

### SR-FILE-004 - No direct blind overwrite

Destination updates must follow approved plan policy and required verification/finalization steps.

### SR-FILE-005 - Per-file errors are recorded

Per-file errors must be recorded with enough detail for reports and troubleshooting.

Comparison and planning require a complete scan manifest with consistent file and error counts.
A scan error prevents planning the affected pair. Its diagnosis remains in the scan evidence
and the preparation result. Independently prepared pairs may still advance to review.

### SR-FILE-006 - Destructive operations are explicit

Deletes, overwrites, replacements, and quarantines must be explicit approved actions.

For a mirror or two-way removal, the reviewed revision binds direction, the exact destination-only paths,
file size, modified timestamp and removal verification policy. Both Fast and Checksum approve a path
with those metadata values. A content change that preserves both values can be removed. Neither mode
requests a checksum solely for deletion. Every removal plan exposes its safety findings in Review.
The same **Run** action approves the included removals and their findings. A missing, incomplete,
or unreadable source inventory cannot authorize removals. The source endpoint checks the reviewed source paths
again before the receiving endpoint receives signed mirror work.

The receiving endpoint pins destination parents, checks the reviewed metadata, records the current
file identity in its intent and moves that same file into an
endpoint-owned holding path on the same volume before disposal. The Recycle Bin can accept eligible
files under that endpoint's Windows account. The permanent fallback operates on the verified held object.
Directory removal uses the filesystem's empty-directory check. It cannot remove unreviewed contents.

Two-way Review records both endpoint roots and the receiver for each approved change. A missing
directory counts as absence only after the assigned endpoint confirms its volume or share is
reachable. A replaced volume, root identity change, name collision, or incomplete inventory
blocks planning or execution. In a delete-versus-edit conflict, selecting the missing version
explicitly proposes a deletion. Changing a deletion to a copy back preserves its containing folders.
For a deletion inferred from a verified one-way copy, Review requires both configured folders
to retain the volume and directory IDs observed during that verified copy. It compares the
survivor's size and modification time with the recorded version. A mismatch requires a decision.
The original completion evidence must corroborate the published actions, including both
folder identities. For legacy jobs without that evidence, require a matching replay of
the action journal. Missing or contradictory proof requires an explicit choice.
The same-volume holding, verified disposal, and empty-directory protections apply in both directions.
Suspicious copy and overwrite patterns are assessed for the whole plan and for each receiving
endpoint when a pair writes in both directions.

## Verification safety

### SR-VERIFY-001 - Copy completion is not verification

Copy completion alone must not be treated as success.

### SR-VERIFY-002 - Default checksum verification

Modified and new files must be checksum-verified by default.

### SR-VERIFY-003 - No finalization without checksum match

Destination finalization must be blocked unless destination-local checksum verification succeeds.

### SR-VERIFY-004 - Run with deep verify is explicit

Run with deep verify must be an explicit operator action or configuration. It may override compare
settings to checksum for preparation, but destination mutation still requires the normal generated
plan, operator review, approval, and execution safety gates.

### SR-VERIFY-005 - No-verification mode is non-default

Any no-verification diagnostic path must remain non-default and clearly labeled.

## Staging safety

### SR-STAGE-001 - Stage before finalization

Large destination payloads should stage before finalization.

### SR-STAGE-002 - Destination-volume staging

Large payloads should stage on the same volume as the final destination.
In either direction the capacity and write-path checks use the receiving root. A configured
per-endpoint staging root applies when that endpoint receives the payload.

For independently scheduled source and destination batches, admission reserves the full incoming
payload demand on each destination volume plus the configured free-space buffer. A batch can
stage ahead of checksum verification and finalization. Admission cannot credit old destination
bytes being released during that batch.

### SR-STAGE-003 - Reserved staged suffix

AegisSync staged names must use reserved names/suffixes such as `.aegissync-part`; plain `.part`
semantics must not be trusted.

### SR-STAGE-004 - No endpoint processing without signed work

Endpoint services must not process endpoint-local work unless a valid signed endpoint-work request is
present and addressed to that endpoint id.

### SR-STAGE-005 - Payload complete before finalization

Destination endpoint finalization must not begin until the staged payload copy is complete and
closed. A published source proof hands the closed payload to the receiver. On restart
the source must reconcile the proof before staging again, including when the stage is absent.

### SR-STAGE-006 - Durable endpoint-work publication

Endpoint-work requests, progress, activity, per-item state, source proof sidecars, completed
results, and failed results should be written durably and inspectably.

### SR-STAGE-007 - Failed payloads are preserved or recorded

Failed destination payloads must be preserved or recorded in a structured failed area where safe.

### SR-STAGE-008 - Cleanup is conservative

Cleanup must be explicit, previewed, reportable, and scoped to owned artifacts.

## Endpoint safety

### SR-ENDPOINT-001 - No arbitrary remote execution

Endpoint services must not support arbitrary remote command execution.

### SR-ENDPOINT-002 - Trusted endpoint authorization

Endpoint services must verify trusted-orchestrator authorization before any local endpoint
operation. The endpoint id in the signed request must match the local endpoint.

### SR-ENDPOINT-003 - Endpoint does not decide sync policy

Endpoint services verify and perform approved local operations. They do not decide which sync
actions are allowed.

### SR-ENDPOINT-004 - Finalization revalidates destination preconditions

Destination endpoint work must revalidate destination preconditions immediately before
finalization. An overwrite requires both the planned destination size and the planned
destination modification timestamp.

The Windows commit checks the staged and prior destination objects through handles before moving
them. It retains the prior object as same-volume evidence and uses a no-replace rename when
installing the verified stage. A file that appears at the destination during commit must be
preserved. Ambiguous replacement evidence stays available for inspection.

### SR-ENDPOINT-005 - Result artifacts are durable

Completed and failed endpoint result artifacts must be durable and inspectable.

### SR-ENDPOINT-006 - Autonomous endpoint recovery preserves safety gates

Endpoint restart recovery must revalidate trusted-orchestrator authorization, endpoint id, operation
kind, path policy, staged payload expectations, and destination preconditions before endpoint-local
I/O or finalization. Recovery must not process malformed, untrusted, wrong-endpoint, wrong-policy,
or unsafe claimed work.

## Job safety

### SR-JOB-001 - Durable approved jobs

Approved runs must create durable job records.

One Orchestrator and each endpoint may each serve only one active job at a time. Multiple pairs
and independent file operations within the same launch may proceed concurrently. Preserve
reservations while a writer may remain active, including after partial delivery, a lost reply,
unreadable progress or a restart. A terminal action alone cannot release another writer.

### SR-JOB-002 - Persist action state

Action state transitions must be persisted.

### SR-JOB-003 - Resume does not repeat finalized actions unnecessarily

Restart recovery should not repeat actions already finalized successfully.

### SR-JOB-004 - Interrupted transfers can be redone

Interrupted individual transfers may be redone from the beginning.

Each interruption has its own recovery limit fixed at job approval. The default is 24 hours and
zero disables automatic recovery. Exclude operator pauses. Only actual work resuming separates
interruptions. Desktop absence has no effect on a submitted run or a completed result. Each endpoint
must enforce the original deadline even while offline. After expiry only stored evidence can
settle the operation. See the [recovery design](AegisSync-ResumeRecoveryDesign.md#7-automatic-recovery-after-interruption).

### SR-JOB-004A - Process-down recovery is not a row failure attempt

Endpoint, orchestrator, UI, or host process restart must not by itself count as a per-row processing
failure. Real row processing failures may retry twice, for three total attempts, before the row is
marked failed.

Count returned and thrown failures of repeatable precommit payload access alike. Storage
outages, contention and interrupted work consume no attempts. A blocked proof or rename
record must identify that record and leave unrelated rows runnable. A prior payload deadline
still applies. Reconcile ambiguous finalization from saved evidence before any replay.

An endpoint must settle an expired file lock from stored evidence only, including after
restart. No access to that file is permitted for the expired action, including diagnostics,
cleanup, hashing and replacement. Any new sync requires its own authorization. An incomplete
inventory cannot authorize changes. A busy job record cannot release a reservation.

### SR-JOB-005 - Cancellation and interruption are explicit

Cancellation and interruption states must be explicit in durable state and reports.

An endpoint reconciles a pending destination commit before it marks the affected item cancelled.
Cancellation stops further copies and finalizations, while permitting reconciliation or rollback
of a previously started replacement.

### SR-JOB-006 - Suspicious propagation guard

Suspicious mass-change plans must be blocked or escalated before execution, including scheduled jobs
when scheduling exists.

### SR-JOB-007 - Safety-sensitive artifacts fail closed

Unknown or invalid safety-affecting artifact values must be rejected rather than silently defaulted.

A completion revision identifies one reviewed plan, terminal action snapshot and decision.
Recovery must check the same evidence before republishing that revision. Disputed evidence
must never authorize a new transfer, a baseline advance or an inferred deletion.

### SR-JOB-008 - Failed submission claims are durable and inactive

Failed orchestrator submit claims must move to durable failed-submission evidence instead of
remaining active `.processing.json` claims.

## UI safety

### SR-UI-001 - UI does not execute long-running backend work

The UI must control and observe only.

### SR-UI-002 - Dangerous actions require warnings

Dangerous actions must be visible and warned before execution.

### SR-UI-003 - Plan review before execution

The UI must present plan review before starting service-owned execution.

### SR-UI-004 - Verification state is visible

The UI must show verification/finalization state rather than only copy state.

### SR-UI-005 - Suspicious batch warnings are visible

Suspicious batch warnings must be visible and require explicit escalation/approval.

## Operational safety

### SR-OPS-001 - Do not downgrade target frameworks to pass local build

If the required SDK is unavailable, report the blocker instead of retargeting.

### SR-OPS-002 - Preserve user work

Do not revert or delete user work unless explicitly requested.

### SR-OPS-003 - Destructive commands require approval

Broad deletes, resets, cleans, and similar destructive actions require explicit approval.

### SR-OPS-004 - Generated output is not source

Do not edit generated build output as source.

### SR-OPS-005 - Setup-data cleanup is previewed and conservative

Setup cleanup must preview the exact owned areas and must not remove source or destination roots.

The Orchestrator must serialize cleanup with admission and claims and check for accepted and active
work. Deletion requires a current preview revision. Cleanup must check ownership, scope, and entry
identity before removing entries and preserve an inspectable outcome if cleanup stops partway.
On Windows, verify volume and object identity and remove through the checked handle. Reject
replacement objects even when size, timestamps and attributes match the preview.
Unreadable job or task records must block preview and confirmation. A maintenance snapshot is
advisory and cannot substitute for these checks.
