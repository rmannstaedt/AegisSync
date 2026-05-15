# AegisSync Staged Implementation Plan

## 1. Guiding Strategy

AegisSync should be built in stages, with each stage producing a useful and testable result.

The implementation should begin with the core engine, durable job model, and service-based execution path before investing heavily in GUI polish.

The main strategy is:

1. Build the data model and manifest tooling.
2. Build comparison and plan generation.
3. Build durable job state.
4. Build FIREBIRD master service execution.
5. Build AEGIS endpoint service verification/finalization.
6. Build safe staged transfer with source hash during transfer.
7. Add job-level resumability.
8. Add GUI workflows around the proven services.
9. Add advanced safety features.
10. Add two-way synchronization only after baseline state exists.

The first stable release should target verified one-way synchronization, not full two-way sync.

## 2. Proposed Solution Structure

Create a Visual Studio solution named `AegisSync`.

Target framework:

```text
.NET 10
```

For Windows-specific projects:

```text
net10.0-windows
```

Suggested projects:

```text
AegisSync.Domain
AegisSync.Application
AegisSync.Infrastructure
AegisSync.Service
AegisSync.Cli
AegisSync.Presentation.Wpf
AegisSync.Tests
```

The service should support both installed Windows Service mode and console mode for development/debugging.

Example:

```text
AegisSync.Service.exe --console --role master
AegisSync.Service.exe --console --role endpoint
```

## 3. Phase 0 — Foundation

### Objective

Establish the solution structure, basic domain model, and test infrastructure.

### Deliverables

- Visual Studio solution.
- Core projects.
- Unit test project.
- Basic domain types.
- Basic file/path abstractions.
- Initial coding conventions.

### Key Types

- `SyncProfile`
- `FolderPair`
- `SyncMode`
- `CompareMode`
- `VerificationMode`
- `DeletePolicy`
- `ConflictPolicy`
- `EndpointDefinition`
- `RelativeFilePath`
- `SyncJob`
- `SyncAction`
- `ActionState`

### Tasks

1. Create solution and projects.
2. Add test project using xUnit or preferred test framework.
3. Define enums for sync mode, compare mode, verification mode, delete policy, and action status.
4. Implement path normalization rules for relative paths.
5. Add basic validation for folder pair paths.
6. Define run ID and action ID value objects.

### Tests

- Folder pair validation.
- Path normalization.
- Sync mode enum behavior.
- Compare mode enum behavior.
- Run ID/action ID formatting.

### Exit Criteria

The solution builds, tests run, and the core domain model can represent a profile with multiple folder pairs and planned actions.

## 4. Phase 1 — Manifest Generation

### Objective

Scan a folder tree and write a durable manifest.

### Deliverables

- File scanner.
- Metadata manifest writer.
- JSON Lines manifest format.
- CLI command to scan a folder.

### Manifest Records

Initial records should include:

- Header record.
- File record.
- Error record, where applicable.
- Footer record.

File records should include:

- Relative path.
- Size.
- Last modified UTC timestamp.
- Optional checksum.
- Status.

### Tasks

1. Implement recursive file scanning.
2. Implement exclusion of AegisSync internal folders, if needed.
3. Implement metadata capture.
4. Implement progressive JSONL writing.
5. Implement manifest footer summary.
6. Add CLI command:

```text
AegisSync scan-tree --root <path> --out <manifest>
```

### Tests

- Scan empty folder.
- Scan nested folder.
- Preserve relative paths.
- Handle unreadable file, if testable.
- Write valid JSONL records.

### Exit Criteria

AegisSync can scan a folder tree and produce a readable JSONL manifest with metadata records.

## 5. Phase 2 — Checksum Support

### Objective

Add content hashing to manifests.

### Deliverables

- Hash service.
- SHA-256 support initially.
- Optional later BLAKE3 support.
- Changed-during-read detection.
- CLI support for checksum manifests.

### Tasks

