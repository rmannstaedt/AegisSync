# AegisSync Business Rules

Business rules describe what AegisSync means as a product and workflow. They are not implementation details,
although implementation and tests should preserve them.

## Workflow rules

### BR-WORKFLOW-001 — Staged workflow

AegisSync synchronization follows this staged workflow:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

### BR-WORKFLOW-002 — No compare-and-copy shortcut

AegisSync must not collapse compare and execution into a single hidden operation.

### BR-WORKFLOW-003 — Reports complete the run

A run is not complete until it has produced durable result information that can be inspected later.

## Profile and folder-pair rules

### BR-PROFILE-001 — Profiles group folder pairs

A sync profile is a saved configuration containing zero or more folder pairs and related settings.

### BR-FOLDERPAIR-001 — Folder pairs are one-to-one mappings

Each folder pair maps one left-side root to one right-side root.

### BR-FOLDERPAIR-002 — Folder pairs can be enabled or disabled

A disabled folder pair is ignored by compare, plan, execution, and report stages unless explicitly
included by a diagnostic command.

### BR-FOLDERPAIR-003 — Internal model uses left/right terminology

The internal model uses `Left` and `Right`. UI labels may use source/destination where a one-way
direction is explicit.

## Compare and verification rules

### BR-COMPARE-001 — Fast compare definition

Fast compare uses relative path, file size, and modified timestamp.

### BR-COMPARE-002 — No filesize-only compare mode

AegisSync must not offer filesize-only compare as a synchronization decision mode.

### BR-COMPARE-003 — Checksum compare definition

Checksum compare uses relative path, file size, and content checksum.

### BR-VERIFY-001 — Verification is separate from compare

Compare mode determines how differences are found. Verification mode determines how synchronized results
are proven.

### BR-VERIFY-002 — Default verification scope

The default verification mode verifies files created or modified by the sync run.

### BR-VERIFY-003 — Deep verification scope

Deep verification hashes all files in enabled folder pairs and is intentionally slower.

## Plan rules

### BR-PLAN-001 — Sync plans are first-class artifacts

A sync plan is a durable, reviewable artifact containing proposed actions and reasons.

### BR-PLAN-002 — Plan actions require reasons

Each plan action must include a reason explaining why it was proposed.

### BR-PLAN-003 — Execution uses approved actions only

Execution uses the approved plan. It must not silently invent a different plan during execution.

### BR-PLAN-004 — Safe plan editing

The user may edit a plan only within safe limits such as approve, skip, quarantine, rename incoming,
or leave conflict unresolved.

### BR-PLAN-005 — Destructive actions are first-class

Deletes, overwrites, replacements, and quarantine moves are valid only as explicit plan actions with
reasons. They must be counted in summaries and preserved in reports.

## One-way sync rules

### BR-ONEWAY-001 — Left-to-right authority

In copy and mirror left-to-right modes, the left side is authoritative.

### BR-ONEWAY-002 — Right-to-left authority

In one-way right-to-left mode, the right side is authoritative.

### BR-ONEWAY-003 — Copy/update does not manage extras

In copy/update modes, files that exist only on the non-authoritative side are outside the run. They
are not copied, deleted, quarantined, or reported as normal run work.

### BR-ONEWAY-004 — Authoritative side is not modified

One-way sync must not modify the authoritative side.

### BR-ONEWAY-005 — Mirror cleanup is explicit

In mirror modes, files and folders that exist only on the non-authoritative side are actionable only
as explicit cleanup plan actions. They must be reviewable, skippable, counted in summaries, and
preserved in reports.

## Two-way sync rules

### BR-TWOWAY-001 — Two-way requires baseline state

Two-way synchronization requires stored baseline state from a previous successful synchronization
or initialization run.

### BR-TWOWAY-002 — No naive two-way sync

AegisSync must not perform two-way synchronization based only on current-state comparison.

### BR-TWOWAY-003 — Conflicts are explicit

Two-way conflicts are surfaced to the user and must not be silently resolved.

### BR-TWOWAY-004 — Baseline updates only after verified success

Two-way baseline state may be updated only for actions that completed and verified successfully.

## Job and service rules

### BR-JOB-001 — Approved plans create durable jobs

