# AegisSync Staged Implementation Plan

## 1. Guiding strategy

Build AegisSync in stages, with each stage producing a useful and testable result.

Start with the core engine, durable job model, and service-based execution path before investing heavily in GUI polish.

Strategy:

1. Build the data model and manifest tooling.
2. Build comparison and plan generation.
3. Build durable job state.
4. Build FIREBIRD master service execution.
5. Build AEGIS endpoint service verification/finalization.
6. Build safe staged transfer with source hash during transfer.
7. Add job-level resumability.
8. Add GUI workflows around proven services.
9. Add advanced safety features.
10. Add two-way synchronization only after baseline state exists.

The first stable release targets verified one-way synchronization, not full two-way sync.

## 2. Proposed solution structure

```text
AegisSync.Domain
AegisSync.Application
AegisSync.Infrastructure
AegisSync.Service
AegisSync.Cli
AegisSync.Presentation
AegisSync
AegisSync.Tests
```

Target .NET 10. Use `net10.0` for non-Windows libraries and console projects where possible; use `net10.0-windows` for WPF and Windows-specific projects.

The service should support installed Windows Service mode and development console mode:

```text
AegisSync.Service.exe --console --role master
AegisSync.Service.exe --console --role endpoint
```

## 3. Phase 0 — Foundation

Objective: establish solution structure, domain model, and test infrastructure.

Deliverables:

- Visual Studio solution.
- Core projects.
- Unit test project.
- Basic domain types.
- Basic file/path abstractions.
- Initial coding conventions.

Key types:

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

Exit criteria: the solution builds, tests run, and the core domain model can represent a profile with multiple folder pairs and planned actions.

## 4. Phase 1 — Manifest generation

Objective: scan a folder tree and write a durable manifest.

Deliverables:

- File scanner.
- Metadata manifest writer.
- JSON Lines manifest format.
- CLI command to scan a folder.

Initial manifest records should include header, file, error, and footer records. File records include relative path, size, last modified UTC timestamp, optional checksum, and status.

Exit criteria: AegisSync can scan a folder tree and produce a readable JSONL manifest with metadata records.

## 5. Phase 2 — Checksum support

Objective: add content hashing to manifests.

Deliverables:

- Streaming hash service.
- SHA-256 support initially.
- Optional later BLAKE3 support.
- Changed-during-read detection.
- CLI support for checksum manifests.

Exit criteria: AegisSync can create checksum manifests without loading entire files into memory.

## 6. Phase 3 — Manifest comparison

Objective: compare two manifests and identify differences.

Compare modes:

- Fast compare: relative path + size + modified timestamp.
- Checksum compare: relative path + size + checksum.

No filesize-only compare mode should be implemented.

Exit criteria: AegisSync can compare two manifests and produce a structured difference result.

## 7. Phase 4 — Sync plan generation

Objective: generate a reviewable sync plan from comparison results.

Initial supported modes:

- Verify only.
- One-way left to right.

Initial actions:

- Copy left to right.
- Replace right with left.
- Report right-only file.
- Skip.

Exit criteria: AegisSync can generate a non-destructive reviewable plan for one-way synchronization.

## 8. Phase 5 — Durable job state

Objective: create a durable job model that survives service restart and machine shutdown.

Deliverables:

- Sync job model.
- Job state store.
- Append-only action event log.
- Current-state reconstruction.

Suggested job folder:

```text
%ProgramData%\AegisSync\Jobs\<runId>\
  job.json
  plan.json
  action-events.jsonl
  current-state.json
  logs\
  reports\
```

Exit criteria: AegisSync can persist and reconstruct job state independently of the UI.

## 9. Phase 6 — Master service skeleton

Objective: create the FIREBIRD-side master service responsible for job execution.

Deliverables:

- Service host project.
- Master role.
- Console mode.
- Basic job queue.
- Local control interface placeholder.

Exit criteria: the master service can own and report durable jobs before real transfer execution is implemented.

## 10. Phase 7 — Endpoint service skeleton

Objective: create the endpoint service role for AEGIS.

Deliverables:

- Endpoint role.
- Job folder watcher or polling loop.
- Job lifecycle directories.
- Path allowlist configuration.

Job folder structure:

```text
AegisSyncJobs\
  incoming\
  working\
  completed\
  failed\
```

Exit criteria: the endpoint service can process safe job files and enforce path allowlists.

## 11. Phase 8 — Staging path and ready marker protocol

Objective: implement destination-volume staging path generation and ready marker protocol.

Deliverables:

- Staging root configuration.
- Staged payload naming.
- Reserved suffix `.aegissync-part`.
- Ready marker writer/reader.
- Ready marker validation.

Exit criteria: AegisSync has a safe protocol for declaring staged payloads complete.

## 12. Phase 9 — Streaming transfer with source hash

Objective: implement file transfer through the master service with source hash calculation during streaming.

Deliverables:

- Streaming file copier.
- Source hash during transfer.
- Source metadata before/after validation.
- Transfer action event logging.

Exit criteria: the master service can transfer one file to staging and produce a valid ready marker with expected source hash.

## 13. Phase 10 — Endpoint verification and finalization

Objective: allow the endpoint service to verify staged payloads locally and finalize successful files.

Deliverables:

- Verify staged file operation.
- Local hash calculation.
- Finalization operation.
- Failed file handling.
- Completed/failed result artifacts.

Exit criteria: the endpoint service can safely verify and finalize staged files.

