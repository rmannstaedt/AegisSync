# AegisSync Design Document

## 1. Executive Summary

AegisSync is a Windows-based verified file synchronization system designed for controlled folder-pair synchronization across local disks and networked machines.
Its primary purpose is not merely to copy files, but to make synchronization decisions visible, reviewable, executable, resumable, and verifiable through checksum proof and durable reports.

The initial real-world use case is synchronization between FIREBIRD and AEGIS, where large multi-terabyte file sets must be synchronized over the network and verified without reading all destination file contents back over SMB. AegisSync therefore uses a staged synchronization workflow, destination-volume staging, endpoint-side services, ready markers, and local checksum verification.

The preferred runtime topology is:

```text
FIREBIRD
  AegisSync UI
  AegisSync Service — master executor

AEGIS
  AegisSync Service — endpoint verifier/finalizer
```

The UI is the control surface. It manages profiles, starts comparisons, allows plan review, and monitors jobs. It does not perform long-running transfers itself.

The FIREBIRD-side service is the master service. It owns durable job state, executes approved sync plans, performs file transfers, computes source hashes while transferring when FIREBIRD is the source, and coordinates with endpoint services.

The AEGIS-side service is an endpoint service. It receives staged files through controlled staging/job folders, calculates destination-side hashes locally, verifies staged content, finalizes verified files into their destination paths, quarantines or fails files as required, and writes result artifacts.

The first stable target is a conservative verified one-way synchronization system. Two-way synchronization is a later capability and requires stored baseline state to avoid unsafe ambiguity around deletes, additions, and conflicts.

## 2. Design Goals

AegisSync should provide:

- Verified synchronization rather than blind copying.
- Support for multiple configured folder pairs.
- Explicit one-way and later two-way synchronization modes per folder pair.
- A staged workflow: preflight, compare, plan review, sync, verify, report, optional repair.
- User-visible action plans before file operations are executed.
- Long-running backend jobs that can continue or resume independently of the UI.
- Job-level resumability, with interrupted individual file transfers redone from the beginning.
- Source-side hash calculation during transfer where practical.
- Destination-side local hash verification before finalization.
- Destination-volume staging to avoid unnecessary secondary copies.
- Durable manifests, plans, logs, job state, and reports.
- Safe defaults that avoid accidental deletion or source modification.
- A GUI suitable for normal operation and a CLI suitable for testing, automation, and troubleshooting.

AegisSync should not initially attempt to be a general replacement for every feature of FreeFileSync, Syncthing, Robocopy, or cloud synchronization tools. Its early strength is verified, inspectable, resumable, one-way synchronization with checksum proof.

## 3. Non-Goals for Early Versions

The following are deliberately out of scope for the initial versions:

- Full two-way synchronization without baseline state.
- Real-time continuous synchronization.
- Cloud synchronization.
- Block-level delta transfer.
- Partial-file transfer resume.
- Deduplication.
- Compression.
- Encryption.
- Permission/ACL mirroring.
- Open-file snapshotting using VSS.
- Rename detection.
- Database-backed global file catalog, unless later justified.
- Automatic deletion of target-only files by default.
- Arbitrary remote command execution.

Some of these features may be added later, but they should not distract from the core verified synchronization workflow.

## 4. Runtime Topology

### 4.1 AegisSync UI

The AegisSync UI runs on FIREBIRD in the initial home topology.

Responsibilities:

- Manage sync profiles.
- Manage folder pairs.
- Start compare/preflight operations.
- Display generated sync plans.
- Allow safe plan editing.
- Approve, pause, resume, cancel, or retry jobs.
- Display live job status from the FIREBIRD master service.
- Open reports and logs.

The UI should not:

- Perform multi-hour or multi-day file transfers directly.
- Own durable job execution state.
- Perform endpoint finalization.
- Be required to remain open for jobs to finish.

### 4.2 FIREBIRD Master Service

The FIREBIRD-side service is the master executor.

Responsibilities:

- Persist approved sync jobs.
- Execute approved sync plans.
- Copy files to destination staging areas.
- Compute source hashes while transferring where practical.
- Submit ready markers and endpoint jobs.
- Poll or receive endpoint service results.
- Maintain durable per-job and per-action state.
- Resume jobs after service restart or machine restart.
- Produce execution logs and support final reporting.

The FIREBIRD master service is the only component that performs file transfer operations in the initial design. This avoids requiring AEGIS to pull from FIREBIRD or requiring broad access to FIREBIRD from the remote endpoint.

