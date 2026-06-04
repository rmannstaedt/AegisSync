# AegisSync Requirements Document

## 1. Purpose

AegisSync is a Windows file synchronization and verification system. It allows users to define folder pairs, compare contents,
review a proposed synchronization plan, execute approved file operations through backend services, and verify resulting file content using checksums calculated locally on each endpoint where possible.

The initial use case is reliable synchronization between FIREBIRD and AEGIS over a local network, especially for large multi-terabyte
datasets where normal network-based content verification is too slow or unreliable.

## 2. Scope

AegisSync shall initially support verified one-way synchronization and verification-only workflows.

Two-way synchronization is later-stage and shall require stored baseline state.

The application shall include:

- WPF GUI for normal use.
- Orchestrator service for durable job execution, transfer coordination, safety gates, progress, and reports.
- Endpoint services on FIREBIRD and AEGIS for local file preparation, hashing, verification, and finalization.
- CLI functionality for testing, automation, and troubleshooting.

## 3. Terminology

- **Folder Pair**: 1-to-1 mapping between a left-side folder and a right-side folder.
- **Named Job / Job Definition**: user-facing reusable synchronization definition with a required human-readable name, folder pairs, and zero or more execution runs.
- **Sync Profile**: JSON storage/CLI artifact containing folder pairs and related settings.
- **Endpoint**: machine or local execution context responsible for accessing, hashing, verifying, or finalizing one side of a folder pair.
- **Manifest**: durable file-state record produced by scanning and optionally hashing files.
- **Sync Plan**: generated, reviewable list of proposed actions.
- **Sync Job**: durable execution instance created from an approved sync plan.
- **Orchestrator Service**: FIREBIRD-side service that owns sync policy, approved job execution,
  durable job state, safety gates, progress aggregation, resume behavior, reports, and endpoint
  coordination. The current service host still accepts `master` as a compatibility alias.
- **Endpoint Service**: endpoint machine service that processes controlled job files from a trusted
  orchestrator/master compatibility authority, optionally enforces restricted path roots, hashes local files, verifies staged payloads,
  finalizes files, and writes result artifacts.
- **Verification**: post-sync checksum calculation and comparison proving whether synchronized files match by content.

## 4. Functional requirements

### FR-001 — Named job definitions

AegisSync shall allow the user to create, edit, save, load, and delete named job definitions. In WPF,
creating a job with a required human-readable name creates or updates the reusable definition; profile
JSON may remain the underlying storage and CLI artifact.

### FR-002 — Multiple folder pairs

A named job definition shall contain zero or more folder pairs.

### FR-003 — Folder pair mapping

Each folder pair shall define a 1-to-1 mapping between one left-side root folder and one right-side root folder.

### FR-004 — Folder pair enablement

Each folder pair shall be individually enabled or disabled.

### FR-005 — Folder pair display

The GUI shall list folder pairs in the selected named job definition and show at minimum enabled state, display name or description, left path, right path,
synchronization mode, compare mode, and verification mode.

### FR-006 — Synchronization modes

Each folder pair shall support verify-only, copy left-to-right, mirror left-to-right,
one-way right-to-left, and two-way modes in the data model. Initial execution may support only
verify-only and copy left-to-right.

### FR-007 — Copy left-to-right behavior

In copy left-to-right mode, the left side shall be authoritative for copy/update work. AegisSync
shall copy files missing on the right, replace right-side files determined to differ, avoid
modifying the left side, and avoid managing destination-only files as part of the run.
Destination-only reporting belongs to verify/audit workflows and mirror modes, not to pure
copy/update mode.

### FR-007A — Mirror left-to-right behavior

In mirror left-to-right mode, the left side shall be authoritative for the complete mirrored tree.
AegisSync shall copy files missing on the right, replace right-side files determined to differ, and
plan right-only files/folders as explicit cleanup actions according to the selected cleanup policy.
Cleanup actions shall be reviewable, skippable, reportable, and protected by destructive-action
safety gates.

### FR-008 — One-way right-to-left behavior

In one-way right-to-left modes, the right side shall be authoritative. Behaviour shall mirror the
corresponding left-to-right copy/update or mirror mode with direction reversed.

### FR-009 — Two-way baseline requirement

Two-way synchronization shall require stored baseline state from a previous successful synchronization or initialization run.
AegisSync shall not perform automatic two-way synchronization from current-state comparison alone.