1. Implement streaming file hash calculation.
2. Capture size and timestamp before and after hashing.
3. Mark files unstable if metadata changes during hashing.
4. Include checksum algorithm in manifest header.
5. Include checksum in file records.
6. Add CLI option:

```text
AegisSync scan-tree --root <path> --out <manifest> --checksum sha256
```

### Tests

- Known file hash test.
- Large file streaming test with generated file.
- Changed-during-read detection where practical.
- Error handling for locked/unreadable files.

### Exit Criteria

AegisSync can create checksum manifests without loading entire files into memory.

## 6. Phase 3 — Manifest Comparison

### Objective

Compare two manifests and identify differences.

### Deliverables

- Manifest reader.
- Compare service.
- Difference model.
- CLI compare command.

### Compare Modes

- Fast compare: relative path + size + modified timestamp.
- Checksum compare: relative path + size + checksum.

No filesize-only compare mode should be implemented.

### Tasks

1. Implement manifest reading.
2. Implement matching by normalized relative path.
3. Detect missing-left and missing-right files.
4. Detect size differences.
5. Detect modified timestamp differences.
6. Detect checksum differences when available.
7. Produce comparison summary.
8. Add CLI command:

```text
AegisSync compare --left <manifest> --right <manifest> --mode fast
AegisSync compare --left <manifest> --right <manifest> --mode checksum
```

### Tests

- Identical manifests.
- Missing files.
- Extra files.
- Size mismatch.
- Timestamp mismatch.
- Checksum mismatch.
- Unstable/error records.

### Exit Criteria

AegisSync can compare two manifests and produce a structured difference result.

## 7. Phase 4 — Sync Plan Generation

### Objective

Generate a reviewable sync plan from comparison results.

### Deliverables

- Sync plan model.
- Plan builder.
- JSON plan writer/reader.
- CLI plan command.

### Initial Supported Modes

- Verify only.
- One-way left to right.

### Initial Actions

- Copy left to right.
- Replace right with left.
- Report right-only file.
- Skip.

### Tasks

1. Define `SyncPlan` and `SyncAction` models.
2. Map comparison results to proposed actions.
3. Add action reason field.
4. Add action status field.
5. Add plan summary.
6. Add JSON plan serialization.
7. Add CLI command:

```text
AegisSync plan --left <manifest> --right <manifest> --mode left-to-right --out <plan.json>
```

### Tests

- Missing right file becomes copy action.
- Changed right file becomes replace action.
- Right-only file becomes report action by default.
- Identical file produces no action.
- Action reasons are populated.

### Exit Criteria

AegisSync can generate a non-destructive reviewable plan for one-way synchronization.

## 8. Phase 5 — Durable Job State

### Objective

Create a durable job model that can survive service restart and machine shutdown.

### Deliverables

- Sync job model.
- Job state store.
- Action event log.
- Current-state reconstruction.

### Tasks

1. Define `SyncJob`.
2. Define action state enum.
3. Implement job creation from approved plan.
4. Implement append-only action event log.
5. Implement current-state reconstruction from event log.
6. Implement job state folder structure.
7. Implement terminal/non-terminal job detection.

### Suggested Job Folder

```text
%ProgramData%\AegisSync\Jobs\<runId>\
  job.json
  plan.json
  action-events.jsonl
  current-state.json
  logs\
  reports\
```

### Tests

- Create job from plan.
- Append action state event.
- Reconstruct current state.
- Detect finalized actions.
- Detect interrupted actions.

### Exit Criteria

AegisSync can persist and reconstruct job state independently of the UI.

## 9. Phase 6 — Master Service Skeleton

### Objective

Create the FIREBIRD-side master service responsible for job execution.

### Deliverables

- Service host project.
- Master role.
- Console mode.
- Basic job queue.
- Local control interface placeholder.

### Tasks

1. Create `AegisSync.Service` project.
2. Add `--role master` option.
3. Add console mode for debugging.
4. Load non-terminal jobs on startup.
5. Expose basic status query.
6. Accept job submission from CLI or local control file.
7. Implement pause/resume/cancel state flags.