### 4.3 AEGIS Endpoint Service

The AEGIS-side service is an endpoint verifier/finalizer.

Responsibilities:

- Watch configured job folders.
- Enforce path allowlists.
- Detect ready markers for staged payloads.
- Verify staged payload size and metadata.
- Hash staged payloads locally.
- Compare destination hash against expected source hash.
- Move failed files into a structured failed area.
- Move verified files into the final destination path.
- Quarantine replaced files where configured.
- Hash existing endpoint files when requested.
- Write completed/failed result artifacts.

The AEGIS endpoint service must not:

- Execute arbitrary commands.
- Pull files from FIREBIRD in the initial topology.
- Access paths outside its allowlist.
- Independently decide synchronization policy.
- Delete files unless explicitly instructed by an approved safe plan and policy.

## 5. Core Concepts

### 5.1 Endpoint

An endpoint is a machine or local execution context responsible for one side of a folder pair.

Examples:

- FIREBIRD local filesystem.
- AEGIS local filesystem.
- A local folder on the same machine.
- A network path reachable through SMB.

Where possible, checksums should be calculated on the endpoint that physically owns the files. This avoids pulling multi-terabyte file contents over the network for verification.

### 5.2 Folder Pair

A folder pair maps one left-side folder to one right-side folder.

Example:

```text
Left:  D:\VideoProjects
Right: \\AEGIS\AegisSyncStaging_H + final path H:\FireBirdBackup\D\VideoProjects
```

A folder pair has its own synchronization mode, compare mode, verification mode, deletion policy, conflict policy, endpoint configuration, and staging/finalization policy.

Although the GUI may use “source” and “destination” language for one-way pairs, the internal model should use “left” and “right”. This keeps the model clean when two-way synchronization is added later.

### 5.3 Sync Profile

A sync profile is a saved configuration containing one or more folder pairs and profile-level settings.

Example profile:

```text
Profile: FIREBIRD to AEGIS Backup

Folder pairs:
  D:\VideoProjects     -> H:\FireBirdBackup\D\VideoProjects on AEGIS
  D:\DaVinci Projects  -> H:\FireBirdBackup\D\DaVinci Projects on AEGIS
  E:\Exports           -> G:\FireBirdBackup\E\Exports on AEGIS
```

The GUI should allow profiles and folder pairs to be created, edited, saved, loaded, enabled, and disabled.

### 5.4 Manifest

A manifest is a durable record of scanned file state.

It may contain:

- Relative path.
- File size.
- Last modified timestamp.
- Checksum, if calculated.
- File status.
- Error information, if scanning or hashing failed.

Manifests should be written progressively, preferably as JSON Lines, so partial results survive interruptions.

### 5.5 Sync Plan

A sync plan is the proposed list of file actions generated by the compare stage.

The sync plan is a first-class artifact. AegisSync should not compare and immediately copy. It should create a plan, show it to the user, allow controlled edits, and then execute only the approved plan.

A sync plan may contain actions such as:

- Copy left to right.
- Copy right to left.
- Replace right with left.
- Replace left with right.
- Skip.
- Report extra file.
- Move target-only file to quarantine.
- Delete target-only file, only if explicitly enabled.
- Rename incoming file to keep both versions.
- Mark conflict unresolved.

### 5.6 Job

A job is a durable execution instance created from an approved sync plan.

A job has:

- Run ID.
- Profile reference.
- Approved plan.
- Per-action state.
- Execution log.
- Source hash records.
- Endpoint verification result records.
- Final report.

Jobs can be interrupted and resumed. AegisSync supports job-level resume, not initial partial-file resume.

### 5.7 Report

A report is the final human-readable and machine-readable result of a run. It should summarize what was planned, what was executed, what failed, and whether checksum verification succeeded.

Reports should be saved automatically.

## 6. Synchronization Modes

### 6.1 Verify Only

No file copy or modification is performed. AegisSync compares the configured folder pairs and reports differences.

### 6.2 One-Way Left to Right

The left side is authoritative. The right side is updated according to the approved plan.

Initial safe behavior:

- Copy missing files from left to right.
- Replace changed files on right with left versions.
- Report right-only files.
- Do not delete right-only files by default.
- Never modify the left side.

### 6.3 One-Way Right to Left

Equivalent to one-way left to right, but with the right side authoritative.

