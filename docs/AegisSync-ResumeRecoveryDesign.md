# AegisSync Resume and Recovery Design

## 1. Scope

This document describes durable recovery for the current Orchestrator + Endpoint firebird +
Endpoint aegis topology.

Recovery is state-based, not time-based. A long-running operation must not be treated as stale only
because it is old.

## 2. Durable state

Orchestrator durable state:

- submit queue artifacts;
- claimed submit artifacts;
- failed-submission folders;
- job metadata/current state;
- action event logs;
- dispatch proof for endpoint-work operations;
- reports.

Endpoint durable state:

- `incoming/*.endpoint-work.json`;
- `working/*.endpoint-work.json`;
- `working/*.endpoint-progress.json`;
- `working/*.endpoint-activity.jsonl`;
- `working/*.<actionId>.endpoint-item-state.json`;
- `working/*.<actionId>.endpoint-source-proof.json`;
- `completed/<operationId>/result.json`;
- `failed/<operationId>/failure.json`;
- `failed/<operationId>/payload.aegissync-failed` when payload evidence is preserved.

## 3. Endpoint operation states

Endpoint-work operations are inferred from artifact placement and terminal result files:

- pending: request exists in `incoming`;
- claimed/running: request exists in `working`;
- item-running: per-item state records source proof, staging, destination verification,
  finalization, waiting-for-proof, retry, or terminal item status;
- completed: terminal completed result exists;
- failed: terminal failed result exists;
- cancelled: explicit cancellation work has produced a terminal result.

## 4. Endpoint recovery

On startup, an endpoint service:

1. Scans its local endpoint-work root.
2. Identifies pending and claimed requests.
3. Validates schema, trusted-orchestrator signature, endpoint id, operation kind, and path policy.
4. Resumes valid signed work based on durable ownership, per-item state, source proof sidecars, and
   terminal artifacts.
5. Skips items already durably completed.
6. Retries real item processing failures up to three total attempts.
7. Writes terminal failure evidence when work cannot safely continue.

Endpoint recovery must not perform local I/O before authorization and path-policy checks pass.
Process-down recovery does not count as an item failure attempt. Malformed, unsigned,
wrong-endpoint, wrong-policy, or unsafe claimed work still fails closed with durable evidence where
safe.

## 5. Orchestrator recovery

On startup, the orchestrator:

1. Reloads durable jobs.
2. Reconstructs action state from job metadata and event logs.
3. Uses dispatch proof to know which endpoint operations were submitted.
4. Reads endpoint item state, source proof sidecars, and terminal endpoint-work result artifacts
   from configured endpoint roots.
5. Updates job/action state truthfully.
6. Keeps jobs running when endpoint buckets are still active.
7. Records failures when endpoint evidence proves real retry-exhausted or unrecoverable failure.

The initial observation window gives the submit queue a chance to advance while a large batch
continues. When it elapses, the Orchestrator keeps the run open and checks the deferred job for
the source and destination batch results. Startup recovery restores tracking from non-terminal
job records. An unavailable endpoint share can delay observation until the artifacts are readable.

When endpoint work is terminal, the Orchestrator applies the durable results, writes current
action state and the final Markdown and JSON reports, and then records terminal job status.
This completion path runs with the UI closed. Review shows `Run succeeded.` when its next status
refresh observes a successful terminal run.

The orchestrator must not mark an action successful without durable endpoint proof. Destination
finalization success requires endpoint evidence that checksum verification and finalization
completed; source proof alone is not success.

## 6. Failed submissions

If a submit claim cannot safely become a job, the orchestrator moves it to
`failed-submissions/<timestamp-safe-id>/` with `failure.json` and the original claimed artifact where
available.

Failed submissions are inactive evidence, not pending work.

## 7. No time-based stale classification

AegisSync does not classify operation staleness by age alone. Operators may clear owned setup data
through explicit previewed cleanup, but recovery logic should rely on explicit state and ownership
evidence.

## 8. Cross-references

- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-SafetyRequirements.md`
- `.ai/standards/service-and-job-design.md`