### Tests

- Service starts in master role.
- Service loads existing job.
- Service reports job status.
- Service can pause/resume a queued job.

### Exit Criteria

The master service can own and report durable jobs, even before real transfer execution is implemented.

## 10. Phase 7 — Endpoint Service Skeleton

### Objective

Create the endpoint service role for AEGIS.

### Deliverables

- Endpoint role.
- Job folder watcher or polling loop.
- Job lifecycle directories.
- Path allowlist configuration.

### Job Folder Structure

```text
AegisSyncJobs\incoming
AegisSyncJobs\working
AegisSyncJobs\completed
AegisSyncJobs\failed
```

### Tasks

1. Add `--role endpoint` option.
2. Implement endpoint configuration load.
3. Implement allowlist validation.
4. Implement job folder polling loop.
5. Move incoming job to working.
6. Move completed jobs to completed.
7. Move failed jobs to failed.
8. Add simple `Ping` or `Status` job.

### Tests

- Process simple status job.
- Reject disallowed path.
- Move failed job to failed folder.
- Ignore incomplete `.tmp` job files.

### Exit Criteria

The endpoint service can process safe job files and enforce path allowlists.

## 11. Phase 8 — Staging Path and Ready Marker Protocol

### Objective

Implement destination-volume staging path generation and ready marker protocol.

### Deliverables

- Staging root configuration.
- Staged payload naming.
- Ready marker writer/reader.
- Ready marker validation.

### Tasks

1. Define staging configuration per endpoint/volume.
2. Implement staged payload path generator.
3. Use reserved suffix `.aegissync-part`.
4. Implement ready marker JSON model.
5. Write ready markers as `.tmp`, then rename to `.json`.
6. Endpoint service processes only ready markers.
7. Add failure behavior for missing/invalid staged payloads.

### Tests

- Generate staging path on correct volume.
- Avoid plain `.part` extension semantics.
- Ready marker contains expected metadata.
- Endpoint ignores payload without ready marker.
- Endpoint rejects invalid ready marker path.

### Exit Criteria

AegisSync has a safe protocol for declaring staged payloads complete.

## 12. Phase 9 — Streaming Transfer with Source Hash

### Objective

Implement file transfer through the master service with source hash calculation during streaming.

### Deliverables

- Streaming file copier.
- Source hash during transfer.
- Source metadata before/after validation.
- Transfer action event logging.

### Tasks

1. Implement streaming copy from source to staged payload path.
2. Compute source hash during read.
3. Capture source size/timestamp before transfer.
4. Capture source size/timestamp after transfer.
5. Mark action unstable if source changed during transfer.
6. Write ready marker only if transfer completed and source was stable.
7. Log action states.

### Tests

- Copy file to staging.
- Compute expected hash during transfer.
- Detect changed source metadata.
- Do not write ready marker if transfer fails.
- Redo interrupted transfer from beginning.

### Exit Criteria

The master service can transfer one file to staging and produce a valid ready marker with expected source hash.

## 13. Phase 10 — Endpoint Verification and Finalization

### Objective

Allow the endpoint service to verify staged payloads locally and finalize successful files.

### Deliverables

- Verify staged file operation.
- Local destination hash calculation.
- Finalization operation.
- Failed file handling.
- Completed/failed result artifacts.

### Tasks

1. Endpoint service detects ready marker.
2. Validate paths against allowlist.
3. Validate staged file exists.
4. Validate staged file size.
5. Hash staged payload locally.
6. Compare staged hash to expected source hash.
7. Move mismatches to failed area.
8. For matches, create final destination folder if needed.
9. Quarantine existing destination if configured.
10. Move staged payload into final path.
11. Set final timestamp.
12. Write completed result.

### Tests