This should be implemented after left-to-right one-way sync is stable.

### 6.4 Two-Way

Both sides may contribute changes. Two-way synchronization requires stored baseline state from a previous successful synchronization.

Two-way synchronization must detect and surface conflicts instead of resolving them silently.

Two-way synchronization must not be implemented as a naive current-state comparison only.

## 7. Compare Modes

AegisSync supports two compare modes.

### 7.1 Fast Compare

Fast compare uses:

- Relative path.
- File size.
- Modified timestamp.

This mode is suitable for normal runs where the goal is to identify likely changes efficiently.

AegisSync should not include a filesize-only compare mode. File size plus modified timestamp is already the minimum useful fast comparison.

### 7.2 Checksum Compare

Checksum compare uses:

- Relative path.
- File size.
- Content checksum.

This mode is slower but detects same-size corruption and timestamp inaccuracies. It is appropriate for deep verification, post-hardware-failure checks, and confidence-building runs.

## 8. Verification Modes

Verification mode is separate from compare mode.

### 8.1 Verify Modified and New Files

This should be the default.

After synchronization, AegisSync calculates checksums for all files that were created or modified by the sync run. Checksums should be calculated locally on each endpoint where possible.

### 8.2 Deep Verify All Files

AegisSync calculates checksums for all files in the enabled folder pairs and reports any mismatches.

This mode is slower but useful for:

- Suspected hardware corruption.
- Migration validation.
- First-time baseline creation.
- Periodic confidence checks.

### 8.3 No Verification

This may exist for testing or special cases, but it should not be the default. If included, the UI should make clear that no content proof will be produced.

## 9. Staged Workflow

AegisSync performs synchronization in stages.

### 9.1 Stage 0 — Preflight

Preflight validates the configuration before expensive scanning or file operations begin.

Checks should include:

- Source/left path exists.
- Destination/right path exists or can be created by the endpoint service.
- Paths are accessible with current credentials.
- Destination is not accidentally inside source.
- Source is not accidentally inside destination.
- Folder pair directions are clear.
- Required endpoint services are available, if configured.
- Target endpoint has enough free disk space for planned operations where this can be estimated.
- Paths are permitted by endpoint allowlists.
- Report, staging, and job directories are writable.

Preflight should produce clear errors and warnings.

### 9.2 Stage 1 — Compare

AegisSync scans enabled folder pairs and produces current-state manifests. Depending on the selected compare mode, manifests include either metadata only or checksums.

The compare stage builds a proposed sync plan.

### 9.3 Stage 2 — Plan Review

The GUI presents the proposed file/action list to the user.

The user can:

- Review actions.
- Filter by action type, folder pair, conflict, error, or status.
- Approve or skip actions.
- Change actions within safe limits.
- Rename incoming files to keep both versions.
- Mark conflicts unresolved.
- Save or export the plan.

The user should see summaries before executing the plan:

- Number of files to copy.
- Number of files to replace.
- Number of target-only files.
- Number of conflicts.
- Number of errors.
- Total bytes to copy.
- Estimated free-space impact.

### 9.4 Stage 3 — Sync Execution

AegisSync executes the approved sync plan through the FIREBIRD master service.

The executor should:

- Revalidate file preconditions before copying.
- Detect source files that changed after the plan was created.
- Copy to destination-volume staging areas.
- Compute source hashes during transfer where practical.
- Avoid overwriting final files directly.
- Preserve timestamps after successful finalization.
- Quarantine replaced files if configured.
- Record success, skip, and failure states per action.

Stage 3 should not silently create a different plan. It may skip actions whose preconditions are no longer valid, but those skips must be reported.

### 9.5 Stage 4 — Endpoint Verification and Finalization

The receiving endpoint service calculates checksums for staged payloads after transfer.

Default behavior:

- Verify only new and modified files.

Optional deep behavior:

- Verify all files in enabled folder pairs.

For networked folder pairs, the destination endpoint calculates destination checksums locally. Only manifests and small result files cross the network after transfer.

Files are finalized only after checksum verification succeeds. Files that fail verification are moved to a failed staging area for subsequent inspection or retry.

### 9.6 Stage 5 — Report

AegisSync produces final reports.

Reports should include:

- Run ID.
- Profile name.
- Machine names.
- Folder pairs.
- Compare mode.
- Verification mode.
- Start and end times.
- Files scanned.
- Actions planned.
- Actions approved.
- Actions executed.
- Files copied.
- Files replaced.
- Files skipped.
- Errors.
- Verification successes.
- Checksum mismatches.
- Unresolved conflicts.

