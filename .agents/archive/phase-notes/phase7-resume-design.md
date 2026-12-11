# Phase 7 — Job-level resume: design notes

Archived: superseded by `docs/AegisSync-ResumeRecoveryDesign.md`. Keep only as historical
implementation context; do not treat this file as the active source of truth.

Status: implemented.
Companion ADR: `ADR-013 — Endpoint-owned durable state, no time-based stale heuristics` in `decisions.md`.

These notes began as the design substrate for Phase 7 of `docs/AegisSync-ImplementationPlan.md`
and now document the implemented recovery model. They remain intentionally precise about endpoint
state, recovery decisions, and artifact layout so the implementation does not slide into folder-scan
inference.

## 1. Scope

Job-level resume across master- and endpoint-host restart. Specifically:

- Master host can be killed mid-job and on restart resumes the job without redoing finalized actions and without producing
  duplicate data.
- Endpoint host can be killed mid-verification and on restart classifies every artifact in `incoming/` and `working/`
  against its own durable state, transitioning anything not freshly resumed to `abandoned/`.
- Partial-file resume is out of scope. Interrupted individual file transfers restart from the beginning per `SR-JOB-004` and ADR-009.
- Reports after a resumed run are indistinguishable from reports of an uninterrupted run.

## 2. Endpoint state vocabulary

A given work item (one ready marker plus its associated payload) is always in exactly one of:

| State        | Meaning                                                                             | On disk                                                          |
|--------------|-------------------------------------------------------------------------------------|------------------------------------------------------------------|
| `queued`     | Ready marker present, never claimed by the endpoint.                                | `incoming/<actionId>.ready.json`                                 |
| `working`    | Endpoint has claimed the item and an in-process operation owns it.                  | `working/<actionId>.ready.json` + per-claim event log            |
| `completed`  | Verification and finalization succeeded. Terminal.                                  | `completed/<actionId>/` with result artifact and per-claim log   |
| `failed`     | Endpoint determined the item cannot be finalized. Terminal.                         | `failed/<actionId>/` with failure artifact and per-claim log     |
| `abandoned`  | Endpoint determined it cannot safely continue or trust the item. Terminal.          | `abandoned/<runId>/<actionId>/` with abandoned artifact + marker |

`completed`, `failed`, and `abandoned` are all terminal from the endpoint's perspective. The master may still take action on them
(read the result, update the job, possibly re-plan), but the endpoint will not touch them again.

## 3. Endpoint operation registry

The runtime concept of "an operation is actively running" is first-class.

```csharp
public interface IEndpointOperationRegistry
{
    bool IsActive(string runId, string actionId);
    IDisposable Register(string runId, string actionId, EndpointOperationInfo info);
    IReadOnlyList<EndpointOperationInfo> Snapshot();
}

public sealed record EndpointOperationInfo(
    string RunId,
    string ActionId,
    string MarkerPath,
    DateTimeOffset StartedAt);
```

Properties:

- Lives in Application. Concrete implementation is an in-memory dictionary protected by a lock.
- Today registers at most one item at a time. The same contract supports concurrency later.
- Is **runtime truth**, never durable truth. A registry entry vanishing because the process died is exactly what makes a claim
  look orphaned to recovery.
- `Register` returns an `IDisposable` so callers always pair acquisition with release; the disposable removes the entry on dispose.

## 4. Endpoint durable artifacts

Each work item carries its own forensic trail that **moves with the artifact** between folders.

### 4.1 Per-claim event log

`<actionId>.endpoint-events.jsonl` — append-only JSONL log written by the endpoint during normal processing.
Lives next to the ready marker. Moves with it through `incoming/ → working/ → completed/ | failed/ | abandoned/`.

Event kinds (Domain enum `EndpointEventKind`):

- `Claimed` — endpoint moved marker from `incoming/` to `working/` and registered an operation.
- `HashingStarted`, `HashingCompleted`
- `VerifySucceeded`, `VerifyFailed`
- `FinalizationStarted`, `Finalized`
- `Failed` — endpoint declared the item failed (not abandoned).
- `Abandoned` — endpoint declared the item abandoned, carries `AbandonReason`.

Each event carries: timestamp, kind, optional message, optional reason (only for `Abandoned`).
The log is appended during normal processing; recovery reads it but does not require it (its absence is a recovery signal, not a fault).

### 4.2 Ready marker

Unchanged from Phase 4. Phase 7 only changes which folder it lives in over time.

### 4.3 Abandoned artifact layout