### FR-010 — Compare modes

Each folder pair shall support fast compare using file size plus modified timestamp, and checksum compare using content checksums.
AegisSync shall not include a filesize-only compare mode.

### FR-011 — Verification modes

Each folder pair or run shall support verify modified/new files only, deep verify all files, and optional no-verification mode.
The default shall be verify modified/new files only.

### FR-012 — Preflight stage

Before compare or sync, AegisSync shall perform preflight validation including path accessibility,
path existence or creatability, unsafe nested source/destination relationships, endpoint service
availability, endpoint trust/pairing state, optional restricted-path compliance,
report/staging/job folder writability, and estimated free space where calculable.

### FR-013 — Compare stage

AegisSync shall compare enabled folder pairs and generate file-state information used to produce a proposed sync plan.

### FR-014 — Sync plan generation

AegisSync shall generate a sync plan containing proposed actions for affected files. Each action shall include folder pair ID, relative path,
proposed action, action reason, relevant left/right metadata, and checksum information when available.

### FR-015 — Action reasons

Each generated action shall include a reason, such as missing on right, missing on left, size differs,
timestamp differs, checksum differs, exists only on non-authoritative side when the selected mode
plans such work, name conflict, conflict, file unreadable, or source changed during scan.

### FR-016 — Plan review stage

The GUI shall allow the user to review the generated sync plan before execution.
For a named job with multiple folder pairs, the primary GUI review shall be a combined run-level
review across all enabled folder pairs rather than a required serial review of each internal folder
pair.

### FR-017 — Plan filtering

The GUI should allow filtering by action type, folder/location scope, status, conflict state, and
error state. Internal folder-pair identity may remain available for audit/troubleshooting, but it
should not be the main user-facing review axis.

### FR-018 — Plan editing

The user shall be able to adjust the plan within safe limits, including approve, skip, rename incoming file as numbered duplicate,
mark conflict unresolved, and choose quarantine where applicable.

### FR-019 — Rename incoming file

When preserving both existing and incoming files, AegisSync shall use explicit rename semantics such as `Report (1).pdf`,
incrementing the integer until a free filename is found. The GUI shall not label this merely as “Keep both” without explanation.

### FR-020 — Sync execution stage

AegisSync shall execute only approved actions from the sync plan. Approved actions shall be executed by the orchestrator service,
not by the WPF UI process.

### FR-021 — Plan revalidation

Before executing an action, AegisSync shall revalidate relevant preconditions. If the source file changed since planning,
the action shall be skipped or marked invalid and reported. Destination preconditions shall also be revalidated before finalization.

### FR-022 — Safe copy

AegisSync shall copy files using a safe copy procedure that includes destination-volume staging, no direct blind overwrite,
source hash during transfer where practical, ready marker after transfer completion, endpoint verification/finalization,
timestamp preservation after success, and explicit failure recording.

### FR-023 — Temporary and staged files

Partial or in-progress copy files shall be clearly identifiable as AegisSync staged files. AegisSync shall not leave interrupted
partial files with the intended final filename unless unavoidable and reported. It shall use a reserved suffix such as `.aegissync-part`
rather than relying on plain `.part` semantics.

### FR-024 — Quarantine

AegisSync shall support moving files or folders to quarantine instead of deleting them. Quarantine
shall preserve enough path information to identify the original location.

### FR-025 — Delete safety

AegisSync shall not delete files or folders by default. Deletion of files or folders that exist only
on the non-authoritative side shall require explicit user configuration or action. When deletion is
enabled by a chosen sync/copy policy, each delete shall still be represented as a specific planned
action and reviewed or accepted according to policy.

### FR-026 — Verification stage

After sync execution, AegisSync shall calculate and compare checksums according to the selected verification mode.

### FR-027 — Local endpoint verification

For networked folder pairs, AegisSync should calculate checksums locally on each endpoint where possible.
Only checksum manifests and result artifacts should need to cross the network during verification.

### FR-028 — Modified/new file verification

In the default verification mode, AegisSync shall verify all files created or modified by the sync run.

### FR-029 — Deep verification

In deep verification mode, AegisSync shall calculate and compare checksums for all files in enabled folder pairs.

### FR-030 — Checksum mismatch reporting

Checksum mismatch records shall include folder pair, relative path, left checksum, right checksum, left size, right size,
and action previously performed if any.

### FR-031 — Final report

