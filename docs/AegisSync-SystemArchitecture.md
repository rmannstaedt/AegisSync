# AegisSync System Architecture

## 1. Purpose

This document describes the runtime architecture, service roles, communication paths, transfer lifecycle, and resumability model for AegisSync.

It complements the design and requirements documents by focusing on how the system runs in practice.

## 2. Primary Deployment Topology

The initial deployment topology is designed around FIREBIRD and AEGIS.

```text
FIREBIRD
  AegisSync UI
  AegisSync Service — master role

AEGIS
  AegisSync Service — endpoint role
```

The UI is the control surface. It does not perform long-running transfers itself.

The FIREBIRD service is the master executor. It owns jobs, transfers files, persists state, coordinates with endpoint services, and resumes interrupted jobs.

The AEGIS service is the endpoint verifier/finalizer. It hashes local files, verifies staged payloads, finalizes verified files into destination paths, and writes result artifacts.

## 3. High-Level Responsibility Model

```text
AegisSync UI
  - Profiles
  - Plan review
  - Job approval
  - Pause/resume/cancel
  - Status display
  - Report viewing

FIREBIRD Master Service
  - Durable job execution
  - File transfer
  - Source hash during transfer
  - Endpoint coordination
  - Job resume
  - Report data aggregation

AEGIS Endpoint Service
  - Local path allowlist enforcement
  - Staged payload verification
  - Local destination hashing
  - Finalization into destination path
  - Failed-file handling
  - Endpoint result writing
```

## 4. Communication Paths

### 4.1 UI to FIREBIRD Master Service

The UI should communicate with the local master service through a local control channel.

Candidate mechanisms:

- Named pipes.
- Localhost HTTP.
- gRPC over named pipes or localhost.
- File-based control folders for early prototypes.

Recommended early approach:

```text
Named pipe or localhost HTTP for UI-to-master-service control.
```

This gives responsive local status/control without introducing remote network API complexity.

### 4.2 FIREBIRD Master Service to AEGIS Endpoint Service

The initial remote communication model should be file-based through SMB shares.

```text
FIREBIRD master service writes:
  - staged payloads
  - ready markers
  - endpoint job files

AEGIS endpoint service writes:
  - completed result files
  - failed result files
  - endpoint manifests
```

This keeps remote communication inspectable and avoids custom network protocol work in early versions.

## 5. Shared Folder Model on AEGIS

AEGIS should expose controlled shares for AegisSync operations.

Example:

```text
\\AEGIS\AegisSyncJobs
\\AEGIS\AegisSyncStaging_H
\\AEGIS\AegisSyncResults
```

The FIREBIRD service should not require direct write access to final backup folders.

Preferred permission model:

```text
FIREBIRD master service:
  can write staged payloads
  can write ready markers and job files
  can read completed/failed result files

AEGIS endpoint service:
  can read/write staging
  can read/write final destination roots
  can read/write quarantine
  can read/write job/result folders
```

This reduces the risk of accidental or unauthorized modification of finalized backup files.

## 6. Endpoint Job Folder Structure

Each endpoint service should use a job folder structure like:

```text
AegisSyncJobs\
  incoming\
  working\
  completed\
  failed\
```

Job file lifecycle:

```text
incoming -> working -> completed
incoming -> working -> failed
```

The endpoint service should claim a job by moving it from `incoming` to `working` before processing.

## 7. Destination-Volume Staging

Large payload files should be staged on the same volume as the final destination path.

Example:

```text
Final destination:
  H:\FireBirdBackup\D\VideoProjects\Film.mov

Staging root:
  H:\.AegisSyncStaging\
```

Staging on the same volume allows finalization to use a same-volume move/rename rather than a second full copy.

## 8. Staging Folder Structure

Example staging structure:

```text
H:\.AegisSyncStaging\
  incoming\
  working\
  failed\
  abandoned\
  logs\
```

A staged payload may use a name like:

```text
<runId>.<actionId>.<sanitized-original-name>.aegissync-part
```

Example:

```text
20260515T150000Z.A001.Film.mov.aegissync-part
```

AegisSync should not rely on plain `.part` extension replacement because user files may legitimately have `.part` as their extension.

## 9. Ready Marker Protocol

Endpoint services must not process staged files until they are explicitly declared complete.

Safe transfer sequence:

```text
1. FIREBIRD master service creates staged payload file.
2. FIREBIRD master service streams source bytes into staged payload.
3. FIREBIRD master service computes source hash during the stream where practical.
4. FIREBIRD master service closes the staged payload.
5. FIREBIRD master service writes <actionId>.ready.json.tmp.
6. FIREBIRD master service renames it to <actionId>.ready.json.
7. AEGIS endpoint service processes only .ready.json markers.
```

The ready marker should contain all metadata needed to verify and finalize the staged payload.

Example:

```json
{
  "runId": "20260515T150000Z",
  "actionId": "A001",
  "operation": "VerifyAndFinalizeStagedFile",
  "relativePath": "VideoProjects/Film.mov",
  "stagedPayloadPath": "H:\\.AegisSyncStaging\\incoming\\20260515T150000Z.A001.Film.mov.aegissync-part",
  "finalPath": "H:\\FireBirdBackup\\D\\VideoProjects\\Film.mov",
  "expectedSize": 48293818291,
  "hashAlgorithm": "SHA-256",
  "expectedSourceHash": "...",
  "finalizationMode": "ReplaceExisting",
  "quarantineExisting": true
}
```

## 10. Transfer Lifecycle: FIREBIRD to AEGIS

For one-way FIREBIRD-to-AEGIS sync:

```text
1. UI approves plan.
2. FIREBIRD master service creates durable job.
3. FIREBIRD master service opens local source file.
4. FIREBIRD master service records source metadata before transfer.
5. FIREBIRD master service streams source to AEGIS destination-volume staging.
6. FIREBIRD master service computes source hash during streaming.
7. FIREBIRD master service records source metadata after transfer.
8. If source changed during transfer, action fails or is retried later.
9. FIREBIRD master service writes ready marker.
10. AEGIS endpoint service claims ready marker.
11. AEGIS endpoint service hashes staged payload locally.
12. AEGIS endpoint service compares staged hash with expected source hash.
13. If mismatch: move payload to failed area and write failure result.
14. If match: finalize staged payload into final destination path.
15. AEGIS endpoint service writes completed result.
16. FIREBIRD master service reads result and updates job state.
17. UI displays updated status.
```

## 11. Transfer Lifecycle: AEGIS to FIREBIRD

For reverse-direction sync where AEGIS is source and FIREBIRD is destination:

```text
1. UI approves plan.
2. FIREBIRD master service asks AEGIS endpoint service to hash source file locally.
3. AEGIS endpoint service writes source hash result.
4. FIREBIRD master service reads source file from AEGIS over SMB once.
5. FIREBIRD master service writes to FIREBIRD local destination-volume staging.
6. FIREBIRD master service hashes staged payload locally.
7. FIREBIRD master service compares local staged hash with AEGIS source hash.
8. If mismatch: move payload to failed area and report failure.
9. If match: finalize locally into FIREBIRD destination path.
```

This preserves the rule that the FIREBIRD master service performs transfers while still ensuring source hashes are calculated on the source endpoint.

## 12. Per-Action State Model

Suggested action states:

```text
Planned
Approved
WaitingForExecution
CopyingToStaging
CopyInterrupted
CopiedToStaging
ReadyForDestinationVerification
DestinationVerificationQueued
DestinationVerifying
DestinationVerificationFailed
DestinationVerificationSucceeded
FinalizationQueued
Finalizing
Finalized
Skipped
Failed
Cancelled
```

State transitions should be persisted as append-only events.

Example:

```jsonl
{"utc":"2026-05-15T15:12:01Z","actionId":"A001","state":"CopyingToStaging"}
{"utc":"2026-05-15T15:42:18Z","actionId":"A001","state":"CopiedToStaging","sourceHash":"..."}
{"utc":"2026-05-15T15:42:19Z","actionId":"A001","state":"ReadyForDestinationVerification"}
{"utc":"2026-05-15T16:03:44Z","actionId":"A001","state":"Finalized","destinationHash":"..."}
```

## 13. Job-Level Resume

AegisSync supports job-level resume, not initial partial-file resume.

On restart, the FIREBIRD master service should:

1. Load non-terminal jobs.
2. Rebuild current action states from durable event logs.
3. Check endpoint completed/failed folders for unresolved remote results.
4. Mark finalized actions complete.
5. Mark interrupted transfer actions for retry.
6. Leave failed actions failed unless retry policy says otherwise.
7. Resume automatically or wait for user depending on job policy.

Interrupted individual file transfers should be redone from the beginning.

## 14. Failure Scenarios

### 14.1 FIREBIRD Stops Mid-File

Likely result:

```text
AEGIS has .aegissync-part payload but no ready marker.
```

Behavior:

- Endpoint service ignores the payload.
- Master service retries the file from the beginning on resume.
- Old partial file may be removed or moved to abandoned area.

### 14.2 AEGIS Stops After Ready Marker

Likely result:

```text
Ready marker exists but endpoint job is unfinished.
```

Behavior:

- AEGIS endpoint service resumes processing on startup.
- FIREBIRD master service waits or polls for result.

### 14.3 AEGIS Finalizes but FIREBIRD Does Not See Result

Likely result:

```text
Completed result exists but master has not processed it.
```

Behavior:

- FIREBIRD master service reads completed result on resume.
- Action becomes finalized.

### 14.4 Checksum Mismatch

Behavior:

- Endpoint service moves payload to failed area.
- Failure metadata is written.
- Master service marks action failed.
- Optional repair plan can include the action later.

## 15. Failed Payload Handling

Failed staged files should be stored with metadata.

Example:

```text
H:\.AegisSyncStaging\failed\20260515T150000Z\A001\
  payload.aegissync-failed
  failure.json
```

`failure.json` should include:

- Run ID.
- Action ID.
- Relative path.
- Failure stage.
- Expected hash.
- Actual hash, if available.
- Expected size.
- Actual size, if available.
- Error message.

## 16. Path Allowlist Model

Endpoint services must enforce local allowlists.

Example:

```json
{
  "allowedRoots": [
    "H:\\FireBirdBackup",
    "H:\\.AegisSyncStaging",
    "G:\\FireBirdBackup",
    "G:\\.AegisSyncStaging"
  ]
}
```

A job requesting paths outside the allowlist must fail before any file operation.

## 17. Recommended Early Implementation Strategy

Implement in this order:

1. Core domain model.
2. Manifest scan/hash.
3. Compare and plan generation.
4. Master service skeleton with durable job state.
5. Endpoint service skeleton with job-folder processing.
6. Staged transfer with source hash during stream.
7. Ready marker processing.
8. Endpoint verification and finalization.
9. Job-level resume.
10. WPF UI status/control integration.

## 18. Security Principles

- Do not execute arbitrary remote commands.
- Do not allow endpoint jobs outside configured roots.
- Do not finalize staged files without checksum match.
- Do not process staged payloads without ready markers.
- Do not require FIREBIRD to have direct write access to final AEGIS backup folders where staging/finalization can avoid it.
- Do not delete by default.
