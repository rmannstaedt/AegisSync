# AegisSync Design Document

## 1. Executive summary

AegisSync is a Windows-based verified file synchronization system for controlled folder-pair
synchronization across local disks and networked machines.

Its purpose is not merely to copy files, but to make synchronization decisions visible, reviewable,
executable, resumable, and verifiable through checksum proof and durable reports.

The first real-world use case is synchronization between FIREBIRD and AEGIS, where large
multi-terabyte file sets must be synchronized over the network and verified without reading all
destination file contents back over SMB. AegisSync therefore uses destination-volume staging,
endpoint-side services, ready markers, and local checksum verification.

Preferred runtime topology:

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - orchestrator
  AegisSync Service - endpoint for FIREBIRD-local roots

AEGIS
  AegisSync Service - endpoint for AEGIS-local roots
```

The first stable target is conservative verified one-way synchronization. Two-way synchronization
is later and requires stored baseline state.

## 2. Design goals

AegisSync should provide:

- Verified synchronization rather than blind copying.
- Multiple configured folder pairs.
- Explicit one-way and later two-way synchronization modes per folder pair.
- A staged workflow: preflight, compare, plan review, sync execution, endpoint verification, report,
  and optional repair.
- User-visible action plans before file operations execute.
- Long-running backend jobs that continue or resume independently of the UI.
- Job-level resumability, with interrupted individual file transfers redone from the beginning.
- Source-side hash calculation during transfer where practical.
- Destination-side local hash verification before finalization.
- Destination-volume staging to avoid unnecessary secondary copies.
- Durable manifests, plans, logs, job state, endpoint results, and reports.
- Safe defaults that avoid silent destructive operations or source modification.
- Guardrails that avoid blindly propagating ransomware-style mass damage to backup sets.
- A GUI for normal operation and a CLI for testing, automation, and troubleshooting.

## 3. Early non-goals

The following are deliberately out of scope for early versions:

- Full two-way synchronization without baseline state.
- Real-time continuous synchronization.
- Cloud synchronization.
- Block-level delta transfer.
- Partial-file transfer resume.
- Deduplication, compression, or encryption.
- Permission/ACL mirroring.
- Open-file snapshotting using VSS.
- Rename detection.
- Database-backed global file catalog, unless later justified.
- Automatic deletion of target-only files by default.
- Arbitrary remote command execution.

## 4. Runtime roles

### 4.1 AegisSync UI

The UI runs on FIREBIRD in the initial topology. It manages named jobs, folder pairs, compare/preflight
operations, plan review, safe plan editing, job approval/control, status display, and report access.

The UI should not perform multi-hour transfers, own durable job execution state, perform endpoint
finalization, or be required to remain open for jobs to finish.

### 4.2 Orchestrator service

The FIREBIRD-side orchestrator persists approved jobs, owns sync policy and safety gates, coordinates
endpoint-local preparation, validates and imports endpoint manifests, submits approved work, aggregates
progress, reads endpoint results, maintains durable per-job/per-action state, resumes after restart,
and produces execution data for reports. The current implementation still retains `master` role naming
as a compatibility alias for older command and artifact surfaces.

### 4.3 Endpoint services

An endpoint service watches configured job/staging folders and owns local filesystem work for its
assigned roots. It accepts work only from its trusted paired orchestrator/master compatibility
authority through signed ready markers or signed endpoint-work requests, optionally enforces
restricted local roots, gathers local file stats, enumerates and hashes local files when requested,
verifies staged payloads, finalizes verified payloads into destination paths, moves failed files into
a structured failed area, and writes completed/failed result artifacts.

It must not execute arbitrary commands, accept work from an untrusted orchestrator, bypass optional
restricted-path policy when enabled, pull from FIREBIRD in the initial topology, independently
decide sync policy, or delete files unless explicitly instructed by an approved safe plan and policy.

## 5. Core concepts

### Endpoint

A machine or local execution context responsible for one side of a folder pair. Where possible,
checksums should be calculated on the endpoint that physically owns the files.

### Folder pair

A 1-to-1 mapping between left and right roots. Internal models use `Left` and `Right`; UI labels may
use source/destination where a direction is explicit.

Each folder pair has synchronization mode, compare mode, verification mode, deletion policy,
conflict policy, endpoint configuration, and staging/finalization policy.

### Named job / job definition

The WPF-facing reusable synchronization definition. A user creates a job with a required
human-readable name; that named job can have zero or more execution runs. Profile JSON may back this
definition internally, but WPF does not require a separate "create profile" step.

### Sync profile

A JSON storage/CLI artifact containing one or more folder pairs and profile-level settings.

### Manifest

A durable record of scanned file state. It may contain relative path, size, last modified timestamp,
checksum when calculated, status, and error information. Manifests should be written progressively,
preferably as JSON Lines.

### Sync plan

The proposed list of actions generated by compare. AegisSync should not compare and immediately copy.
It creates a plan, shows it to the user, allows controlled edits, and executes only the approved plan.

### Job

A durable execution instance created from an approved plan. A job has a run ID, named-job/profile reference,
approved plan, per-action state, execution log, source hash records, endpoint result records, and
final report.

### Report

The final human-readable and machine-readable result of a run. It summarizes what was planned,
executed, skipped, failed, and verified.

## 6. Synchronization modes

- **Verify only**: no modification is performed; AegisSync compares and reports differences.
- **Copy left to right**: left is authoritative for copy/update work; right is updated according
  to the approved copy/overwrite plan; destination-only files are not managed by this run.
- **Mirror left to right**: left is authoritative for the whole mirrored tree; right is updated and
  destination-only files/folders are planned as explicit cleanup work.
- **One-way right to left**: reverse-direction counterpart, implemented after left-to-right is
  stable.
- **Two-way**: both sides may contribute changes, but only with stored baseline state and explicit
  conflict handling.

Two-way synchronization must not be implemented as a naive current-state comparison.

## 7. Compare and verification modes

Fast compare uses relative path, file size, and modified timestamp. AegisSync should not include a
filesize-only compare mode.

Checksum compare uses relative path, file size, and content checksum. It is appropriate for deep
verification, post-hardware-failure checks, and confidence-building runs.

Verification mode is separate from compare mode:

- **Verify modified and new files** is the default.
- **Deep verify all files** hashes all enabled files and is slower by design.
- **No verification** may exist for testing or special cases, but it is non-default and must be
  clearly signposted.

## 8. Staged workflow

### Stage 0 — Preflight

Validate configuration before expensive work: path existence/accessibility, unsafe nesting, endpoint
availability, endpoint trust/pairing state, optional restricted-path policy, writable
job/staging/report directories, and estimated free space where calculable.

### Stage 1 — Compare

Scan enabled folder pairs, produce manifests, and build a proposed sync plan according to compare
mode and synchronization mode.

### Stage 2 — Plan review

Show actions, summaries, filters, conflicts, errors, total bytes, and safe editing options before
execution. For a named job with multiple folder pairs, the primary review experience should be one
combined run-level plan that can still explain the source/target roots and internal folder-pair
mapping when needed. Large reviews should remain inspectable through folder-structured modes,
including a detachable large review window and explicit left/right folder context.

### Stage 3 — Sync execution

Execute the approved plan through the orchestrator service. Revalidate preconditions, detect
source changes, copy to destination-volume staging, compute source hashes where practical, avoid
direct final overwrites, and record per-action state.

### Stage 4 — Endpoint verification and finalization

The endpoint service hashes staged payloads locally after ready markers appear. Files are finalized
only after checksum verification succeeds. Failed payloads are moved to a structured failed area.

### Stage 5 — Report

Produce human-readable and machine-readable reports containing run metadata, folder pairs, modes,
counts, errors, skips, verification successes, mismatches, and unresolved conflicts.

### Stage 6 — Repair plan

Later, failed or mismatched files may produce a follow-up repair plan.

## 9. Transfer staging and finalization

Large payload files should be staged on the same destination volume as their final destination.

Example:

```text
Final path:   H:\FireBirdBackup\D\VideoProjects\Film.mov
Staging path: H:\.AegisSyncStaging\incoming\<runId>.<actionId>.Film.mov.aegissync-part
```

The staged filename is for uniqueness and manual inspection only. The authoritative mapping from
staged payload to final path is stored in JSON job/action metadata.

Ready marker sequence:

```text
1. FIREBIRD writes payload as <actionId>.payload.aegissync-part.
2. FIREBIRD closes the payload file.
3. FIREBIRD writes <actionId>.ready.json.tmp.
4. FIREBIRD renames it to <actionId>.ready.json.
5. AEGIS processes only ready marker files.
```

The receiving endpoint then claims the marker, verifies the trusted-orchestrator/master compatibility authorization, validates
path syntax and optional restricted-path policy, confirms staged payload existence and size, hashes
locally, compares hash, writes a result, and finalizes only if verification succeeds.

In the endpoint-symmetric service-host path, the orchestrator sends signed endpoint-work requests
to endpoint-specific job roots instead of ready markers. The source endpoint validates source
metadata/checksum proof while staging the payload, and the destination endpoint validates trust,
path policy, staging root, checksum, and destination preconditions before finalization.

Failed payloads should be moved into a structured failed area with metadata containing action ID,
relative path, failure stage, expected/actual hash where available, expected/actual size, and error
message.

File-based orchestrator submissions follow the same inspectable-failure principle. If a submission fails
before execution and the request/plan can be read safely, the orchestrator writes a normal failed job
artifact. If the claim cannot be read or contains unsafe identifiers/paths, the claim is moved to a
durable `failed-submissions` folder with `failure.json` so it is no longer active work but remains
available for operator inspection.

## 10. Source hash during transfer

When the orchestrator/master compatibility executor reads a source file for transfer, it should compute the source hash
while streaming bytes to staging. This avoids reading the source twice.

The executor captures source size/timestamp before and after streaming. If those values change,
the action must not be treated as verified.
For staged runs, the copied source bytes must also match the checksum approved in the reviewed plan;
metadata stability alone is not sufficient proof.

## 11. Endpoint job model

The initial remote communication model should use shared job folders rather than a custom remote API:

```text
AegisSyncJobs/
  incoming/
  working/
  completed/
  failed/
