# AegisSync System Architecture

## 1. Purpose

This document describes how AegisSync runs in practice: runtime topology, service roles, communication paths, transfer lifecycle, and resumability model.

It complements the design and requirements documents. Product meaning belongs in `docs/AegisSync-Design.md`; formal requirements and numbered rules
belong in the requirements/rule catalogs.

## 2. Primary deployment topology

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - orchestrator role
  AegisSync Service - endpoint role for FIREBIRD-local roots

AEGIS
  AegisSync Service - endpoint role
```

- The UI is the control surface. It does not perform long-running transfers.
- The Orchestrator owns durable jobs, sync policy, safety gates, run-level preparation coordination,
  endpoint manifest import, progress aggregation, report data, and recovery.
- Endpoint services own local filesystem work for their assigned roots: file stats, enumeration,
  hashing, endpoint-local verification/finalization, optional restricted-path enforcement, and
  completed/failed result artifacts.
- The current implementation keeps `master` role naming, `masterId` ready-marker fields, and
  master-named HTTP/CLI compatibility aliases where older artifacts and tests depend on them. New
  code and documentation should prefer Orchestrator terminology.

## 3. Responsibility model

### AegisSync UI

- Profiles.
- Folder-pair editing.
- Preflight/compare initiation.
- Plan review and safe plan editing.
- Job approval.
- Pause/resume/cancel/retry commands.
- Status display.
- Report viewing.

### Orchestrator service

- Durable job execution.
- Sync policy and approved execution coordination.
- Safety gates, including suspicious-plan and destination-space checks.
- Run-level preparation coordination across endpoints.
- Endpoint manifest validation and import.
- File transfer in the current compatibility staged-execution path.
- Progress aggregation.
- Endpoint coordination.
- Job resume.
- Report data aggregation.

### Endpoint services

- Trusted-orchestrator/master compatibility authorization.
- Optional restricted-path enforcement.
- Local file stats, enumeration, and hashing for assigned roots.
- Staged payload verification.
- Local hashing.
- Finalization into destination path.
- Failed-file handling.
- Endpoint result writing.

## 4. Communication paths

### UI to Orchestrator service

The UI communicates with the local orchestrator service through a **loopback HTTP + JSON control channel**
(Phase 8, ADR-014). When the orchestrator is started with `--http-port <port>`, it binds Kestrel on
`http://127.0.0.1:<port>` and exposes:

- `GET /health`, `GET /jobs`, `GET /jobs/{runId}`, `GET /jobs/{runId}/events`, `GET /jobs/{runId}/report`.
- `POST /jobs/submit`, `POST /jobs/{runId}/cancel`, `POST /jobs/{runId}/pause`, `POST /jobs/{runId}/resume`.
- `POST /scan`, `POST /plan`, `POST /preflight`, and profile endpoints for compatibility with the
  first wizard integration.
- Durable wizard task endpoints under `/wizard/tasks` for scan, plan, preflight, status, cancel,
  and cleanup.

The Phase 6 file-based submit protocol is preserved: `POST /jobs/submit` writes the same
`*.submit.json` artifact the orchestrator/master compatibility watcher already claims. HTTP is added on top for interactive
status, cancel, pause, and resume.

Wizard scan/plan/preflight tasks are orchestrator-owned preparation work, not UI work. Their persisted
task IDs are constrained to safe filesystem path segments, and active tasks are cancelled/drained
through the orchestrator host lifetime during service shutdown.

### Orchestrator service to Endpoint services

The initial remote communication model should be file-based through SMB shares.

The orchestrator writes:

- staged payloads;
- ready markers;
- endpoint job files.

Endpoints write:

- completed result files;
- failed result files;
- endpoint manifests.

This keeps remote communication inspectable and avoids custom network protocol work in early versions.
As of the current topology refactor, run-level preparation uses endpoint preparation contracts and
validated manifest import. The fully remote file-based preparation transport is not yet the default
service-host path; the current adapter path is intentionally transitional.