## 14. Phase 11 — Master/endpoint coordination

Objective: connect master service execution to endpoint service results.

Deliverables:

- Endpoint job/result client.
- Result polling.
- Action state update from endpoint result.
- Error handling.

Exit criteria: a file can move from approved action to copied, endpoint-verified, finalized, and recorded as complete.

## 15. Phase 12 — Job-level resume

Objective: implement resume behavior for interrupted jobs.

Deliverables:

- Startup recovery.
- Action-state reconciliation.
- Retry behavior for interrupted transfers.
- Pending endpoint result reconciliation.

Exit criteria: AegisSync can survive service/machine interruption at job level.

## 16. Phase 13 — Basic report generation

Objective: produce human-readable and machine-readable reports from comparison, execution, endpoint verification, and job state.

Exit criteria: AegisSync can produce readable reports from a completed service-run job.

## 17. Phase 14 — Profile storage

Objective: save and load sync profiles containing multiple folder pairs.

Deliverables:

- JSON profile format.
- Profile repository.
- Profile validation.
- CLI support for profile-based runs.

Exit criteria: AegisSync can run compare/plan workflows from saved profiles.

## 18. Phase 15 — Preflight validation

Objective: add robust validation before compare and sync stages.

Checks include path accessibility, nested path hazards, destination creatability, staging/job/report writability, free space where practical, endpoint availability, and path allowlists.

Exit criteria: AegisSync can warn or stop before unsafe or impossible runs.

## 19. Phase 16 — WPF GUI skeleton

Objective: create the first GUI around profiles, folder pairs, compare, plan review, and master service status.

Initial GUI actions:

- Create/load/save profile.
- Add/edit/remove/enable/disable folder pair.
- Run compare.
- View plan.
- Filter actions.
- Mark actions skipped.
- Display local master service connection/status.

Exit criteria: the GUI can load a profile, run compare, show a reviewable action plan, and detect the master service.

## 20. Phase 17 — GUI job submission and monitoring

Objective: allow the GUI to submit approved plans to the master service and monitor execution.

Deliverables:

- Submit/start controls.
- Pause/resume/cancel/retry controls.
- Progress display.
- Verification display.
- Open report command.

Exit criteria: the GUI can complete a one-way verified sync run through the master and endpoint services.

## 21. Phase 18 — Deep verify all files

Objective: support full checksum verification of all files in enabled folder pairs.

Exit criteria: AegisSync can perform a full checksum audit of configured folder pairs.

## 22. Phase 19 — Quarantine and rename incoming

Objective: add safer alternatives to deletion and overwrite ambiguity.

Deliverables:

- Quarantine support.
- Rename incoming as numbered duplicate support.
- GUI controls and report entries for these actions.

Exit criteria: the user can safely preserve existing files and incoming variants without ambiguous “keep both” behavior.

## 23. Phase 20 — One-way right-to-left

Objective: add verified one-way sync in the reverse direction.

Exit criteria: AegisSync supports verified one-way synchronization in both directions.

## 24. Phase 21 — Baseline state for two-way sync

Objective: create stored baseline state needed for safe two-way synchronization.

Baseline data includes relative path, last known left/right checksum, last successful sync timestamp, and last known size/timestamps.

Exit criteria: AegisSync can reason about two-way changes using previous synchronized state.

## 25. Phase 22 — Two-way sync plan generation

Objective: generate reviewable two-way sync plans using baseline state and explicit conflict records.

Exit criteria: AegisSync can generate two-way plans safely without silently resolving conflicts.

## 26. Phase 23 — Two-way sync execution

Objective: execute approved two-way sync plans and update baseline only after successful verification.

Exit criteria: AegisSync supports safe, baseline-driven two-way synchronization.

## 27. Phase 24 — Hardening and operational polish

Objective: improve reliability, usability, and long-running operation behavior.

Topics include progress reporting, cancellation, retry, report history, cleanup, optional throttling, low-priority mode, and operational messages.

Exit criteria: AegisSync is comfortable and safe for large real-world runs.

## 28. Recommended milestones

### First practical milestone

```text
AegisSync can scan two local folders, compare them, generate a one-way left-to-right plan, create a durable job, execute missing/changed file copies through the master service, verify copied files with checksums, and produce a report.
```

This does not require WPF polish, remote AEGIS service, two-way sync, quarantine, or deep verify all files.

### Second practical milestone

```text
AegisSync can perform FIREBIRD-to-AEGIS staged transfer with the FIREBIRD master service, AEGIS endpoint service, ready markers, endpoint-local verification, endpoint-side finalization, and job-level resume.
```

### Third practical milestone

```text
AegisSync can perform the same verified one-way workflow from a saved profile through a WPF GUI.
```

## 29. Risk register

- **Two-way sync complexity**: delay two-way sync; require baseline state; surface conflicts explicitly.
- **Accidental deletion**: no deletion by default; prefer report or quarantine; require explicit user action for deletion.
- **Files changing during sync**: capture metadata before/after reads; revalidate before copy; mark unstable files.
- **Network verification bottleneck**: use endpoint hashing; transfer manifests and result files instead of destination content.
- **Overbuilding**: focus first on verified one-way sync.
- **Partial copy artifacts**: stage payloads; use ready markers; finalize only after checksum verification.
- **Service coordination complexity**: use simple file-based job folders first; persist per-action state; make every state transition inspectable.
