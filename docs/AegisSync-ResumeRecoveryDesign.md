# AegisSync Resume and Recovery Design

This document records the current durable recovery model for orchestrator/endpoint jobs.
The current implementation still uses some master-named compatibility classes and artifacts; in
this document, master compatibility recovery refers to the Orchestrator-owned durable job path.
It replaces the historical Phase 7 AI context note and is the canonical reference for
resume, endpoint abandonment, and no-time-based stale classification.

## 1. Scope

AegisSync supports job-level resume across orchestrator-service and endpoint-service restart.

- The orchestrator service can resume non-terminal jobs after restart without redoing already
  finalized actions.
- The endpoint service can recover its intake folders after restart without trusting
  ambiguous in-flight artifacts.
- Interrupted individual file transfers restart from the beginning.
- Reports after recovery must truthfully reflect completed, failed, skipped, verification-failed,
  and abandoned work.

Partial-file resume is intentionally out of scope.

## 2. Endpoint Work-Item States

Each endpoint work item is in one of these states:

| State | Meaning | Typical location |
|---|---|---|
| `Queued` | Ready marker is waiting to be claimed. | `incoming/<actionId>.ready.json` |
| `Working` | Endpoint has claimed the marker and an in-process operation owns it. | `working/<actionId>.ready.json` plus event log |
| `Completed` | Verification and finalization succeeded. | `completed/<actionId>/` |
| `Failed` | Endpoint determined the item cannot be finalized. | `failed/<actionId>/` |
| `Abandoned` | Endpoint cannot safely continue or trust the artifact after recovery. | `abandoned/<runId>/<actionId>/` |

`Completed`, `Failed`, and `Abandoned` are terminal from the endpoint's perspective.
The orchestrator may still read those artifacts and update durable job state.

## 3. Runtime Operation Registry

The endpoint operation registry is runtime truth only. It answers whether an in-process
operation currently owns a claimed endpoint work item.

If the process dies, the registry is gone. That is intentional: a `working/` claim with
no live registry owner is treated as an orphaned claim during recovery.

The registry lives in Application. Infrastructure and service hosts do not infer ownership
from timestamps or file age.

## 4. Endpoint Durable Artifacts

Endpoint work items carry inspectable artifacts:

- Ready marker: the signed/trusted instruction for the action.
- Staged payload: the file to verify/finalize, when the action has one.
- Per-claim event log: JSON Lines beside the marker/payload, moved with the item.
- Terminal result/failure/abandoned artifact: structured JSON under the terminal folder.

The abandoned layout is:

```text
abandoned/<runId>/<actionId>/
  abandoned.json
  marker.ready.json
  payload.aegissync-abandoned
  endpoint-events.jsonl
```

Artifacts are moved for diagnosis. Recovery does not silently delete ambiguous endpoint
work items.

## 5. Endpoint Recovery Decision Table

Endpoint recovery runs at service startup before normal processing. It evaluates artifacts
in `incoming/` and `working/`.

| Location | Marker | Payload | Live owner? | Action |
|---|---|---|---|---|
| `incoming/` | valid | any | n/a | Leave queued. |
| `incoming/` | malformed | any | n/a | Abandon as `MalformedMarker`. |
| `incoming/` | absent | present | n/a | Abandon as `PayloadWithoutReadyMarker`. |
| `working/` | valid | present | yes | Leave for the live operation. |
| `working/` | valid | present | no | Abandon as `EndpointRestartedWithClaimedMarker`. |
| `working/` | valid | absent | no | Abandon as `MarkerReferencesMissingPayload`. |
| `working/` | absent | present | no | Abandon as `PayloadWithoutReadyMarker`. |
| `working/` | malformed | any | no | Abandon as `MalformedMarker`. |

Recovery is idempotent: running it again should not create new outcomes for already
terminal artifacts.

## 6. Master Recovery

Master startup recovery:

1. Lists non-terminal jobs from the job store.
2. Reconciles endpoint `completed/`, `failed/`, and `abandoned/` artifacts into the
   orchestrator action event stream if not already recorded.
3. Replays durable action state.
4. Resumes only non-terminal actions.
5. Writes current state and reports from durable evidence.

The orchestrator is the sole owner of job-level reporting. Endpoint artifacts are evidence,
not independent user-facing reports.

## 7. Orchestrator-Side Staging Reaper Status

For the current FIREBIRD-to-AEGIS topology, orchestrator-side payloads are staged on
AEGIS-owned destination volumes. Endpoint recovery owns ambiguous staged payload handling
for that direction.

A dedicated FIREBIRD-side stale-staged-payload reaper remains deferred until the
reverse-direction staging model gives the orchestrator host its own local staging volume.

## 8. No Time-Based Stale Classification

Recovery must not decide whether in-flight work is stale based on age.

- Endpoint recovery does not branch on file timestamps.
- Orchestrator recovery does not branch on file timestamps.
- Runtime ownership and durable artifact state decide recovery outcomes.

Future retention policies may prune terminal diagnostics after an explicit age threshold,
but age must not decide whether active-looking work is safe to continue.

## 9. Cross-References

- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `.ai/context/decisions.md`
- `.ai/standards/service-and-job-design.md`
