# AegisSync Requirements Document

## 1. Purpose

AegisSync is a Windows file synchronization and verification system. It allows users to define one or more folder pairs, compare their contents, review a proposed synchronization plan, execute approved file operations through backend services, and verify resulting file content using checksums calculated locally on each endpoint where possible.

The primary initial use case is reliable synchronization between FIREBIRD and AEGIS over a local network, especially for large multi-terabyte datasets where normal network-based content verification is too slow or unreliable.

## 2. Scope

AegisSync shall initially support verified one-way synchronization and verification-only workflows.

Two-way synchronization is a later-stage feature and shall require stored baseline state.

The application shall include:

- A WPF GUI for normal use.
- A FIREBIRD-side master service for durable job execution and transfer control.
- An endpoint service on AEGIS for local verification and finalization.
- CLI functionality for testing, automation, and troubleshooting.

## 3. Terminology

### 3.1 Folder Pair

A 1-to-1 mapping between a left-side folder and a right-side folder.

### 3.2 Sync Profile

A saved collection of folder pairs and related settings.

### 3.3 Endpoint

A machine or local execution context responsible for accessing, hashing, verifying, or finalizing one side of a folder pair.

### 3.4 Manifest

A durable file-state record produced by scanning and optionally hashing files.

### 3.5 Sync Plan

A generated, reviewable list of proposed actions.

### 3.6 Sync Job

A durable execution instance created from an approved sync plan.

### 3.7 Master Service

The FIREBIRD-side AegisSync service that owns job execution, file transfer, durable job state, resume behavior, and coordination with endpoint services.

### 3.8 Endpoint Service

An AegisSync service running on an endpoint machine, such as AEGIS, that processes controlled job files, enforces allowlists, hashes local files, verifies staged payloads, finalizes files, and writes result artifacts.

### 3.9 Verification

Post-sync checksum calculation and comparison proving whether synchronized files match by content.

## 4. Functional Requirements

### FR-001 — Sync Profiles

AegisSync shall allow the user to create, edit, save, load, and delete synchronization profiles.

### FR-002 — Multiple Folder Pairs

A sync profile shall contain zero or more folder pairs.

### FR-003 — Folder Pair Mapping

Each folder pair shall define a 1-to-1 mapping between one left-side root folder and one right-side root folder.

### FR-004 — Folder Pair Enablement

Each folder pair shall be individually enabled or disabled.

### FR-005 — Folder Pair Display

The GUI shall list folder pairs in the selected profile.

The list shall show at minimum:

- Enabled state.
- Display name or description.
- Left path.
- Right path.
- Synchronization mode.
- Compare mode.
- Verification mode.

### FR-006 — Synchronization Modes

Each folder pair shall support the following synchronization modes in the data model:

- Verify only.
- One-way left to right.
- One-way right to left.
- Two-way.

Initial implementation may support only verify-only and one-way left-to-right execution.

### FR-007 — One-Way Left-to-Right Behavior

In one-way left-to-right mode, the left side shall be treated as authoritative.

The system shall be able to:

- Copy files missing on the right side.
- Replace files on the right side when the left side is determined to be different.
- Report files that exist only on the right side.
- Avoid modifying the left side.

### FR-008 — One-Way Right-to-Left Behavior

In one-way right-to-left mode, the right side shall be treated as authoritative.

The behavior shall mirror one-way left-to-right with direction reversed.

### FR-009 — Two-Way Baseline Requirement

Two-way synchronization shall require stored baseline state from a previous successful synchronization or initialization run.

AegisSync shall not perform automatic two-way synchronization from current-state comparison alone.

### FR-010 — Compare Modes

Each folder pair shall support the following compare modes:

- Fast compare using file size plus modified timestamp.
- Checksum compare using content checksums.

AegisSync shall not include a filesize-only compare mode.

### FR-011 — Verification Modes

Each folder pair or run shall support the following verification modes:

- Verify modified and new files only.
- Deep verify all files.
- No verification, optional and non-default.

The default verification mode shall be verify modified and new files only.

### FR-012 — Preflight Stage

Before compare or sync, AegisSync shall perform preflight validation.

Preflight shall check, where applicable:

- Path accessibility.
- Path existence or creatability.
- Unsafe nested source/destination relationships.
- Endpoint service availability.
- Path allowlist compliance.
- Report, staging, and job folder writability.
- Estimated free space for planned operations, where calculable.

### FR-013 — Compare Stage

AegisSync shall compare enabled folder pairs and generate file-state information.

The compare result shall be used to produce a proposed sync plan.

### FR-014 — Sync Plan Generation

AegisSync shall generate a sync plan containing proposed actions for affected files.

Each action shall include at minimum:

- Folder pair ID.
- Relative path.
- Proposed action.
- Reason for proposed action.
- Relevant left-side metadata.
- Relevant right-side metadata.
- Checksum information, if available.