AegisSync shall produce a final report after each run including run ID, job/profile name, timestamps, machine names where known,
folder pairs, compare/verification modes, scanned counts, planned/approved/executed action counts, copied/replaced/skipped counts,
errors, and checksum mismatches.

### FR-032 — Report formats

AegisSync shall save human-readable reports and should save machine-readable report data. Recommended formats are HTML or Markdown
for human-readable reports and JSON or JSON Lines for machine-readable data.

### FR-033 — Manifest persistence

AegisSync shall persist manifests for scan and verification results. Manifest files should be written progressively
so partial results can survive interruptions.

### FR-034 — Job folder endpoint service

AegisSync shall support an endpoint service that processes jobs from a job folder with incoming, working, completed, and failed areas.

### FR-035 — Endpoint operations

Initial endpoint operations should include scan tree, hash tree, hash specified files, verify staged file, finalize verified staged file,
and return job status. The endpoint service shall not support arbitrary command execution.

### FR-036 — Endpoint trust and optional path restrictions

Each endpoint service shall accept work only from its configured trusted orchestrator/master
compatibility pairing mechanism: signed ready markers for compatibility staged work and signed
endpoint-work requests for endpoint-symmetric work.
Optional restricted-path mode may additionally constrain permitted local roots. Jobs failing endpoint
trust or optional restricted-path policy shall fail before destination I/O.

### FR-037 — Changed-during-read detection

AegisSync shall detect files that change during scanning, hashing, or transfer where possible. Such files shall be marked unstable
and shall not be treated as verified.

### FR-038 — Error handling

AegisSync shall record errors per file/action where possible rather than aborting an entire run unnecessarily.

### FR-039 — Repair plan

AegisSync should be able to generate a follow-up repair plan for failed or mismatched files.
This may be implemented after the initial verified sync workflow.

### FR-040 — Orchestrator service

AegisSync shall include an orchestrator service intended to run on FIREBIRD. It shall own durable
job execution, execute approved plans, coordinate transfers and endpoint work, enforce safety
gates, aggregate progress, support pause/resume/cancel/retry, and continue or resume independently
of the UI process. The `master` role name remains a compatibility alias until older artifacts and
APIs are retired.

### FR-041 — UI-to-service control

The WPF UI shall control and monitor the orchestrator service through a local control channel. It shall be able to submit approved plans,
start jobs, pause/resume/cancel jobs, retry failed actions where supported, and display job status.

### FR-042 — Destination-volume staging

AegisSync shall stage large payload files on the same volume as the final destination path when possible.

### FR-043 — Source hash during transfer

When the orchestrator/master compatibility executor reads a source file for transfer, it shall compute the source hash during the transfer where practical.
The system shall still verify the received/staged file by hashing it locally on the destination endpoint before finalization.

### FR-044 — Ready marker protocol

The orchestrator/master compatibility executor shall create a ready marker only after a staged payload has been completely written and closed.
The endpoint service shall process compatibility staged payloads only when a valid ready marker exists.
The endpoint-symmetric service-host path shall use signed endpoint-work requests and endpoint-work
result artifacts instead of ready markers.

### FR-045 — Endpoint verification and finalization

The endpoint service shall verify staged payloads locally and finalize them only after successful checksum comparison.
Finalization shall include destination precondition check, optional quarantine of replaced files, same-volume move/rename where possible,
timestamp preservation, and completed result artifact writing.

### FR-046 — Failed staged files

If staged payload verification or finalization fails, the endpoint service shall move the payload to a structured failed area and write failure metadata.

### FR-047 — Job-level resume

AegisSync shall support job-level resume. Interrupted individual file transfers may be redone from the beginning.
Partial-file resume is not required for initial versions.

### FR-048 — Persistent action state

The orchestrator service shall persist per-action state transitions so a job can be reconstructed after service or machine restart.

### FR-049 — Staging-only remote write access

For FIREBIRD-to-AEGIS transfers, AegisSync should support a permission model where FIREBIRD writes only to AEGIS staging and job/result shares,
while the AEGIS endpoint service writes final destination files locally.

### FR-050 — Ransomware propagation guard

Before execution or submission, AegisSync shall detect suspicious mass-change patterns such as broad
overwrite waves, delete waves, extension-change waves, or timestamp-change waves. Suspicious plans
shall be blocked or escalated for explicit human/operator approval. Scheduled jobs shall obey the
same guard.

