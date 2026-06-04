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
- `completed/<operationId>/result.json`;
- `failed/<operationId>/failure.json`;
- `failed/<operationId>/payload.aegissync-failed` when payload evidence is preserved.

## 3. Endpoint operation states

Endpoint-work operations are inferred from artifact placement and terminal result files:

- pending: request exists in `incoming`;
- claimed/running: request exists in `working`;
- completed: terminal completed result exists;
- failed: terminal failed result exists;
- cancelled: explicit cancellation work has produced a terminal result.

## 4. Endpoint recovery

On startup, an endpoint service:

1. Scans its local endpoint-work root.
2. Identifies pending and claimed requests.
3. Validates schema, trusted-orchestrator signature, endpoint id, operation kind, and path policy.
4. Resumes or fails work based on durable ownership and terminal artifacts.
5. Writes terminal failure evidence when work cannot safely continue.

Endpoint recovery must not perform local I/O before authorization and path-policy checks pass.

## 5. Orchestrator recovery

On startup, the orchestrator:

1. Reloads durable jobs.
2. Reconstructs action state from job metadata and event logs.
3. Uses dispatch proof to know which endpoint operations were submitted.
4. Reads terminal endpoint-work result artifacts from configured endpoint roots.
5. Updates job/action state truthfully.
6. Records failures when endpoint result evidence proves failure.

The orchestrator must not mark an action successful without terminal endpoint result evidence.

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