### FR-015 — Action Reasons

Each generated action shall include a reason.

Examples:

- Missing on right.
- Missing on left.
- Size differs.
- Modified timestamp differs.
- Checksum differs.
- Exists only on non-authoritative side.
- Conflict.
- File unreadable.
- Source changed during scan.

### FR-016 — Plan Review Stage

The GUI shall allow the user to review the generated sync plan before execution.

### FR-017 — Plan Filtering

The GUI should allow the action list to be filtered by:

- Folder pair.
- Action type.
- Status.
- Conflict state.
- Error state.

### FR-018 — Plan Editing

The user shall be able to adjust the sync plan within safe limits.

Supported adjustments should include:

- Approve action.
- Skip action.
- Rename incoming file as numbered duplicate.
- Mark conflict unresolved.
- Choose quarantine for applicable non-authoritative files.

### FR-019 — Rename Incoming File

When the user chooses to preserve both an existing file and an incoming file, AegisSync shall use explicit rename semantics.

Example:

```text
Existing file: Report.pdf
Incoming file: Report (1).pdf
```

If the generated name already exists, AegisSync shall increment the integer until a free filename is found.

The GUI shall not label this action merely as “Keep both” without further explanation.

### FR-020 — Sync Execution Stage

AegisSync shall execute only approved actions from the sync plan.

Approved actions shall be executed by the FIREBIRD-side master service, not by the WPF UI process.

### FR-021 — Plan Revalidation

Before executing an action, AegisSync shall revalidate relevant preconditions.

If the source file has changed since planning, the action shall be skipped or marked invalid and reported.

Destination preconditions shall also be revalidated before finalization.

### FR-022 — Safe Copy

AegisSync shall copy files using a safe copy procedure.

The procedure should include:

- Copying to a destination-volume staging path.
- Avoiding direct blind overwrite of final destination files.
- Computing source hash during transfer where practical.
- Writing a ready marker only after payload transfer is complete.
- Having the endpoint service verify and finalize staged files.
- Preserving modified timestamps after successful finalization.
- Recording failures explicitly.

### FR-023 — Temporary and Staged Files

Partial or in-progress copy files shall be clearly identifiable as AegisSync staged files.

AegisSync shall not leave interrupted partial files with the intended final filename unless explicitly unavoidable and reported.

AegisSync shall not use plain `.part` replacement semantics that conflict with legitimate user files ending in `.part`. It shall use a reserved suffix such as `.aegissync-part`.

### FR-024 — Quarantine

AegisSync shall support moving files to quarantine instead of deleting them.

Quarantine shall preserve enough path information to identify the original location.

### FR-025 — Delete Safety

AegisSync shall not delete files by default.

Deletion of files that exist only on the non-authoritative side shall require explicit user configuration or action.

### FR-026 — Verification Stage

After sync execution, AegisSync shall calculate and compare checksums according to the selected verification mode.

### FR-027 — Local Endpoint Verification

For networked folder pairs, AegisSync should calculate checksums locally on each endpoint where possible.

Only checksum manifests and result artifacts should need to cross the network during verification.

### FR-028 — Modified/New File Verification

In the default verification mode, AegisSync shall verify all files that were created or modified by the sync run.

### FR-029 — Deep Verification

In deep verification mode, AegisSync shall calculate and compare checksums for all files in enabled folder pairs.

### FR-030 — Checksum Mismatch Reporting

AegisSync shall report checksum mismatches after verification.

Mismatch records shall include:

- Folder pair.
- Relative path.
- Left checksum.
- Right checksum.
- Left size.
- Right size.
- Action previously performed, if any.

### FR-031 — Final Report

AegisSync shall produce a final report after each run.

The report shall include:

- Run ID.
- Profile name.
- Start and end timestamps.
- Machine names, where known.
- Folder pairs included.
- Compare mode.
- Verification mode.
- Number of files scanned.
- Number of actions planned.
- Number of actions approved.
- Number of actions executed.
- Number of files copied.
- Number of files replaced.
- Number of files skipped.
- Number of errors.
- Number of checksum mismatches.

### FR-032 — Report Formats

AegisSync shall save reports in a human-readable format and should save machine-readable data as well.

Recommended formats:

- HTML or Markdown for human-readable reports.
- JSON or JSON Lines for machine-readable reports.

### FR-033 — Manifest Persistence

AegisSync shall persist manifests for scan and verification results.

Manifest files should be written progressively so partial results can survive interruptions.

### FR-034 — Job Folder Endpoint Service

AegisSync shall support an endpoint service that can process jobs from a job folder.

The job folder model should include:

- Incoming jobs.
- Working jobs.
- Completed jobs.
- Failed jobs.

### FR-035 — Endpoint Operations

