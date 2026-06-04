# AegisSync Safety Requirements

Safety requirements protect user data, endpoint machines, and the trustworthiness of verification results.

## File safety

### SR-FILE-001 — Preserve authoritative side

In one-way synchronization, the authoritative side must not be modified.

### SR-FILE-002 — No silent deletion

Files or folders must not be deleted without explicit user configuration or user action. A delete is
valid only when the selected sync/copy policy produced a specific planned delete action and that
plan was accepted.

### SR-FILE-003 — Source changes invalidate trust

A file that changes during scan, hash, or transfer must not be treated as verified.

### SR-FILE-004 — No direct blind overwrite

AegisSync must not overwrite final destination files directly as the normal transfer procedure.

### SR-FILE-005 — Per-file errors are recorded

Per-file errors should be recorded without unnecessarily aborting the whole job.

### SR-FILE-006 — Destructive operations are explicit

Deletes, overwrites, replacements, and quarantine moves must be represented as explicit plan actions,
visible in review, counted in summaries, and recorded in reports. They must not be inferred silently
outside the selected synchronization policy.

## Verification safety

### SR-VERIFY-001 — Copy completion is not verification

Copy completion alone is not proof of success.

### SR-VERIFY-002 — Default checksum verification

Files created or modified by a sync run must be checksum-verified by default.

### SR-VERIFY-003 — No finalization without checksum match

A staged payload must not be finalized unless destination-local checksum verification matches the expected source checksum.

### SR-VERIFY-004 — Deep verification is explicit

Deep verification hashes all files and must be treated as slower, deliberate, and confidence-building.

### SR-VERIFY-005 — No-verification mode is non-default

If no-verification mode exists, it must be non-default and clearly signposted.

## Staging safety

### SR-STAGE-001 — Stage before finalization

Payloads are written to staging before finalization.

### SR-STAGE-002 — Destination-volume staging

Large payloads should be staged on the same volume as the final destination path.

### SR-STAGE-003 — Reserved staged suffix

Staged files must use a reserved AegisSync suffix such as `.aegissync-part`, not plain `.part` semantics.

### SR-STAGE-004 — No processing without ready marker

In the compatibility ready-marker staged path, endpoint services must not process staged payloads
without a valid ready marker. In the endpoint-symmetric path, endpoint services must not process
endpoint work without a valid signed endpoint-work request.

### SR-STAGE-005 — Ready marker after close

A ready marker must be written only after the payload copy is complete and the payload file has been closed.

### SR-STAGE-006 — Atomic ready marker publication

Ready markers should be written as temporary files and then atomically renamed into their final ready-marker name.

### SR-STAGE-007 — Failed payloads are preserved or recorded

Failed payloads should be moved or recorded in a structured failed area with failure metadata.

### SR-STAGE-008 — Cleanup is conservative

Cleanup of staging, failed, and abandoned payloads must be conservative and reportable.

## Endpoint safety

### SR-ENDPOINT-001 — No arbitrary remote execution

Endpoint services must not execute arbitrary commands or files supplied by another machine.

### SR-ENDPOINT-002 — Trusted endpoint authorization

Endpoint services must reject work that is not authorized by the configured trusted
orchestrator/master compatibility pairing mechanism before any local endpoint operation. Ready-marker
work uses signed ready markers; endpoint-symmetric work uses signed endpoint-work requests. This
includes startup recovery of marker-referenced payloads, claimed endpoint-work requests, or final
destinations.

### SR-ENDPOINT-003 — Endpoint does not decide sync policy

Endpoint services verify, finalize, enforce endpoint trust and optional restricted-path policy, and
write results. They do not independently choose sync actions.

### SR-ENDPOINT-004 — Finalization revalidates destination preconditions

Destination preconditions must be revalidated before finalization.

### SR-ENDPOINT-005 — Result artifacts are durable

Endpoint completed/failed results must be durable and inspectable.

## Job safety

### SR-JOB-001 — Durable approved jobs

Approved plans become durable jobs before execution begins.

### SR-JOB-002 — Persist action state

Per-action state transitions must be persisted so jobs can be reconstructed after restart.

