# AegisSync Service and Job Design Standards

Use this file for changes involving services, jobs, endpoint communication, staging, ready markers, verification, finalization,
failed payloads, allowlists, or resumability.

## Service roles

- UI controls and observes jobs.
- FIREBIRD master service owns approved job execution, durable job state, transfer, coordination, resume, logs, and status.
- AEGIS endpoint service owns local allowlist enforcement, local hashing, staged payload verification, finalization, failed payload handling, and result artifacts.

## Job model

- Approved plans create durable jobs.
- Jobs persist per-action state transitions.
- Jobs can be reconstructed after service or machine restart.
- Completed/finalized actions should not repeat unnecessarily.
- Interrupted individual file transfers may be redone from the beginning.

## Endpoint protocol

Initial remote communication uses file-based job/staging/result folders over SMB.

Endpoint job folders should follow:

```text
incoming -> working -> completed
incoming -> working -> failed
```

Endpoint services must claim jobs before processing and write durable completed/failed results.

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

## Safety checklist

Before accepting a service/job change, check:

- Can the endpoint process an incomplete payload?
- Are paths checked against allowlists before local endpoint operations?
- Is finalization blocked when checksum verification fails?
- Are failed payloads moved or recorded in a structured failed area?
- Can a restart recover current job/action state?
- Are completed/failed result artifacts durable and inspectable?
- Is cleanup conservative and reportable?
- Are cancellation and interruption states explicit?