## 5. Shared folder model on AEGIS

AEGIS should expose controlled shares for AegisSync operations, for example:

```text
\\AEGIS\AegisSyncJobs
\\AEGIS\AegisSyncStaging_H
\\AEGIS\AegisSyncResults
```

Preferred permission model:

```text
Orchestrator service:
  can write staged payloads
  can write ready markers and job files
  can read completed/failed result files

AEGIS endpoint service:
  can read/write staging
  can read/write final destination roots
  can read/write quarantine
  can read/write job/result folders
```

FIREBIRD should not require direct write access to final AEGIS backup folders when staging/finalization can avoid it.

## 6. Endpoint job folders

Each endpoint service should use:

```text
AegisSyncJobs/
  incoming/
  working/
  completed/
  failed/
```

The endpoint claims a job by moving it from `incoming` to `working`, then writes the final state to `completed` or `failed`.

## 7. Destination-volume staging

Large payload files should be staged on the same volume as the final destination path.

Example:

```text
Final destination: H:\FireBirdBackup\D\VideoProjects\Film.mov
Staging root:      H:\.AegisSyncStaging\
```

Same-volume staging allows finalization by metadata move/rename rather than a second full copy.

Example staging structure:

```text
H:\.AegisSyncStaging\
  incoming\
  working\
  failed\
  abandoned\
  logs\
```

A staged payload may use:

```text
<runId>.<actionId>.<sanitized-original-name>.aegissync-part
```

Do not rely on plain `.part` because user files may legitimately use that extension.

## 8. Ready marker protocol

Endpoint services must not process staged files until they are explicitly declared complete.

Safe sequence:

```text
1. Orchestrator/master compatibility executor creates staged payload file.
2. FIREBIRD streams source bytes into staged payload.
3. FIREBIRD computes source hash during the stream where practical.
4. FIREBIRD closes the staged payload.
5. FIREBIRD writes <actionId>.ready.json.tmp.
6. FIREBIRD renames it to <actionId>.ready.json.
7. AEGIS endpoint service processes only .ready.json markers.
```

The ready marker should include run ID, action ID, operation, relative path, staged payload path, final path, expected size, hash algorithm,
expected source hash, finalization mode, and quarantine/replacement policy.

## 8.1 Destination-space execution gate

Before CLI `execute` or orchestrator submit processing creates runnable work, the Application layer proves
destination-space safety for approved copy actions. `DestinationSpaceScheduler` models actions per
destination volume, including staging peaks, the configured post-step free-space buffer (1 MB by
default), ignored/non-copy actions, shrinking overwrites, and nearest-existing-parent probing
for destination folders that do not yet exist.

Grouped multi-folder-pair submissions are checked as one aggregate action set per destination
volume. This prevents individually safe child plans from being admitted together when their
combined copy payload would overfill the same drive.

If required source sizes are missing, destination free space cannot be read, projected space would
fall below the buffer, or safety would require an execution order the current executor cannot apply,
the run is blocked. For file-based submit, a safe/readable rejected submission becomes a normal
failed job artifact with a failure report. Preflight exposes the same proof earlier, but execution
does not trust preflight alone; the hard gate is checked again at execution/submission time.

The current staged executor still runs in reviewed action order. Reordered execution for
space-releasing plans remains a future Application/orchestrator scheduling surface.

## 9. Transfer lifecycle: FIREBIRD to AEGIS