Implemented guard thresholds shall be user/operator-configurable through orchestrator runtime
configuration. A value of `0` shall intentionally disable that specific suspicious-plan guard field
or threshold. Other invalid threshold values shall be rejected rather than silently weakening the
guard.

### FR-051 — Failed submission durability

File-based orchestrator submissions that fail before execution shall leave durable, inactive artifacts.
If the request and plan can be read safely, AegisSync should create a normal failed job artifact.
If the claim cannot be read or required identifiers/paths are unsafe, AegisSync should move it to a
failed-submissions folder with failure metadata.

### FR-052 — Live progress and ETA

The orchestrator/Application execution path shall expose a UI-neutral live progress snapshot with action
counts, copy bytes, verification bytes, current throughput, recent average throughput, and cautious
ETA where calculable. The ETA shall be honest about low-confidence samples and shall match the
current execution model.

### FR-053 — Setup-data cleanup

AegisSync shall provide an explicit setup-data cleanup workflow for development, testing, and
operational reset scenarios. Before deleting anything, the workflow shall preview the reset areas
and exact files/folders to be removed.

The cleanup model shall distinguish submit queue records, orchestrator job/run history, wizard scratch
artifacts, endpoint job/result artifacts, saved profile/job-definition files, and deep-verification
reports. Cleanup shall remove only AegisSync-owned artifacts or marker-proven owned-root contents; it
shall not remove user source or destination folders. Active wizard tasks shall block cleanup when
removing their artifacts would be unsafe. Root-folder deletion shall require valid
`.aegissync-owned-root.json` proof for the matching reset area and shall occur only after cleanup
leaves the root empty. When unrecognized leftovers keep a marked root in place, the valid ownership
marker shall remain in place for future cleanup attempts.

## 5. GUI requirements

### GUI-001 — Named job management

The GUI shall provide controls to create, load, save, rename, and delete named job definitions. It shall
not require a separate primary "create profile" flow before a user can create a reusable job.

### GUI-002 — Folder pair management

The GUI shall provide controls to add, edit, remove, enable, and disable folder pairs.

### GUI-003 — Compare control

The GUI shall provide a clear command to prepare/compare the selected named job definition. If the
user needs a different folder-pair subset, the primary WPF flow should copy/edit the named job
definition rather than offering ad-hoc run-time toggles.

### GUI-004 — Plan review grid

The GUI shall present generated sync actions in a grid or list. For multi-folder-pair jobs, the
primary GUI shall provide a combined folder-structured review with side-by-side left/action/right
context, explicit missing-side markers, human-readable reasons, and a large-window inspection
option for dense plans.

### GUI-005 — Action summary

The GUI shall show action counts and total bytes to copy before execution.

### GUI-006 — Action editing

The GUI shall allow safe editing of actions as described in FR-018.

### GUI-007 — Sync control

The GUI shall provide clear commands to run/start, pause, resume, cancel, and retry sync jobs
through the orchestrator service. Internal submission artifacts may exist, but the primary user-facing
command for an approved plan should be `Run`.

### GUI-008 — Verification progress

The GUI shall show verification progress after sync execution.

It should display the orchestrator-provided copy/verification throughput and cautious ETA without owning
the calculation.

### GUI-009 — Report access

The GUI shall allow the user to open the final report after a run.

### GUI-010 — Dangerous action warnings

The GUI shall clearly warn before destructive or potentially destructive actions, including deletion,
replacement without quarantine, and suspicious mass-change batches.

### GUI-011 — Service status

The GUI shall display orchestrator service status and relevant endpoint service availability.

### GUI-012 — Clear setup

The GUI shall expose setup-data cleanup as `Clear setup`. It shall show reset-area summaries, a
complete list of files/folders that will be removed, application-effect help text, and separate
`Clear selected` and `Clear all` commands. After a successful clear, the preview shall refresh
automatically.

### GUI-013 — Configuration

The GUI shall expose a `Configuration` surface from the gear menu for orchestrator runtime safety policy,
including suspicious-plan thresholds and the destination free-space buffer. The GUI shall save these
settings through the orchestrator service so displayed plan-review warnings and orchestrator submission blocking
use the same values. Suspicious-plan guard tooltips shall state that `0 = disabled`; the
destination-space buffer shall state that `0` removes only the extra buffer and does not disable
space proof.

## 6. CLI requirements

