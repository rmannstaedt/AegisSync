# AegisSync Service and Job Design Standards

Use this file for changes involving services, jobs, endpoint communication, staging,
endpoint-work artifacts, verification, finalization, failed payloads, endpoint trust, optional
restricted-path policy, suspicious-batch guards, or resumability.

## Service roles

- UI controls and observes jobs.
- Orchestrator service owns approved job policy, durable job state, sync policy, safety gates,
  preparation coordination, upfront signed endpoint bucket dispatch, progress aggregation,
  resume/recovery/reconciliation, logs, and status.
- Endpoint services own trusted-orchestrator authorization, optional restricted-path enforcement,
  local file stats, enumeration, hashing, staged payload verification, source proof,
  finalization, failed payload handling, and result artifacts.
- Endpoint services own local ordering and resource scheduling inside approved endpoint work
  batches. The orchestrator chooses the policy and approved actions and publishes the signed source
  and destination buckets up front; endpoints decide how to chew through approved local work,
  including source proof production, destination proof waiting, retry, and restart recovery.
- Orchestrator owns suspicious-batch detection because planning, approval, submission, and
  automation policy are orchestrator-side responsibilities.
- Public service roles are `orchestrator` and `endpoint`.

## Job model

Reserve and recover through complete inventories. Record interruption and genuine
resumption under the run writer lease. Publish current state with its completion
revision. A missing operation on an adapter must never look like an absent proof,
a successful write or an available lease. Require dispatch preconditions through
every executor, including replay. Keep test-only endpoint simulators out of host
composition. All three service roles require pairing.

- Approved plans create durable jobs.
- Jobs persist per-action state transitions.
- Jobs can be reconstructed after service or machine restart.
- `Completed`, `Failed`, and `Cancelled` are terminal job states. Automatic safety/action failures
  should produce `Failed`; user-chosen `Ignore` actions should not.
- Completed/finalized actions should not repeat unnecessarily.
- Interrupted individual file transfers may be redone from the beginning.
- Invalid safety-affecting artifact values must fail closed rather than defaulting to permissive
  behavior.

## Endpoint-work protocol

Remote endpoint communication is file-based over endpoint-work roots. The orchestrator addresses
each endpoint by id using a root map such as `firebird=<path>` and `aegis=<path>`.

Endpoint-work roots follow this shape:

```text
incoming -> working -> completed/<operationId>/result.json
incoming -> working -> failed/<operationId>/failure.json
working/<operationId>.endpoint-progress.json
working/<operationId>.endpoint-activity.jsonl
working/<operationId>.<actionId>.endpoint-item-state.json
working/<operationId>.<actionId>.endpoint-source-proof.json
failed/<operationId>/payload.aegissync-failed when payload evidence is preserved
```

Endpoint services must claim local work before processing and write durable completed/failed
results. Startup recovery applies the same trusted-orchestrator authorization, optional
restricted-path policy, and expected staging-root checks before any endpoint-local source,
payload, or final-destination I/O. Process-down recovery does not count as a row processing
failure attempt. Real row processing failures retry twice, for three total attempts, before the row
is failed. Completed rows remain completed.

Only repeatable, precommit payload errors consume the three attempts. A lock on a proof
or rename intent parks its own row without holding the volume lane. Preserve both the
record and any earlier payload deadline. After any uncertain rename, reconcile the verified
identity and checksum before reporting success. Never retry a rename as a payload read.
Endpoints enforce the signed wait limits locally. Settle expired locks from stored evidence
alone. Keep the 24-hour default interruption policy separate from minute-based waits.

File-based orchestrator submissions must not remain in `.processing.json` limbo after
pre-execution failure. Safe/readable failures should become normal failed job artifacts; unsafe or
unreadable claims should move to `failed-submissions/<timestamp-safe-id>/` with `failure.json`.

## Staging

- Large payloads should stage on the same volume as the final destination.
- Use AegisSync-reserved staged names and suffixes such as `.aegissync-part`.
- Do not rely on plain `.part` semantics.
- Endpoint services process signed endpoint-work requests, not raw payload files.
- When restricted-path mode is enabled, the configured policy must allow staged payload paths as
  well as source and final-destination paths.
- Destination endpoint-work finalization must not begin until payload copy is complete and closed.
- Destination endpoint-work may wait for source proof/payload, but must not finalize from source
  proof alone.
- Endpoint-work request/result/progress publication should be durable and inspectable.

## Verification and finalization

- Endpoint verifies staged payloads locally.
- Finalization requires checksum match.
- Destination preconditions must be revalidated before finalization.
- Source-side proof for a copied file should be produced exactly once. If checksum preparation
  already produced an approved source checksum for that action, execution should reuse it; otherwise
  the source endpoint hashes while staging.
- Existing destination files are replaced/quarantined only according to approved plan policy.
- Failures write durable failure metadata.
- Deletes, overwrites, replacements, and quarantine moves must be explicit approved plan actions.

## Safety checklist

Before accepting a service/job change, check:

- Can the endpoint process an incomplete payload?
- Is endpoint work authorized by the trusted-orchestrator pairing mechanism before local endpoint
  operations?
- If optional restricted-path mode is enabled, are paths checked against that policy before local
  endpoint operations?
- Are suspicious mass-change plans blocked or escalated before execution, including scheduled jobs?
- Is finalization blocked when checksum verification fails?
- Are failed payloads moved or recorded in a structured failed area?
- Are endpoint process restarts recovered without counting as row processing failures?
- Are real row failures limited to three total attempts before durable failed evidence?
- Can a restart recover current job/action state?
- Are completed/failed result artifacts durable and inspectable?
- Is cleanup conservative and reportable?
- Are cancellation and interruption states explicit?