```text
1. UI approves plan.
2. Orchestrator creates durable job.
3. FIREBIRD records source metadata before transfer.
4. FIREBIRD streams source to AEGIS destination-volume staging.
5. FIREBIRD computes source hash during streaming.
6. FIREBIRD records source metadata after transfer.
7. If source changed, action fails or is retried later.
8. FIREBIRD writes a signed endpoint-work result for the source operation.
9. Orchestrator dispatches destination verify/finalize endpoint work to AEGIS.
10. AEGIS endpoint service validates trusted endpoint-work authorization and local path policy.
11. AEGIS hashes staged payload locally.
12. AEGIS compares staged hash with expected source hash.
13. If mismatch, AEGIS moves payload to failed area and writes failure result.
14. If match, AEGIS finalizes staged payload into final destination path.
15. Orchestrator reads endpoint-work result artifacts and updates job state.
16. UI displays updated status.
```

## 10. Transfer lifecycle: AEGIS to FIREBIRD

For reverse-direction sync where AEGIS is source and FIREBIRD is destination:

```text
1. UI approves plan.
2. FIREBIRD asks AEGIS endpoint service to hash source file locally.
3. AEGIS writes source hash result.
4. FIREBIRD reads source file from AEGIS over SMB once.
5. FIREBIRD writes to FIREBIRD local destination-volume staging.
6. FIREBIRD hashes staged payload locally.
7. FIREBIRD compares local staged hash with AEGIS source hash.
8. If mismatch, payload is moved to failed area and reported.
9. If match, FIREBIRD finalizes locally.
```

The service host now uses endpoint-symmetric execution as the primary path when both `firebird` and
`aegis` endpoint job roots are configured. The compatibility staged executor still performs
transfers from the orchestrator host and uses ready markers when only the singular `--endpoint-jobs`
root is configured or when older CLI staged commands are used.

## 11. Per-action state model

Suggested states:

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

Job metadata uses explicit lifecycle states:

```text
Created
Running
Completed
Failed
Cancelled
```

`Completed`, `Failed`, and `Cancelled` are terminal. `Failed` is reserved for automatic safety
failures and action failures, such as source drift, plan checksum mismatch, destination
precondition failure, endpoint verification failure, or unhandled action failure. User-chosen
`Ignore` actions do not make the job failed.

## 12. Job-level resume

AegisSync supports job-level resume, not initial partial-file resume.

Orchestrator/master-host startup recovery (Phase 7):

1. Load non-terminal jobs (`JobStatus` is not `Completed`, `Failed`, or `Cancelled`).
2. Rebuild current action states from `action-events.jsonl`.
3. Reconcile against the endpoint's `completed/`, `failed/`, and `abandoned/` folders.
   For each action whose orchestrator-side state is non-terminal but whose endpoint state is terminal,
   synthesize an event into the orchestrator event log so the durable job converges to the endpoint's view.
4. Run the resumable executor: terminal actions are skipped; mid-flight actions get a "Resumed"
   event and restart from the beginning.
5. Write `current-state.json` and reports; mark the job `Completed` when all remaining outcomes are
   successful or user-ignored, or `Failed` when automatic safety/action failures remain.

Endpoint-host startup recovery (Phase 7):

1. Walk `incoming/` and `working/` artifacts.
2. Classify each against the endpoint's durable state (operation registry + per-claim event log).
3. Validate any marker-referenced endpoint I/O against the same trusted-orchestrator/master
   compatibility authorization,
   optional restricted-path policy, and destination-volume staging-root policy used by normal
   marker processing.
4. Transition anything that does not match a freshly resumed in-process operation to
   `abandoned/<runId>/<actionId>/` with a structured `AbandonReason`. Never delete.

Interrupted individual file transfers are redone from the beginning. There is no time-based
"stale" classification — every recovery decision is driven by explicit durable state
(see ADR-013 and `docs/AegisSync-ResumeRecoveryDesign.md`).

## 13. Failure scenarios

### FIREBIRD stops mid-file

AEGIS may have an `.aegissync-part` payload but no ready marker. The endpoint ignores it. On resume, the orchestrator retries from the beginning.
Old partial payloads may be removed or moved to an abandoned area by a conservative cleanup policy.

### AEGIS stops after ready marker