### SR-JOB-003 — Resume does not repeat finalized actions unnecessarily

Completed and finalized actions should not be repeated on resume.

### SR-JOB-004 — Interrupted transfers can be redone

Interrupted individual file transfers may be redone from the beginning.

### SR-JOB-005 — Cancellation and interruption are explicit

Cancellation, interruption, retry, failure, and pending states should be explicit.

### SR-JOB-006 — Ransomware propagation guard

Before execution, AegisSync must detect suspicious batches such as unusually large overwrite waves,
delete waves, extension-change waves, or broad timestamp-change waves. Suspicious batches must be
blocked or escalated for explicit human/operator approval. Scheduled and automated jobs must obey
the same guard and must not silently propagate mass damage.

Current implementation note: Phase 8.6 covers overwrite waves, excessive overwrite bytes,
same-size overwrite waves, and suspicious new-extension waves in the current non-delete plan model.
Wizard-reviewed HTTP submissions may carry explicit safety approval as the human/operator
escalation for a legitimate suspicious batch. Delete-wave checks are required when explicit delete
actions become part of the plan model.
Thresholds for the implemented suspicious-batch checks are operator-configurable through the master
runtime configuration. Invalid threshold values must fail closed and must not silently disable or
weaken the guard. A configured value of `0` is the explicit exception: it intentionally disables
only that specific suspicious-plan guard field or threshold and must be surfaced clearly to the
operator.

### SR-JOB-007 — Safety-sensitive artifacts fail closed

Invalid or malformed safety-affecting artifact fields must not silently default to a more permissive
value. Invalid plan approvals, profile enum values, run identifiers, action identifiers, or
required artifact paths should reject the request and preserve the existing safe state.

### SR-JOB-008 — Failed submission claims are durable and inactive

A file-based submit claim that fails before execution must not remain indefinitely in the active
queue. If the plan can be read safely, the failure should become a normal failed job artifact. If
the claim cannot be read or required identifiers/paths are unsafe, it should move to a durable
failed-submissions area with `failure.json`.

## UI safety

### SR-UI-001 — UI does not execute long-running backend work

The UI must not perform long-running transfer, hashing, verification, endpoint finalization, durable job execution, or resume logic.

### SR-UI-002 — Dangerous actions require warnings

Deletion, overwrite without quarantine, no-verification mode, and conflict-resolution actions require clear warnings.

### SR-UI-003 — Plan review before execution

The UI must present the plan for review before execution.

### SR-UI-004 — Verification state is visible

The UI must distinguish copied, verified, skipped, failed, pending, and mismatched states.

### SR-UI-005 — Suspicious batch warnings are visible

When the ransomware propagation guard blocks or escalates a plan, the UI must show the concrete
reason and affected counts before the user can decide what to do next.

## Operational safety

### SR-OPS-001 — Do not downgrade target frameworks to pass local build

If the .NET 10 SDK is unavailable, report that clearly. Do not retarget or downgrade the project merely to make a local build pass.

### SR-OPS-002 — Preserve user work

Agents and tools must not revert, overwrite, or clean up user changes unless explicitly asked.

### SR-OPS-003 — Destructive commands require approval

Do not run destructive git or filesystem commands such as `git reset --hard`, `git clean -fdx`, broad `Remove-Item -Recurse`,
or deletion of job/staging/report artifacts without explicit approval.

### SR-OPS-004 — Generated output is not source

Do not modify generated build output as if it were source.

### SR-OPS-005 — Setup-data cleanup is previewed and conservative

Setup-data cleanup must preview exact files and folders before deletion. Cleanup must be scoped to
AegisSync-owned artifacts or marker-proven owned-root contents, must not remove source or
destination folders, and must block when active wizard tasks make cleanup unsafe. Empty setup-data
root deletion requires valid `.aegissync-owned-root.json` ownership proof for the matching reset
area; malformed or mismatched markers must fail closed and unrecognized leftovers must keep the
root folder in place. If a marked root is kept because unrecognized leftovers remain, its valid
ownership marker must be preserved for future cleanup attempts.