Reports should be available in:

- Human-readable HTML or Markdown.
- Machine-readable JSON or JSON Lines.

### 9.7 Stage 6 — Repair Plan

If verification finds mismatches or failures, AegisSync may generate a follow-up repair plan containing only failed or mismatched files.

This stage is optional for early versions but should be anticipated in the design.

## 10. Transfer Staging and Finalization

### 10.1 Destination-Volume Staging

Large payload files should be staged on the same destination volume as the final destination path.

Example:

```text
Final path:
  H:\FireBirdBackup\D\VideoProjects\Film.mov

Staging path:
  H:\.AegisSyncStaging\incoming\<runId>.<actionId>.Film.mov.aegissync-part
```

The same-volume rule allows finalization to use a metadata move/rename instead of an additional full file copy.

AegisSync should not stage large payloads on `C:\ProgramData` if the final destination is on another volume. `ProgramData` is suitable for configuration, state, logs, reports, and small job files, not for multi-gigabyte payload staging.

### 10.2 Staged File Naming

A staged payload filename should include:

- Run ID.
- Action ID.
- Optional sanitized original filename hint.
- Reserved AegisSync suffix.

Example:

```text
20260515T150000Z.A001.Film.mov.aegissync-part
```

AegisSync should not rely on `.part` as a user-file extension replacement, because legitimate user files may already use `.part`. A reserved suffix such as `.aegissync-part` avoids ambiguity.

The staged filename is for uniqueness and manual inspection only. The authoritative mapping from staged payload to final path must be stored in JSON job/action metadata.

### 10.3 Ready Marker Protocol

The endpoint service must not process staged payloads until they are declared complete.

A safe sequence is:

```text
1. FIREBIRD master service writes payload as <actionId>.payload.aegissync-part.
2. FIREBIRD closes the payload file.
3. FIREBIRD writes <actionId>.ready.json.tmp.
4. FIREBIRD renames it to <actionId>.ready.json.
5. AEGIS endpoint service processes only ready marker files.
```

The ready marker should include:

- Run ID.
- Action ID.
- Operation.
- Relative path.
- Staged payload path.
- Final destination path.
- Expected size.
- Expected source hash.
- Hash algorithm.
- Finalization mode.
- Replacement/quarantine policy.

### 10.4 Receiver-Side Verification

After detecting a ready marker, the receiving endpoint service should:

1. Move or claim the ready marker into working state.
2. Validate the requested paths against allowlists.
3. Confirm the staged payload exists.
4. Confirm the staged payload size matches expected size.
5. Hash the staged payload locally.
6. Compare the destination hash against the expected source hash.
7. Write a result artifact.

If the hash does not match, the payload is moved to the failed staging area and is not finalized.

### 10.5 Receiver-Side Finalization

If verification succeeds, the endpoint service finalizes the file:

1. Revalidate destination preconditions.
2. Create final destination directory if needed.
3. Quarantine or replace existing file according to the approved plan.
4. Move the staged payload into the final destination path using same-volume move where possible.
5. Set the final timestamp.
6. Confirm final file exists and size matches.
7. Write a completed result artifact.

The final move/rename is expected to be cheap on the same volume, but it must still be treated as a fallible filesystem operation and reported accordingly.

### 10.6 Failed Staging Area

Files that fail verification or finalization should be moved into a structured failed area.

Example:

```text
H:\.AegisSyncStaging\failed\<runId>\<actionId>\
    payload.aegissync-failed
    failure.json
```

The failure metadata should include:

- Action ID.
- Relative path.
- Failure stage.
- Expected hash.
- Actual hash, if available.
- Expected size.
- Actual size, if available.
- Error message.

## 11. Source Hash During Transfer

Where the FIREBIRD master service reads a source file for transfer, it should compute the source hash while streaming bytes to the staged destination file.

This avoids reading the source file twice.

For FIREBIRD-to-AEGIS transfer:

```text
FIREBIRD reads local source file.
FIREBIRD updates source hash while reading.
FIREBIRD writes bytes to AEGIS staging over SMB.
AEGIS hashes staged payload locally after ready marker appears.
AEGIS finalizes only if hashes match.
```

For AEGIS-to-FIREBIRD transfer:

```text
FIREBIRD asks AEGIS service to hash source file locally.
FIREBIRD reads source file from AEGIS over SMB once.
FIREBIRD writes to FIREBIRD local staging.
FIREBIRD hashes staged payload locally.
FIREBIRD finalizes only if hashes match.
```

The master service should capture source metadata before and after streaming. If size or modified timestamp changes during transfer, the action must not be treated as verified.

## 12. Agent and Job Folder Design

### 12.1 Purpose

The endpoint service exists so each endpoint can scan, hash, verify, and finalize its own local files. This prevents multi-terabyte verification reads over the network.

### 12.2 Initial Communication Model

The initial remote communication model should use shared job folders rather than a custom network API.

Example:

```text
\\AEGIS\AegisSyncJobs\incoming
\\AEGIS\AegisSyncJobs\working
\\AEGIS\AegisSyncJobs\completed
\\AEGIS\AegisSyncJobs\failed
```

The master service writes job files. The endpoint service watches the incoming folder, processes jobs, and writes results to completed or failed.

### 12.3 Endpoint Capabilities

The endpoint service should support a small set of safe operations:

- Scan tree.
- Hash listed files.
- Hash tree.
- Verify staged file.
- Finalize verified staged file.
- Return job status.
- Cancel job, if possible.

The endpoint service must not support arbitrary command execution.

### 12.4 Path Allowlists

Each endpoint service should have a local configuration specifying allowed roots.

Example:

```json
{
  "allowedRoots": [
    "F:\\FireBird",
    "G:\\FireBird",
    "H:\\FireBirdBackup",
    "H:\\.AegisSyncStaging"
  ]
}
```

Jobs requesting paths outside the allowlist must fail.

### 12.5 Job File Safety

Job files should include:

- Job ID.
- Run ID.
- Operation.
- Requested root or file list.
- Requested compare/hash mode.
- Requesting machine.
- Created timestamp.
- Optional signature/HMAC in later versions.

The endpoint service should move jobs from incoming to working before processing, then to completed or failed.

## 13. Job-Level Resumability

AegisSync supports job-level resume.

If a job is interrupted:

- Completed and finalized actions are not repeated.
- Actions awaiting endpoint result are reconciled by checking endpoint completed/failed folders.
- Actions interrupted during file transfer are redone from the beginning.
- Partial staged payloads without ready markers are treated as abandoned or overwritten during retry.
- Partial-file resume is not required for early versions.

The master service should store an append-only action event log and may also maintain a compact current-state file.

Example event records:

```jsonl
{"utc":"2026-05-15T15:12:01Z","actionId":"A001","state":"CopyingToStaging"}
{"utc":"2026-05-15T15:42:18Z","actionId":"A001","state":"CopiedToStaging","sourceHash":"..."}
{"utc":"2026-05-15T15:42:19Z","actionId":"A001","state":"ReadyForDestinationVerification"}
{"utc":"2026-05-15T16:03:44Z","actionId":"A001","state":"Finalized","destinationHash":"..."}
```

## 14. Copy Safety Design

AegisSync should avoid direct blind overwrite.

For copy and replace operations:

1. Ensure staging directory exists on destination volume.
2. Copy source file to a staged payload file.
3. Compute source hash during read where practical.
4. Write a ready marker only after the staged payload is complete and closed.
5. Endpoint service hashes staged payload locally.
6. Endpoint service moves existing destination file to quarantine if configured.
7. Endpoint service moves staged payload into final location.
8. Endpoint service sets final timestamp.
9. Endpoint service records result.

If an interruption occurs, partial files should remain identifiable as AegisSync staged files rather than masquerading as successful final files.

## 15. “Keep Both” / Rename Semantics

The phrase “keep both” is ambiguous and should not be used as a final action label without clarification.

The intended behavior is:

- Preserve the existing file.
- Write the incoming file under a renamed filename.

Example:

```text
Original existing file:
  Report.pdf

Incoming renamed file:
  Report (1).pdf
```

If `Report (1).pdf` exists, AegisSync should try `Report (2).pdf`, and so on.

The UI action should therefore be named something explicit, such as:

- Rename incoming file.
- Copy as numbered duplicate.
- Keep existing and copy incoming as duplicate.

## 16. Deletion and Quarantine Policy

AegisSync should not delete files by default.

For files that exist only on the non-authoritative side in one-way sync, available policies should be:

- Report only.
- Ignore.
- Move to quarantine.
- Delete, explicit advanced option only.

The safe default is report only.

Quarantine should preserve relative paths and run ID information.

Example:

```text
H:\FireBirdBackup\.aegissync-quarantine\2026-05-15_1930\D\VideoProjects\OldFile.mov
```

## 17. Changed File Detection

AegisSync must handle files changing during scan, hash, or copy.

For each file, scanning or transfer should capture:

- Size before read/hash.
- Modified timestamp before read/hash.
- Size after read/hash.
- Modified timestamp after read/hash.

If these values change during hashing or transfer, mark the file as unstable and do not trust the checksum.

Before executing a copy action, AegisSync should verify that the source file still matches the metadata or checksum expected by the plan. If it does not, the action should be skipped and reported as source changed since plan.

## 18. Data Artifacts

AegisSync should produce and retain several artifacts:

- Sync profiles.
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

## 19. Suggested Solution Architecture

Target framework:

```text
.NET 10
```

For Windows-specific projects:

```text
net10.0-windows
```

A possible C# solution structure:

```text
AegisSync.Domain
AegisSync.Application
AegisSync.Infrastructure
AegisSync.Service
AegisSync.Cli
AegisSync.Presentation.Wpf
AegisSync.Tests
```

### 19.1 AegisSync.Domain

Contains core domain objects:

- SyncProfile.
- FolderPair.
- Endpoint.
- FileSnapshot.
- Manifest.
- SyncPlan.
- SyncAction.
- SyncJob.
- ActionState.
- VerificationResult.
- Conflict.
- SyncRun.

### 19.2 AegisSync.Application

Contains use cases and orchestration:

- PreflightService.
- ScanService.
- CompareService.
- PlanBuilder.
- PlanReviewService.
- JobCoordinator.
- PlanExecutor.
- TransferService.
- VerificationService.
- ReportService.

### 19.3 AegisSync.Infrastructure

Contains technical implementations:

- FileSystemScanner.
- StreamingFileCopier.
- HashService.
- JsonProfileStore.
- JsonlManifestStore.
- JobStateStore.
- AgentJobStore.
- HtmlReportWriter.
- Clock and filesystem abstractions.

### 19.4 AegisSync.Service

Runs as either:

- Master service on FIREBIRD.
- Endpoint service on AEGIS.

During development it should also support console mode for easier debugging.

Example:

```text
AegisSync.Service.exe --console --role master
AegisSync.Service.exe --console --role endpoint
```

### 19.5 AegisSync.Cli

Provides command-line access for development, testing, scripting, and troubleshooting.

Example commands:

```text
AegisSync scan-tree
AegisSync compare
AegisSync plan
AegisSync execute-plan
AegisSync verify
AegisSync service --console --role endpoint
```

### 19.6 AegisSync.Presentation.Wpf

Provides the GUI:

- Profile list.
- Folder pair editor.
- Compare button.
- Plan review grid.
- Job control.
- Progress display.
- Verification status.
- Report viewer/open report.

## 20. Testing Strategy

Testing should focus first on non-UI logic.

Important test areas:

- Path normalization.
- Folder pair validation.
- Manifest writing and reading.
- Metadata comparison.
- Checksum comparison.
- Plan generation.
- Action editing rules.
- Streaming copy with source hash calculation.
- Destination-volume staging path generation.
- Ready marker generation and processing.
- Receiver-side verification/finalization.
- Quarantine path generation.
- Changed-during-read detection.
- Job state reconstruction and resume logic.
- Report summary generation.
- Endpoint job lifecycle.
- Two-way baseline conflict detection, when implemented.

Integration tests should use temporary directories and generated files.

Large-file tests should be optional and not part of the default fast test suite.

## 21. Design Principles

AegisSync should be governed by these principles:

1. Source safety first.
2. No deletion by default.
3. Plans before actions.
4. The UI controls jobs; services execute jobs.
5. Long-running work belongs in services, not the GUI.
6. Checksums prove success; copy completion alone does not.
7. Hash source data while transferring when practical.
8. Verify staged destination data locally before finalization.
9. Stage payloads on the destination volume.
10. Use ready markers to avoid processing incomplete files.
11. Local hashing beats network verification reads.
12. Every decision should have a reason.
13. Every run should leave an audit trail.
14. Two-way sync requires baseline state.
15. Fail visibly, not silently.
16. Prefer boring, inspectable file formats.