The ready marker exists but endpoint processing is unfinished. The endpoint resumes processing on startup. FIREBIRD waits or polls for result.

### AEGIS finalizes but FIREBIRD misses result

A completed result exists but the orchestrator has not processed it. On resume, FIREBIRD reads the completed result and marks the action finalized.

### Checksum mismatch

The endpoint moves the payload to failed storage, writes failure metadata, and the orchestrator marks the action failed.
A later repair plan may include the action.

### File-based submit validation fails before execution

If a claimed submit request can be read safely and the referenced plan can be loaded, the orchestrator
creates a normal job folder, writes a human-readable `reports/failure.md`, and marks `job.json`
as `Failed`. If the claim cannot be read or required identifiers/paths are unsafe, the orchestrator moves
the `.processing.json` claim into `failed-submissions/<timestamp-safe-id>/` with a `failure.json`
record and removes it from the active queue.

## 14. Failed payload handling

Failed staged files should be stored with metadata:

```text
H:\.AegisSyncStaging\failed\<runId>\<actionId>\
  payload.aegissync-failed
  failure.json
```

`failure.json` should include run ID, action ID, relative path, failure stage, expected hash, actual hash if available, expected size,
actual size if available, and error message.

## 15. Endpoint trust and optional path restrictions

Endpoint services must accept work only from the configured trusted/paired orchestrator. For broad
FIREBIRD-to-AEGIS backup scenarios, destination path allowlists are not mandatory because AEGIS may
receive data across many drives. Optional restricted-mode path policies may be configured for
deployments that need local root scoping, and those deployments must fail out-of-policy paths before
destination I/O.

The compatibility ready-marker path signs each ready marker with HMAC-SHA256 using the configured
pairing key and identifiers (`masterId`, `endpointId`, `keyId`). The endpoint validates that
signature before it claims the marker, hashes a staged payload, or touches the final destination,
including during endpoint startup recovery. The endpoint-symmetric path signs each endpoint-work
request with the same trust material and the request target endpoint id; the endpoint validates that
signature before source transfer, destination verification/finalization, cancellation handling, or
claimed endpoint-work recovery. Missing or invalid ready-marker authorization is recorded as
`EndpointAuthorizationFailed`; endpoint-work authorization failures are written as durable failed
endpoint-work results.

Optional restricted-path example:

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

## 15.1 Generated endpoint setup packages

The intended deployment model is not to compile or ship a universal secret in the generic product
installer. The endpoint installer executable itself can be static. The Orchestrator/UI installation flow
should generate endpoint-specific bootstrap material for the named endpoint machine, typically as a
small sidecar pairing bundle placed next to the static endpoint installer. That generated bundle may
contain its own one-time bootstrap secret; because it is generated per deployment, this is not a
shared product secret. The bundle contains bootstrap metadata, not normal job authority:

- expected orchestrator identity and endpoint identity;
- a generated one-time bootstrap token or equivalent proof;
- pairing endpoint location and expiration/usage metadata;
- enough configuration defaults to install the endpoint service.

The static endpoint setup wizard is inert until pairing completes. Before pairing, it must not
process ready markers, hash staged payloads, finalize files, or accept sync jobs. Its only bootstrap
behavior is to read/import the generated pairing bundle and complete pairing with the orchestrator that
can prove the generated bootstrap material. After pairing, it writes local service configuration
with the real pairing key and tight file permissions, disables bootstrap mode, and starts the normal
endpoint service.

AegisSync must not implement a general remote command/deployment channel. Later one-machine
deployment convenience may copy the static endpoint installer plus generated pairing bundle to a
share, but service installation/startup on the endpoint is performed by the endpoint wizard or by
explicit Windows administration tooling.

## 16. Setup-data cleanup model

The orchestrator service exposes a setup-data cleanup model for development, testing, and explicit
operator reset scenarios. Cleanup is Application-owned policy with Infrastructure filesystem
implementation. Presentation only displays the preview and requests selected reset-area kinds.