- Verify matching staged file.
- Detect checksum mismatch.
- Move mismatch to failed area.
- Finalize verified file.
- Preserve timestamp.
- Reject path outside allowlist.
- Report finalization failure.

### Exit Criteria

The endpoint service can safely verify and finalize staged files.

## 14. Phase 11 — Master/Endpoint Coordination

### Objective

Connect master service execution to endpoint service results.

### Deliverables

- Endpoint job/result client.
- Result polling.
- Action state update from endpoint result.
- Error handling.

### Tasks

1. Master service writes ready marker/job to endpoint folder.
2. Master service records action as awaiting endpoint verification.
3. Master service polls completed/failed result folders.
4. Master service updates action state from endpoint result.
5. Master service handles timeout or endpoint unavailable states.
6. Master service includes endpoint result in job report data.

### Tests

- Successful endpoint result updates action to finalized.
- Failed endpoint result updates action to failed.
- Missing result keeps action pending.
- Service restart reconciles existing endpoint result.

### Exit Criteria

A file can move from approved action to copied, endpoint-verified, finalized, and recorded as complete.

## 15. Phase 12 — Job-Level Resume

### Objective

Implement resume behavior for interrupted jobs.

### Deliverables

- Startup recovery.
- Action-state reconciliation.
- Retry behavior for interrupted transfers.
- Pending endpoint result reconciliation.

### Tasks

1. Load non-terminal jobs on master service startup.
2. Rebuild action states from event log.
3. Query endpoint result folders for actions awaiting result.
4. Mark finalized actions complete.
5. Mark interrupted copy actions for retry.
6. Handle orphaned partial staged files.
7. Add manual/automatic resume policy.

### Tests

- Resume after interruption before ready marker.
- Resume after ready marker before endpoint result.
- Resume after endpoint completed but master not updated.
- Do not repeat finalized actions.
- Redo interrupted file from beginning.

### Exit Criteria

AegisSync can survive service/machine interruption at job level.

## 16. Phase 13 — Basic Report Generation

### Objective

Produce human-readable and machine-readable reports from comparison, execution, endpoint verification, and job state.

### Deliverables

- Markdown or HTML report writer.
- JSON summary writer.
- Report output from completed job.

### Tasks

1. Define report summary model.
2. Generate action count summaries.
3. Generate per-folder-pair summaries.
4. Generate detailed action tables.
5. Include errors and unstable files.
6. Include endpoint verification and finalization results.
7. Save reports to a timestamped report folder.

### Tests

- Report contains expected summary counts.
- Report includes mismatches.
- Report includes skipped/error files.
- Report includes endpoint verification results.

### Exit Criteria

AegisSync can produce readable reports from a completed service-run job.

## 17. Phase 14 — Profile Storage

### Objective

Save and load sync profiles containing multiple folder pairs.

### Deliverables

- JSON profile format.
- Profile repository.
- Profile validation.
- CLI support for profile-based runs.

### Tasks

1. Define profile JSON schema informally or formally.
2. Implement profile load/save.
3. Validate folder pair settings.
4. Support multiple enabled folder pairs in a run.
5. Generate combined plan across folder pairs.

### Tests

- Load profile with one folder pair.
- Load profile with multiple folder pairs.
- Reject invalid compare mode.
- Reject invalid sync mode.
- Disabled pairs are ignored.

### Exit Criteria

AegisSync can run compare/plan workflows from saved profiles.

## 18. Phase 15 — Preflight Validation

### Objective

Add robust validation before compare and sync stages.

### Deliverables

- Preflight service.
- Warning/error model.
- CLI and GUI-consumable preflight result.

### Tasks

1. Check path accessibility.
2. Check nested path hazards.
3. Check destination creatability by endpoint service.
4. Check staging/job/report folder writability.
5. Check free space where practical.
6. Check endpoint service availability.
7. Check path allowlists when using endpoint service.

### Tests

- Missing source path.
- Missing destination path.
- Destination inside source.
- Source inside destination.
- Unwritable report path.
- Endpoint path not allowlisted.