- **CLI-001** — Hash a folder tree and write a manifest.
- **CLI-002** — Compare manifests or folder pairs.
- **CLI-003** — Generate a sync plan.
- **CLI-004** — Execute an approved sync plan for development/testing.
- **CLI-005** — Verify modified files or all files.
- **CLI-006** — Run service roles in console mode for debugging.

The user-facing reference for the implemented CLI surface (commands, options, exit codes,
artifact locations, and file formats) is `docs/AegisSync-CliReference.md`.

## 7. Non-functional requirements

- **NFR-001 Reliability**: prefer explicit failure reporting over silent success.
- **NFR-002 Auditability**: each run leaves enough artifacts to understand what happened.
- **NFR-003 Scalability**: handle multi-terabyte datasets and thousands of files without loading file contents into memory.
- **NFR-004 Progressive output**: long-running operations write progress/results incrementally where practical.
- **NFR-005 Network efficiency**: avoid reading all destination file contents over the network when endpoint hashing is available.
- **NFR-006 Safety**: do not modify the authoritative side in one-way sync.
- **NFR-007 Safe defaults**: avoid silent deletion, require destructive operations to be explicit
  planned actions, and verify modified/new files by checksum by default.
- **NFR-008 Testability**: core logic is testable without the GUI.
- **NFR-009 Inspectable formats**: prefer JSON, JSON Lines, Markdown, and HTML.
- **NFR-010 Windows compatibility**: target Windows desktop environments and Windows filesystems.
- **NFR-011 Service resilience**: long-running jobs do not depend on the WPF UI remaining open.
- **NFR-012 Restart recovery**: reconstruct non-terminal job state after service or machine restart.

## 8. Data requirements

- **DR-001** — Named job definitions/profiles are stored durably, recommended as JSON.
- **DR-002** — Manifests are stored durably and append-friendly, recommended as JSON Lines.
- **DR-003** — Sync plans are stored durably, recommended as JSON.
- **DR-004** — Reports are saved automatically after each run.
- **DR-005** — Two-way synchronization stores baseline state.
- **DR-006** — Orchestrator service stores durable job/action state using JSON and JSON Lines where practical.
- **DR-007** — Endpoint services write completed and failed result artifacts in inspectable formats.
- **DR-008** — Failed orchestrator submissions are preserved as failed job artifacts or
  `failed-submissions` records when no job artifact can be safely created.

## 9. Safety requirements

- **SR-001** — Endpoint service shall not execute arbitrary files or commands supplied by another machine.
- **SR-002** — Endpoint service shall reject work that is not authorized by the configured trusted orchestrator/master compatibility pairing mechanism.
- **SR-003** — Files or folders shall not be deleted without explicit user configuration or user action.
- **SR-004** — In one-way sync, the authoritative side shall not be modified.
- **SR-005** — Conflicts shall be surfaced and not silently resolved in two-way mode.
- **SR-006** — Files that change during scan, hash, or copy shall not be treated as verified.
- **SR-007** — Endpoint services shall not verify or finalize staged payloads unless the work is authorized by a valid ready marker or signed endpoint-work request.
- **SR-008** — Endpoint services shall not finalize staged payloads unless destination-side checksum matches expected source checksum.
- **SR-009** — Suspicious mass-change plans shall be blocked or escalated before execution, including scheduled jobs.

See `docs/AegisSync-SafetyRequirements.md` for the expanded numbered safety catalog.

## 10. Initial acceptance criteria

A first useful one-way version is acceptable when it can:

1. Create or load a named job definition with at least one folder pair.
2. Run preflight checks.
3. Compare by file size plus modified timestamp.
4. Generate a reviewable sync plan.
5. Allow the user to skip selected actions.
6. Submit the approved plan to the orchestrator service.
7. Copy missing files from left to right through orchestrator-owned execution.
8. Replace changed files on the right side through staged transfer and endpoint finalization.
9. Leave right-only files outside the copy/update run.
10. Verify copied/replaced files using checksums.
11. Produce a final report listing successes, skips, errors, and checksum mismatches.
12. Resume an interrupted job at job/action level, redoing interrupted individual file transfers from the beginning.

A first endpoint-assisted version additionally:

1. Submits verification/finalization jobs to an endpoint job folder.
2. Has the endpoint service calculate checksums locally.
3. Has the endpoint service finalize verified staged files locally.
4. Returns result artifacts to the orchestrator service.
5. Completes verification without reading all target file contents across the network.