The endpoint service shall support a limited set of safe operations.

Initial operations should include:

- Scan tree.
- Hash tree.
- Hash specified files.
- Verify staged file.
- Finalize verified staged file.
- Return job status.

The endpoint service shall not support arbitrary command execution.

### FR-036 — Endpoint Path Allowlist

Each endpoint service shall enforce an allowlist of permitted local root paths.

Jobs requesting paths outside the allowlist shall fail.

### FR-037 — Changed-During-Read Detection

AegisSync shall detect files that change during scanning, hashing, or transfer where possible.

Such files shall be marked unstable and shall not be treated as verified.

### FR-038 — Error Handling

AegisSync shall record errors per file/action where possible rather than aborting an entire run unnecessarily.

### FR-039 — Repair Plan

AegisSync should be able to generate a follow-up repair plan for failed or mismatched files.

This may be implemented after the initial verified sync workflow.

### FR-040 — FIREBIRD Master Service

AegisSync shall include a master service intended to run on FIREBIRD.

The master service shall:

- Own durable sync job execution.
- Execute approved sync plans.
- Perform file transfers.
- Coordinate with endpoint services.
- Support pause, resume, cancellation, and retry behavior.
- Continue or resume jobs independently of the UI process.

### FR-041 — UI-to-Service Control

The WPF UI shall control and monitor the FIREBIRD master service through a local control channel.

The UI shall be able to:

- Submit approved plans.
- Start jobs.
- Pause jobs.
- Resume jobs.
- Cancel jobs.
- Retry failed actions where supported.
- Display current job status.

### FR-042 — Destination-Volume Staging

AegisSync shall stage large payload files on the same volume as the final destination path when possible.

The purpose is to allow finalization by same-volume move/rename rather than an additional full file copy.

### FR-043 — Source Hash During Transfer

When the master service reads a source file for transfer, it shall compute the source hash during the transfer where practical.

The system shall still verify the received/staged file by hashing it locally on the destination endpoint before finalization.

### FR-044 — Ready Marker Protocol

The master service shall create a ready marker only after a staged payload has been completely written and closed.

The endpoint service shall process staged payloads only when a valid ready marker exists.

### FR-045 — Endpoint Verification and Finalization

The endpoint service shall verify staged payloads locally and finalize them only after successful checksum comparison.

Finalization shall include:

- Destination precondition check.
- Optional quarantine of replaced files.
- Same-volume move/rename of staged payload into final path where possible.
- Timestamp preservation.
- Completed result artifact writing.

### FR-046 — Failed Staged Files

If staged payload verification or finalization fails, the endpoint service shall move the payload to a structured failed area and write failure metadata.

### FR-047 — Job-Level Resume

AegisSync shall support job-level resume.

Interrupted individual file transfers may be redone from the beginning. Partial-file resume is not required for initial versions.

### FR-048 — Persistent Action State

The master service shall persist per-action state transitions so a job can be reconstructed after service or machine restart.

### FR-049 — Staging-Only Remote Write Access

For FIREBIRD-to-AEGIS transfers, AegisSync should allow a permission model where FIREBIRD writes only to AEGIS staging and job/result shares, while the AEGIS endpoint service writes final destination files locally.

## 5. GUI Requirements

### GUI-001 — Profile Management

The GUI shall provide controls to create, load, save, rename, and delete sync profiles.

### GUI-002 — Folder Pair Management

The GUI shall provide controls to add, edit, remove, enable, and disable folder pairs.

### GUI-003 — Compare Control

The GUI shall provide a clear command to run the compare stage for the selected profile or selected folder pairs.

### GUI-004 — Plan Review Grid

The GUI shall present generated sync actions in a grid or list.

### GUI-005 — Action Summary

The GUI shall show a summary of the proposed plan before execution.

The summary should include action counts and total bytes to copy.

### GUI-006 — Action Editing

The GUI shall allow safe editing of actions as described in FR-018.

### GUI-007 — Sync Control

The GUI shall provide clear commands to submit, start, pause, resume, cancel, and retry sync jobs through the master service.

### GUI-008 — Verification Progress

The GUI shall show verification progress after sync execution.

### GUI-009 — Report Access

The GUI shall allow the user to open the final report after a run.

### GUI-010 — Dangerous Action Warnings

The GUI shall clearly warn before destructive or potentially destructive actions, including deletion and replacement without quarantine.

### GUI-011 — Service Status

The GUI shall display FIREBIRD master service status and relevant endpoint service availability.

## 6. CLI Requirements

### CLI-001 — Hash Tree Command

The CLI should support hashing a folder tree and writing a manifest.

### CLI-002 — Compare Command

The CLI should support comparing manifests or folder pairs.

### CLI-003 — Plan Command

The CLI should support generating a sync plan.

### CLI-004 — Execute Plan Command