### Exit Criteria

AegisSync can warn or stop before unsafe or impossible runs.

## 19. Phase 16 — WPF GUI Skeleton

### Objective

Create the first GUI around profiles, folder pairs, compare, plan review, and master service status.

### Deliverables

- WPF application shell.
- Profile list/load/save.
- Folder pair grid.
- Compare button.
- Plan review grid.
- Master service status display.

### Tasks

1. Create WPF project.
2. Add profile selection UI.
3. Add folder pair list.
4. Add folder pair editor.
5. Add compare command.
6. Display plan summary.
7. Display action list.
8. Add filters by action/status/folder pair.
9. Display local master service connection/status.

### Initial GUI Actions

- Create profile.
- Load profile.
- Save profile.
- Add folder pair.
- Edit folder pair.
- Run compare.
- View plan.
- Mark actions skipped.

### Tests

Prefer view-model tests for:

- Loading profiles.
- Adding/removing folder pairs.
- Running compare command through mocked services.
- Filtering action list.
- Displaying master service status.

### Exit Criteria

The GUI can load a profile, run compare, show a reviewable action plan, and detect the master service.

## 20. Phase 17 — GUI Job Submission and Monitoring

### Objective

Allow the GUI to submit approved plans to the master service and monitor execution.

### Deliverables

- Submit job button.
- Start/pause/resume/cancel controls.
- Progress display.
- Verification display.
- Open report command.

### Tasks

1. Add approve/skip controls.
2. Submit approved plan to master service.
3. Start job through master service.
4. Show execution progress.
5. Show endpoint verification/finalization progress.
6. Show final summary.
7. Open report after run.
8. Disable unsafe UI actions during execution.

### Tests

- View-model job submission flow.
- Progress updates.
- Pause/resume state display.
- Error state display.
- Report open command behavior, where testable.

### Exit Criteria

The GUI can complete a one-way verified sync run through the master and endpoint services.

## 21. Phase 18 — Deep Verify All Files

### Objective

Support full checksum verification of all files in enabled folder pairs.

### Deliverables

- Deep verification mode.
- Full manifest generation on both sides.
- Full checksum comparison report.

### Tasks

1. Add UI option for deep verify all files.
2. Add CLI option for deep verify.
3. Generate checksum manifests for all files.
4. Use endpoint service for remote-side hashing.
5. Compare all files by checksum.
6. Report all mismatches.

### Tests

- Deep verify identical trees.
- Deep verify same-size corruption.
- Deep verify missing file.
- Deep verify extra file.

### Exit Criteria

AegisSync can perform a full checksum audit of configured folder pairs.

## 22. Phase 19 — Quarantine and Rename Incoming

### Objective

Add safer alternatives to deletion and overwrite ambiguity.

### Deliverables

- Quarantine support.
- Rename incoming as numbered duplicate support.
- GUI controls for these actions.

### Tasks

1. Implement quarantine path generation.
2. Move files to quarantine while preserving relative path.
3. Implement numbered duplicate name generation.
4. Add plan actions for quarantine and rename incoming.
5. Add GUI actions.
6. Include quarantine and rename actions in reports.

### Tests

- Quarantine file.
- Quarantine preserves relative path.
- Rename incoming to `(1)`.
- Increment to `(2)` when `(1)` exists.
- Report renamed files.

### Exit Criteria

The user can safely preserve existing files and incoming variants without ambiguous “keep both” behavior.

## 23. Phase 20 — One-Way Right-to-Left

### Objective

Add one-way sync in the reverse direction.

### Deliverables

- Right-to-left plan generation.
- AEGIS local source hashing.
- FIREBIRD-local staging and finalization.
- Right-to-left verification.

### Tasks

