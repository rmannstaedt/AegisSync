# AegisSync Service and Job Design Standards

Use this file for changes involving services, jobs, endpoint communication, staging, ready markers, verification, finalization,
failed payloads, endpoint trust, optional restricted-path policy, suspicious-batch guards, or resumability.

## Service roles

- UI controls and observes jobs.
- Orchestrator service owns approved job execution, durable job state, sync policy, safety gates,
  transfer coordination, preparation coordination, progress aggregation, resume/recovery, logs, and status.
- Endpoint services own trusted-orchestrator/master compatibility authorization, optional restricted-path
  enforcement, local file stats, enumeration, hashing, staged payload verification, finalization,
  failed payload handling, and result artifacts.
- Orchestrator owns suspicious-batch detection because planning, approval, submission, and automation policy are
  orchestrator-side responsibilities.
- `master` remains a compatibility alias in current service, CLI, HTTP/class-name, and ready-marker
  surfaces. New design should prefer Orchestrator terminology.

## Job model

- Approved plans create durable jobs.
- Jobs persist per-action state transitions.
- Jobs can be reconstructed after service or machine restart.
- `Completed`, `Failed`, and `Cancelled` are terminal job states. Automatic safety/action failures
  should produce `Failed`; user-chosen `Ignore` actions should not.
- Completed/finalized actions should not repeat unnecessarily.
- Interrupted individual file transfers may be redone from the beginning.
- Invalid safety-affecting artifact values must fail closed rather than defaulting to permissive
  behavior.

## Endpoint protocol

Initial remote communication uses file-based job/staging/result folders over SMB.

Endpoint job folders should follow:

```text
incoming -> working -> completed
incoming -> working -> failed
```

Endpoint services must claim jobs before processing and write durable completed/failed results.
Endpoint startup recovery uses the same trusted-orchestrator/master compatibility authorization, optional restricted-path
policy, and expected staging-root checks before any marker-referenced payload or final-destination
I/O.

File-based orchestrator submissions must not remain in `.processing.json` limbo after pre-execution
failure. Safe/readable failures should become normal failed job artifacts; unsafe or unreadable
claims should move to `failed-submissions/<timestamp-safe-id>/` with `failure.json`.

## Staging and ready markers

- Large payloads should stage on the same volume as final destination.
- Use AegisSync-reserved staged names and suffixes such as `.aegissync-part`.
- Do not rely on plain `.part` semantics.
- Endpoint services process ready markers, not raw payload files.
- Ready markers are written only after payload copy is complete and closed.
- Ready markers should be published by temporary-file write followed by atomic rename.

## Verification and finalization

- Endpoint verifies staged payloads locally.
- Finalization requires checksum match.
- Destination preconditions must be revalidated before finalization.
- Existing destination files are replaced/quarantined only according to approved plan policy.
- Failures write durable failure metadata.
- Deletes, overwrites, replacements, and quarantine moves must be explicit approved plan actions.

## Safety checklist

Before accepting a service/job change, check:

- Can the endpoint process an incomplete payload?
- Is endpoint work authorized by the trusted-orchestrator/master compatibility pairing mechanism before local endpoint operations?
- If optional restricted-path mode is enabled, are paths checked against that policy before local endpoint operations?
- Are suspicious mass-change plans blocked or escalated before execution, including scheduled jobs?
- Is finalization blocked when checksum verification fails?
- Are failed payloads moved or recorded in a structured failed area?
- Can a restart recover current job/action state?
- Are completed/failed result artifacts durable and inspectable?
- Is cleanup conservative and reportable?
- Are cancellation and interruption states explicit?