The CLI should support executing an approved sync plan for development and testing.

### CLI-005 — Verify Command

The CLI should support verification of modified files or all files.

### CLI-006 — Service Console Mode

The CLI or service host should support running service roles in console mode for debugging.

Example:

```text
AegisSync.Service.exe --console --role master
AegisSync.Service.exe --console --role endpoint
```

## 7. Non-Functional Requirements

### NFR-001 — Reliability

AegisSync shall prefer explicit failure reporting over silent success.

### NFR-002 — Auditability

Each run shall leave sufficient artifacts to understand what was compared, planned, executed, verified, and reported.

### NFR-003 — Scalability

AegisSync shall handle multi-terabyte datasets and thousands of files without requiring all file contents to be loaded into memory.

### NFR-004 — Progressive Output

Long-running scan, hash, transfer, and verification operations shall write progress and results incrementally where practical.

### NFR-005 — Network Efficiency

AegisSync shall avoid reading all destination file contents over the network for verification when an endpoint service can hash files locally.

### NFR-006 — Safety

AegisSync shall not modify the authoritative side in one-way synchronization.

### NFR-007 — Safe Defaults

Default behavior shall avoid deletion and shall verify modified/new files by checksum.

### NFR-008 — Testability

Core logic shall be testable without the GUI.

### NFR-009 — Inspectable Formats

Configuration, manifests, plans, jobs, action logs, and reports should use inspectable formats such as JSON, JSON Lines, Markdown, or HTML.

### NFR-010 — Windows Compatibility

AegisSync shall target Windows desktop environments and Windows filesystems.

### NFR-011 — Service Resilience

Long-running sync jobs shall not depend on the WPF UI remaining open.

### NFR-012 — Restart Recovery

AegisSync shall be able to reconstruct non-terminal job state after service or machine restart.

## 8. Data Requirements

### DR-001 — Profile Storage

Profiles shall be stored in a durable format.

Recommended format: JSON.

### DR-002 — Manifest Storage

Manifests shall be stored in a durable, append-friendly format.

Recommended format: JSON Lines.

### DR-003 — Sync Plan Storage

Sync plans shall be stored in a durable format.

Recommended format: JSON.

### DR-004 — Report Storage

Reports shall be stored automatically after each run.

### DR-005 — Baseline State

Two-way synchronization shall store baseline state.

Baseline state shall include enough information to determine whether each side has changed, deleted, or preserved files since the previous successful sync.

### DR-006 — Job State Storage

The master service shall store durable job and action state.

Recommended formats for early versions:

- JSON for job metadata and current state.
- JSON Lines for append-only action event logs.

### DR-007 — Endpoint Result Storage

Endpoint services shall write completed and failed job/action results in inspectable formats.

Recommended formats:

- JSON for single result records.
- JSON Lines for multi-file hash results.

## 9. Safety Requirements

### SR-001 — No Arbitrary Remote Execution

The endpoint service shall not execute arbitrary files or commands supplied by another machine.

### SR-002 — Endpoint Allowlist

The endpoint service shall reject jobs outside configured allowed roots.

### SR-003 — No Silent Deletes

Files shall not be deleted without explicit user configuration or user action.

### SR-004 — Source Preservation

In one-way synchronization, the authoritative side shall not be modified.

### SR-005 — Conflict Visibility

Conflicts shall be surfaced to the user and shall not be silently resolved in two-way mode.

### SR-006 — Unstable File Handling

Files that change during scan, hash, or copy shall not be treated as successfully verified.

### SR-007 — No Processing Without Ready Marker

Endpoint services shall not verify or finalize staged payloads unless a valid ready marker exists.

### SR-008 — No Finalization Without Checksum Match

Endpoint services shall not finalize staged payloads unless the destination-side checksum matches the expected source checksum.

## 10. Initial Acceptance Criteria

A first useful one-way version shall be considered acceptable when it can:

1. Load a saved profile with at least one folder pair.
2. Run preflight checks.
3. Compare by file size plus modified timestamp.
4. Generate a reviewable sync plan.
5. Allow the user to skip selected actions.
6. Submit the approved plan to the FIREBIRD master service.
7. Copy missing files from left to right through the master service.
8. Replace changed files on the right side through staged transfer and endpoint finalization.
9. Avoid deleting right-only files by default.
10. Verify copied/replaced files using checksums.
11. Produce a final report listing successes, skips, errors, and checksum mismatches.
12. Resume an interrupted job at the job/action level, redoing interrupted individual file transfers from the beginning.

A first useful endpoint-assisted version shall additionally:

1. Submit verification/finalization jobs to an endpoint job folder.
2. Have the endpoint service calculate checksums locally.
3. Have the endpoint service finalize verified staged files locally.
4. Return result artifacts to the master service.
5. Complete verification without reading all target file contents across the network.