1. Generalize one-way plan builder direction.
2. Ask AEGIS endpoint service to hash AEGIS source files locally.
3. FIREBIRD master service copies files from AEGIS over SMB once.
4. FIREBIRD master service writes to FIREBIRD destination-volume staging.
5. FIREBIRD master service hashes local staged payload.
6. FIREBIRD master service finalizes locally if hashes match.
7. Ensure authoritative side is never modified.
8. Update GUI labels clearly.
9. Add tests mirroring left-to-right behavior.

### Tests

- Missing left file copied from right.
- Changed left file replaced from right.
- Left-only file reported by default.
- Right side remains unmodified.
- AEGIS source hash is computed locally by endpoint service.

### Exit Criteria

AegisSync supports verified one-way synchronization in both directions.

## 24. Phase 21 — Baseline State for Two-Way Sync

### Objective

Create stored baseline state needed for safe two-way synchronization.

### Deliverables

- Baseline state model.
- Baseline initialization command.
- Baseline persistence.
- Baseline comparison logic.

### Baseline Data

For each tracked file:

- Relative path.
- Last known left checksum.
- Last known right checksum.
- Last successful sync timestamp.
- Last known size and timestamps.

### Tasks

1. Define baseline state format.
2. Implement baseline initialization.
3. Implement baseline update after successful sync.
4. Detect changed-left-only.
5. Detect changed-right-only.
6. Detect changed-both conflict.
7. Detect deletion ambiguity.

### Tests

- Initialize baseline.
- Detect left-only change.
- Detect right-only change.
- Detect both changed.
- Detect left deletion.
- Detect right deletion.
- Detect ambiguous state without baseline.

### Exit Criteria

AegisSync can reason about two-way changes using previous synchronized state.

## 25. Phase 22 — Two-Way Sync Plan Generation

### Objective

Generate reviewable two-way sync plans using baseline state.

### Deliverables

- Two-way plan builder.
- Conflict records.
- GUI conflict display.

### Tasks

1. Implement two-way plan generation.
2. Surface conflicts explicitly.
3. Require user decision for changed-both files.
4. Require user decision or policy for delete-vs-add ambiguity.
5. Prevent automatic destructive actions by default.

### Tests

- Changed left only generates copy left-to-right.
- Changed right only generates copy right-to-left.
- Changed both generates conflict.
- Deleted left only follows configured safe policy.
- Deleted right only follows configured safe policy.

### Exit Criteria

AegisSync can generate two-way plans safely, without silently resolving conflicts.

## 26. Phase 23 — Two-Way Sync Execution

### Objective

Execute approved two-way sync plans.

### Deliverables

- Two-way executor support.
- Conflict resolution execution.
- Baseline update after successful verification.

### Tasks

1. Execute approved two-way copy actions.
2. Execute rename incoming actions.
3. Execute quarantine actions.
4. Verify modified/new files.
5. Update baseline only for successfully verified files.
6. Keep unresolved conflicts in state/report.

### Tests

- Execute left-to-right action in two-way plan.
- Execute right-to-left action in two-way plan.
- Do not execute unresolved conflict.
- Update baseline after verified success.
- Do not update baseline after mismatch.

### Exit Criteria

AegisSync supports safe, baseline-driven two-way synchronization.

## 27. Phase 24 — Hardening and Operational Polish

### Objective

Improve reliability, usability, and long-running operation behavior.

### Deliverables

- Better progress reporting.
- Cancellation support.
- Resume support polish.
- Log viewer or report history.
- Improved error messages.

### Tasks

1. Add cancellation tokens throughout long-running operations.
2. Add pause/cancel behavior in GUI and service.
3. Add retry options for transient failures.
4. Add report history screen.
5. Add cleanup for old temp files.
6. Add cleanup for old job files.
7. Add cleanup for abandoned staged payloads.
8. Add optional throttling.
9. Add low-priority mode.

### Tests

- Cancel scan.
- Cancel copy.
- Cancel hash job.
- Resume or rerun after interruption.
- Temp cleanup.
- Abandoned staged payload cleanup.

### Exit Criteria

AegisSync is comfortable and safe for large real-world runs.