A sync job is a durable execution instance created from an approved plan.

### BR-JOB-002 — Jobs can span long periods

Jobs may run for hours or days and must not depend on the UI remaining open.

### BR-JOB-003 — Job-level resume

AegisSync supports job-level resume. Interrupted individual file transfers may be redone from
the beginning.

### BR-SERVICE-001 — UI controls, services execute

The UI controls and observes jobs. Services execute long-running work.

### BR-SERVICE-002 — Master service owns execution

The orchestrator service owns approved job execution, transfer coordination, job state, resume, coordination,
and execution logs.

### BR-SERVICE-003 — Endpoint service owns local endpoint work

The endpoint service owns trusted-orchestrator/master compatibility authorization for ready markers,
signed endpoint-work authorization for endpoint-symmetric work, optional restricted-path enforcement,
local hashing, staged payload verification, finalization, failed payload handling, and result writing.

### BR-SERVICE-004 — Endpoint service does not decide sync policy

Endpoint services perform requested safe operations within policy.
They do not independently choose synchronization actions.

### BR-SERVICE-005 — Automation obeys safety gates

Scheduled or automated jobs must obey the same plan review, destructive-action, and suspicious-batch
guards as interactive jobs. Automation may pre-approve normal runs only within explicit policy.

## Staging and finalization rules

### BR-STAGE-001 — Large payloads stage on destination volume

Large payload files should be staged on the same volume as the final destination path.

### BR-STAGE-002 — Staged names are not final names

Staged payload names must be AegisSync-specific and must not masquerade as final user files.

### BR-STAGE-003 — Ready markers declare completion

A ready marker is the declaration that a staged payload has been fully transferred and closed.

### BR-ENDPOINT-001 — Endpoint verifies before finalization

The receiving endpoint verifies staged payload content locally before finalization.

### BR-ENDPOINT-002 — Endpoint writes result artifacts

Endpoint services write durable completed or failed result artifacts.

## Deletion, quarantine, and rename rules

### BR-DELETE-001 — Deletion is never default

AegisSync must not delete files or folders by default.

### BR-DELETE-002 — Deletion requires explicit action or configuration

Deletion requires explicit user configuration or action and should be treated as advanced/destructive.
When enabled, deletion still occurs only through specific approved plan actions.

### BR-DAMAGE-001 — Suspicious mass changes are escalated

Plans with suspicious mass overwrite, delete, extension-change, or timestamp-change patterns must be
blocked or escalated before execution so synchronization does not blindly propagate ransomware-style
damage.

### BR-QUARANTINE-001 — Quarantine preserves traceability

Quarantine should preserve enough path and run information to identify the original location and reason.

### BR-RENAME-001 — Keep-both semantics must be explicit

The UI should not rely on an ambiguous “keep both” label.
Use explicit wording such as “rename incoming file” or “copy incoming as numbered duplicate.”

## Artifact rules

### BR-ARTIFACT-001 — Artifacts are inspectable

Profiles, manifests, plans, job state, endpoint results, and reports should use inspectable formats such as JSON,
JSON Lines, Markdown, or HTML.

### BR-ARTIFACT-002 — Artifact formats need care

Once real jobs exist, artifact format changes should consider versioning and migration.

### BR-ARTIFACT-003 — Reports include both summary and detail

Reports should include run-level summary data and enough detail to understand failures, skips,
mismatches, and actions.

### BR-ARTIFACT-004 — Failed submissions are not active work

A submission claim that cannot safely become executable work should be moved out of the active
submit queue and preserved as either a failed job artifact or a failed-submissions record with a
clear reason.

### BR-ARTIFACT-005 — Setup cleanup is explicit and scoped

Setup-data cleanup removes AegisSync-owned setup artifacts only after an exact preview. It may clear
submit records, run-history folders, wizard scratch artifacts, endpoint job/result artifacts,
profile/job-definition files, and deep-verification reports according to the selected reset areas.
It must not remove user source or destination folders. A setup-data root folder may be removed only
when AegisSync-created ownership is proven by a valid `.aegissync-owned-root.json` marker and the
approved cleanup leaves the root empty. If unrecognized leftovers keep a marked root in place, the
valid marker remains for future cleanup attempts.