```

The endpoint service supports a small safe operation set: scan tree, hash listed files, hash tree,
verify staged file, finalize verified staged file, return job status, and cancel job where possible.

Endpoint jobs must be authorized by the configured trusted orchestrator/master compatibility authority. Optional restricted-path mode may
constrain local roots for deployments that need that additional boundary.

## 12. Job-level resumability

AegisSync supports job-level resume, not initial partial-file resume.

On restart:

- Completed and finalized actions are not repeated.
- Actions awaiting endpoint result are reconciled by checking completed/failed folders.
- Actions interrupted during transfer are redone from the beginning.
- Partial staged payloads without ready markers are treated as abandoned or overwritten during retry.

The orchestrator service should store an append-only action event log and may maintain a compact
current-state file.

## 13. Deletion, quarantine, and rename semantics

AegisSync does not delete files or folders by default.

Pure copy/update modes do not manage files or folders that exist only on the non-authoritative side.
Those destination-only items are intentionally outside the run. Verification/audit workflows may
report them for inspection.

Mirror modes are the user-facing place where non-authoritative-side-only files or folders become
actionable. Available mirror cleanup policies should include ignore/report for deliberate
non-mirror exceptions, move to quarantine, and explicit advanced delete.

When the selected sync/copy policy permits delete or overwrite work, those operations must appear as
specific planned actions with reasons and counts. AegisSync should block or escalate suspicious
mass-change plans, such as large overwrite waves, delete waves, or extension-change waves, before
execution so it does not blindly propagate ransomware-style damage.

The phrase “keep both” is ambiguous. Use explicit wording such as “Rename incoming file” or
“Copy incoming as numbered duplicate.”

## 14. Changed file detection

For scanning, hashing, and transfer, capture size and modified timestamp before and after the read.
If values change, mark the file unstable and do not trust the checksum.

Before executing a copy action, verify that the source still matches the metadata or checksum
expected by the plan. If not, skip or invalidate the action and report it.

## 15. Data artifacts

AegisSync should produce and retain:

- Named job definitions / sync profiles.
- Endpoint configuration.
- Manifests.
- Sync plans.
- Job records.
- Action event logs.
- Copy-action manifests.
- Verification manifests.
- Endpoint result artifacts.
- Final reports.
- Optional baseline state for two-way sync.

Suggested storage:

```text
%ProgramData%\AegisSync\Config
%ProgramData%\AegisSync\Jobs
%ProgramData%\AegisSync\Logs
%ProgramData%\AegisSync\Reports
%ProgramData%\AegisSync\State
```

Large staged payloads should be stored on destination volumes, not in `%ProgramData%`.

## 16. Design principles

1. Source safety first.
2. No silent destructive operations.
3. Plans before actions.
4. The UI controls jobs; services execute jobs.
5. Long-running work belongs in services, not the GUI.
6. Checksums prove success; copy completion alone does not.
7. Hash source data while transferring when practical.
8. Verify staged destination data locally before finalization.
9. Stage payloads on the destination volume.
10. Use ready markers or signed endpoint-work requests to avoid processing incomplete or unauthorized work.
11. Local hashing beats network verification reads.
12. Every decision should have a reason.
13. Every run should leave an audit trail.
14. Two-way sync requires baseline state.
15. Fail visibly, not silently.
16. Prefer boring, inspectable file formats.
17. Suspicious mass changes require an explicit stop-and-review point.