The reset areas are:

- **Submit queue**: pending/claimed orchestrator submit requests and failed-submission records.
- **Jobs**: orchestrator run-history and grouped-run folders proven by AegisSync job/group markers.
- **Scratch**: wizard preparation artifacts, root manifest JSONL files, root plan JSON files, and
  wizard task folders proven by `task.json`.
- **Endpoint jobs**: endpoint exchange artifacts, ready markers, completed result folders, and
  failed result folders proven by result/failure marker files.
- **Profiles**: saved job-definition/profile files.
- **Deep verification reports**: deep-verification report files or folders proven by JSON/Markdown
  deep-verification artifacts.

Cleanup modes are intentionally conservative. Shared/configured containers remove only recognized
AegisSync artifacts listed in the preview. AegisSync-created operational roots may carry
`.aegissync-owned-root.json`, with `schemaVersion`, `application`, `category`, `purpose`, and
`createdAt` fields. A valid marker is ownership proof for the matching reset area; malformed,
unknown, or mismatched markers do not grant ownership. Marked owned roots may be deleted only after
approved cleanup leaves the root empty. If unrecognized entries keep the root folder in place, the
valid ownership marker is preserved so future cleanup can still prove ownership; the marker is
removed only when the owned root itself is removed. Source and destination folders are never cleanup
targets.
Active wizard tasks block cleanup when removing their records or scratch artifacts would be unsafe.
After cleanup, the UI refreshes the preview instead of requiring the user to manually reload state.

Manual cleanup of setup data is separate from automatic wizard-task cleanup. Wizard-task cleanup may
remove unreferenced scratch manifests/plans while preserving submit-referenced plans so submitted
work and diagnostics are not broken.

## 17. Security principles

- Do not execute arbitrary remote commands.
- Do not accept endpoint work from untrusted/unpaired orchestrators.
- Do not let an unpaired endpoint process jobs; bootstrap mode is pairing-only.
- If optional restricted-mode roots are configured, do not allow endpoint jobs outside those roots.
- Do not finalize staged files without checksum match.
- Do not process compatibility staged payloads without ready markers; do not process endpoint-work
  requests without signed endpoint-work authorization.
- Do not create runnable copy work unless destination-space safety can be proved for the current
  approved execution order.
- Do not require FIREBIRD to have direct write access to final AEGIS backup folders where staging/finalization can avoid it.
- Do not perform silent destructive operations.
- Do not let scheduled or automated jobs bypass suspicious-batch safety checks.

## 18. Ransomware propagation guard

AegisSync cannot reliably distinguish every malicious file change from a legitimate user change, and
it does not try to survive a machine that is already fully compromised. It should, however, avoid
helping ransomware spread from one machine or backup set to another.

The orchestrator owns this guard because it owns planning, approval, submission, and automation
policy. Before execution, it should evaluate the approved plan for suspicious patterns:

- unusually high modified-file percentage for a folder pair;
- unusually high delete count or delete byte count;
- unusually high overwrite count or overwrite byte count;
- many files changing extension in one run;
- broad timestamp waves across otherwise unrelated files.

When triggered, the orchestrator blocks or escalates the run before transfer begins. The endpoint still
verifies trust, hashes, and finalizes; it is not responsible for deciding whether a plan looks like
ransomware. Scheduled jobs obey the same guard as interactive jobs.

The current guard blocks suspicious overwrite waves, excessive overwrite bytes, same-size overwrite
waves, and suspicious new-extension waves in the current non-delete plan model. Delete-wave
detection follows when explicit delete actions are introduced. The implemented thresholds are
runtime policy values stored in the orchestrator service configuration and editable from the WPF
`Configuration` dialog; invalid policy values are rejected rather than defaulting to permissive
behaviour. A configured `0` is the deliberate operator-controlled disable value for one
suspicious-plan guard field or threshold, not an implicit fallback.