## 28. Recommended First Milestone

The first practical milestone should be:

```text
AegisSync can scan two local folders, compare them, generate a one-way left-to-right plan, create a durable job,
execute missing/changed file copies through the master service, verify copied files with checksums, and produce a report.
```

This milestone does not require:

- WPF GUI polish.
- Remote AEGIS service.
- Two-way sync.
- Quarantine.
- Deep verify all files.

It proves the core engine and job model.

## 29. Recommended Second Milestone

The second practical milestone should be:

```text
AegisSync can perform FIREBIRD-to-AEGIS staged transfer with the FIREBIRD master service, AEGIS endpoint service,
ready markers, endpoint-local verification, endpoint-side finalization, and job-level resume.
```

This proves the main architectural advantage over FreeFileSync for the FIREBIRD-to-AEGIS workflow.

## 30. Recommended Third Milestone

The third practical milestone should be:

```text
AegisSync can perform the same verified one-way workflow from a saved profile through a WPF GUI.
```

This proves usability.

## 31. Risk Register

### Risk 1 — Two-Way Sync Complexity

Two-way synchronization is much more complex than one-way synchronization.

Mitigation:

- Delay two-way sync.
- Require baseline state.
- Surface conflicts explicitly.

### Risk 2 — Accidental Deletion

A sync tool can become dangerous if deletion is too easy.

Mitigation:

- No deletion by default.
- Prefer report or quarantine.
- Require explicit user action for deletion.

### Risk 3 — Files Changing During Sync

Files may change while being scanned, hashed, or copied.

Mitigation:

- Capture metadata before and after reads.
- Revalidate before copy.
- Mark unstable files.

### Risk 4 — Network Verification Bottleneck

Reading destination files over the network defeats the purpose.

Mitigation:

- Use endpoint service/job-folder design.
- Transfer manifests and result files, not destination file contents.

### Risk 5 — Overbuilding

The project could grow into an overly broad general-purpose sync suite.

Mitigation:

- Focus first on verified one-way synchronization.
- Add features only after core workflows are stable.

### Risk 6 — Partial Copy Artifacts

Interrupted copies may leave corrupt files.

Mitigation:

- Copy to staged payload files.
- Use ready markers.
- Finalize only after checksum verification.
- Report and clean abandoned staged files.

### Risk 7 — Service Coordination Complexity

Master/endpoint service coordination may become complex.

Mitigation:

- Use simple file-based job folders initially.
- Persist per-action state.
- Make every state transition inspectable.

## 32. Suggested Initial Backlog

### Foundation

- Create solution and projects.
- Define domain model.
- Implement path normalization.
- Add test project.

### Manifest

- Implement file scanner.
- Implement JSONL manifest writer.
- Add metadata scan CLI.
- Add checksum scan CLI.

### Compare and Plan

- Implement manifest reader.
- Implement fast compare.
- Implement checksum compare.
- Implement one-way plan builder.
- Implement plan serialization.

### Job and Services

- Implement durable job store.
- Implement master service skeleton.
- Implement endpoint service skeleton.
- Implement job-folder protocol.

### Transfer and Verify

- Implement destination-volume staging.
- Implement streaming copy with source hash.
- Implement ready markers.
- Implement endpoint verification.
- Implement endpoint finalization.
- Implement job-level resume.

### GUI

- Implement profile editor.
- Implement folder pair list.
- Implement compare and plan review.
- Implement service status/control.
- Implement execute and verify workflow.

## 33. Development Advice

Keep the core engine independent from WPF. The GUI should orchestrate application services and display state, but it should not contain synchronization logic.

Keep the services testable in console mode before installing them as Windows Services.

Keep files and reports inspectable. JSON, JSON Lines, HTML, and Markdown are more useful than opaque binary state during early development and troubleshooting.

Use small generated test files for normal tests and reserve multi-gigabyte tests for manual or optional stress testing.

Build one-way sync until it is boringly reliable before moving into two-way sync.