```text
abandoned/<runId>/<actionId>/
  abandoned.json
  marker.ready.json                # the original marker, moved here if it existed
  payload.aegissync-abandoned      # the original payload, moved here if it existed
  endpoint-events.jsonl            # the per-claim log, moved here if it existed
```

`abandoned.json`:

```json
{
  "schemaVersion": "1",
  "runId": "...",
  "actionId": "...",
  "relativePath": "...",
  "reason": "EndpointRestartedWithClaimedMarker",
  "observedAt": "2026-05-20T08:30:00Z",
  "originalMarkerPath": "working/<actionId>.ready.json",
  "originalPayloadPath": "<staging>/working/<actionId>.aegissync-part",
  "observedPayloadSizeBytes": 12345,
  "message": "Endpoint host restarted; in-process operation did not own this claim on resume."
}
```

Identity (`runId`, `actionId`, `relativePath`) is duplicated into `abandoned.json` so a reader can understand the record
without parsing the marker. The full marker and event log remain beside it as forensic sources.

### 4.4 `AbandonReason` (Domain enum, closed set)

| Code                                  | Meaning                                                                            |
|---------------------------------------|------------------------------------------------------------------------------------|
| `EndpointRestartedWithClaimedMarker`  | Found a `working/` claim on startup; no live operation owned it.                   |
| `PayloadWithoutReadyMarker`           | Found an `.aegissync-part` payload with no matching ready marker.                  |
| `MarkerReferencesMissingPayload`      | Ready marker present but the payload it references is absent on disk.              |
| `MalformedMarker`                     | Ready marker fails to parse, fails schema validation, violates trusted-pair        |
|                                       | authorization, or violates optional restricted-path policy.                        |

Extension is allowed; additions are intentional and require the Domain enum to grow.

## 5. Recovery decision table (endpoint)

Run once at endpoint startup, before the watcher loop begins. Each item below is evaluated for every artifact found in `incoming/` or `working/`.

| Location    | Marker      | Payload     | Per-claim log present | `IsActive`? | Action                                                            |
|-------------|-------------|-------------|-----------------------|-------------|-------------------------------------------------------------------|
| `incoming/` | valid       | n/a         | n/a                   | n/a         | Leave in `queued`. Watcher will process normally.                 |
| `incoming/` | malformed   | n/a         | n/a                   | n/a         | Abandon with `MalformedMarker`.                                   |
| `incoming/` | valid       | absent      | n/a                   | n/a         | (Normal: payload arrives separately.) Leave in `queued`.          |
| `incoming/` | absent      | present     | n/a                   | n/a         | Abandon with `PayloadWithoutReadyMarker`.                         |
| `working/`  | valid       | present     | present               | true        | Live operation owns it. Leave as-is; the operation continues.     |
| `working/`  | valid       | present     | present               | false       | Abandon with `EndpointRestartedWithClaimedMarker`.                |
| `working/`  | valid       | absent      | present               | false       | Abandon with `MarkerReferencesMissingPayload`.                    |
| `working/`  | absent      | present     | present               | false       | Abandon with `PayloadWithoutReadyMarker`.                         |
| `working/`  | malformed   | any         | any                   | false       | Abandon with `MalformedMarker`.                                   |
| `working/`  | valid       | present     | absent                | false       | Abandon with `EndpointRestartedWithClaimedMarker`.                |
|             |             |             |                       |             | (Missing log = not freshly resumed.)                              |

The recovery service writes an `Abandoned` event into the per-claim log (creating it if absent) before moving artifacts.

Recovery is idempotent: re-running it produces no further changes.

## 6. What gets moved vs only recorded

- **Moved:** the ready marker, the payload (if present), and the per-claim event log all move from their original folder into
  `abandoned/<runId>/<actionId>/`. This is a metadata-only move within a volume.
- **Recorded:** `abandoned.json` is written **after** the move completes, so its presence implies the move has happened.
  The final `Abandoned` event is appended to the per-claim log immediately before the move.
- **Never deleted:** consistent with `SR-STAGE-008`, recovery never deletes. Cleanup of `abandoned/` is operator policy,
  deferred to Phase 14.
- **Endpoint policy:** all moves are subject to endpoint trust and, when enabled, optional restricted-path policy.
  A recovery move that would violate policy is a recovery failure, not a silent success; it must be logged and surfaced.

## 7. Master-side parity

The master applies the same model to its own FIREBIRD-side staging:

- A per-action event log already exists in `action-events.jsonl` at the job level; for staging artifacts, the master would write
  a small per-staging-payload log next to the payload itself (analogous to the endpoint's per-claim log) so the master's
  `StaleStagedPayloadReaper` can reason about ownership the same way.
- `AbandonReason` is shared Domain vocabulary; the master would use `MasterRestartedWithStagingPayload`, `PayloadWithoutEventLog`,
  `MalformedEventLog` initially. (Naming may shift slightly during implementation; the principle is shared.)
- The master would also keep an in-process `IMasterOperationRegistry` mirroring the endpoint registry pattern. Same shape, same role.

**Implementation status (Phase 7):** the FIREBIRD→AEGIS direction has no FIREBIRD-side staging volume — `MasterStagingService`
writes payloads directly into `<destinationVolume>\.AegisSyncStaging\` on AEGIS via SMB. Every staging artifact that needs reaping
lives on AEGIS and is therefore owned by the endpoint policy boundary (architecture §5, §16). The endpoint's recovery
(see §5 of this document) catches every Phase-7 stale-payload case — including orphan `.aegissync-part` files the master wrote
before crashing without publishing a marker — under `PayloadWithoutReadyMarker`.

Master-side reaping infrastructure (`IMasterOperationRegistry`, master-side per-payload event log, `StaleStagedPayloadReaper`)
is therefore deferred. It will land alongside Phase 11 (AEGIS→FIREBIRD direction), when FIREBIRD gains its own staging volume that
the master, not the endpoint, owns. The shared `AbandonReason` enum already carries the master-side reason codes so the vocabulary
stays stable.

## 8. Master aggregation and reporting

The master is the sole reporter. Its sources for total run state are:

1. Its own `action-events.jsonl` (per-action job event log).
2. Endpoint-written artifacts read from the endpoint job folder:
   - `completed/<actionId>/` — success result.
   - `failed/<actionId>/` — verification or finalization failure.
   - `abandoned/<runId>/<actionId>/` — endpoint-side abandonment.
3. Master-side abandonment artifacts under its own staging root.

`MasterRecoveryService`, invoked at master startup before the submit-watch loop:

1. Lists non-terminal jobs from `IJobStore`.
2. For each, walks `completed/`, `failed/`, and `abandoned/` in the endpoint job folder. Any artifact whose outcome is not already
   recorded in the master's event log produces a synthesized event (`EndpointReportedCompleted`, `EndpointReportedFailed`,
   `EndpointReportedAbandoned`).
3. Reaps master-side staging via `StaleStagedPayloadReaper`.
4. Hands the job to `ResumableStagedExecutor.RunResumeAsync`, which loads current state via `CurrentStateReplay` and runs only
   non-terminal actions.

Reports v3 add a top-level "abandoned" section grouped by reason. The user sees endpoint abandonments and master abandonments as
separate subsections, both with reason counts and per-action detail.

## 9. Explicit rejection of time-based stale rules

Phase 7 contains **no** logic that asks "is this older than N seconds/hours/days?" as a basis for any safety decision. In particular:

- The endpoint recovery decision table does not branch on artifact age.
- The master recovery does not branch on artifact age.
- Reaping is triggered by missing or invalid durable state, not by elapsed time.

If a future operational-hardening phase introduces a time-based policy (e.g. "auto-prune `abandoned/` entries older than 90 days"),
that policy applies to **disposal of terminal data**, never to **classification of in-flight state**. The distinction is load-bearing.

## 10. Implementation status

Phase 7 is implemented for the current FIREBIRD-to-AEGIS topology.

- Endpoint claim events are persisted as JSON Lines with Domain-owned event vocabulary and
  Infrastructure-owned file adapters.
- The runtime endpoint operation registry is implemented and remains separate from durable truth.
- Master startup recovery reconciles endpoint `completed/`, `failed/`, and `abandoned/` artifacts
  into the master event stream before resuming non-terminal work.
- Master-side staging reaping remains intentionally deferred until Phase 11 because the current
  FIREBIRD-to-AEGIS path stages on AEGIS-owned volumes.
- CLI inspection exists through `aegissync abandoned list` and `aegissync abandoned show`.

## 11. Cross-references

- `docs/AegisSync-ImplementationPlan.md` — Phase 7 section.
- `docs/AegisSync-SystemArchitecture.md` — §11 (per-action state model), §12 (job-level resume), §13 (failure scenarios),
  §14 (failed payload handling).
- `docs/AegisSync-SafetyRequirements.md` — `SR-JOB-004`, `SR-STAGE-008`, `SR-ENDPOINT-002`.
- `.agents/standards/service-and-job-design.md` — endpoint protocol and safety checklist.
- `.agents/context/decisions.md` — ADR-009, ADR-013.
