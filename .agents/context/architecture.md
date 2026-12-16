# AegisSync Architecture Context

Current durable topology:

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

## Responsibilities

- UI controls and observes. It edits profiles, starts preparation tasks, reviews plans, approves
  runs, displays progress, opens reports, and previews setup cleanup. It does not hash, transfer,
  verify, finalize, or coordinate endpoint-local work directly.
- Orchestrator owns sync policy, safety gates, durable job state, preparation coordination, endpoint
  root routing, upfront signed endpoint-work bucket dispatch, recovery/reconciliation, progress
  aggregation, and reports.
- FIREBIRD owns left endpoint-local paths and AEGIS owns right endpoint-local paths.
  The approved direction selects the worker that produces source proof and the worker that verifies
  and commits the destination. Each endpoint enforces its local policy and writes its own artifacts.

## Reservation and recovery boundaries

- Admission and startup require complete reservation evidence. Display listings can be partial.
  The Orchestrator owns the path and capacity decision, including settlements during a capacity sample.
- Endpoint spool approval covers preparation, imports and execution. For approved two-way root
  recreation the signed creation and matching endpoint journal bind later writes and verification
  to the actual directory identity. Missing evidence cannot advance the baseline.
- The queue owner periodically reconciles inactive claims. An observation can yield while the
  endpoint continues working. Only terminal persistence permits release of a run's batch cache.
  Control of this cache stays local to the Orchestrator.

## Preparation Pipeline State

Current implementation:

- The orchestrator builds endpoint preparation requests at folder-pair/root granularity.
- Endpoints schedule endpoint-local scan and hash work through endpoint-owned volume lanes.
  Metadata enumeration uses a distinct priority lane and does not wait behind content hashing for
  the same endpoint-local volume. Heavier content-hash, transfer, and verification work remains
  bounded through endpoint I/O lanes.
- Windows volume identity is the preferred lane key when available. Drive roots, UNC/share roots,
  or normalized root keys are conservative fallbacks.
- Selective checksum work is dispatched per folder pair after that pair's metadata import. Fast
  compare uses metadata only. Checksum compare asks endpoints to hash same-size counterpart files
  where the hash can affect the plan; missing counterparts and size-different counterparts are
  known mismatches and skip preparation hashing.
- Failed folder pairs are returned as skipped pair results, omitted from generated review plans,
  and surfaced to the user before `Run` through preparation summary / Plan review warning context.
- Metadata scanning and content hashing are separate progress concepts. Fast compare scans metadata
  only; checksum compare hashes content endpoint-locally only when required by policy.
- The orchestrator remains the policy owner. Endpoints own local execution ordering and resource
  protection, but never choose sync policy or copy direction.

## Layering

Allowed dependency direction:

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

- Domain contains profiles, endpoints, manifests, plans, jobs, reports, endpoint-work contracts, and
  value objects. It has no filesystem, JSON, service, WPF, or transport dependencies.
- Application owns workflows, policy, ports, preflight, compare, planning, execution coordination,
  endpoint-work orchestration, verification coordination, recovery, and report models.
- Infrastructure owns concrete filesystem, hashing, JSON/JSONL persistence, endpoint-work artifact
  stores, submit stores, report writers, and HTTP clients.
- Presentation owns ViewModels and UI state only.
- Service, CLI, and WPF executable projects compose the system.

## Endpoint-work protocol

Endpoint communication is file-based. The orchestrator is configured with an endpoint root map such
as `firebird=<path>` and `aegis=<path>`. Each endpoint process has one local `--jobs <folder>` root.

Approved sync execution is submitted as endpoint-owned source and destination batches, normally
scoped to a folder pair. The orchestrator decides approved actions and safety gates, records a
dispatch proof, and publishes the signed buckets up front. Endpoints own local ordering, resource
scheduling, source proof production, destination proof waiting, restart recovery, and
progress/result artifacts inside the batch.

Endpoint-work roots contain:

- `incoming/*.endpoint-work.json` request artifacts;
- `working/*.endpoint-work.json` claimed artifacts;
- `working/*.endpoint-progress.json` progress artifacts;
- `working/*.endpoint-activity.jsonl` activity artifacts;
- `working/*.<actionId>.endpoint-item-state.json` item-state artifacts;
- `working/*.<actionId>.endpoint-source-proof.json` source proof sidecars;
- `completed/<operationId>/result.json`;
- `failed/<operationId>/failure.json`;
- `failed/<operationId>/payload.aegissync-failed` when failed destination payload evidence is preserved.

Endpoint-work requests are signed by the trusted orchestrator. Endpoints validate authorization and
endpoint id before endpoint-local I/O. Optional restricted-path policy fails closed before local
source, payload, or destination access.

## Safety invariants

- Plans before actions.
- UI controls; services execute.
- Copy completion alone is not proof.
- Source-side proof for a copied payload is produced exactly once: execution reuses an approved
  preparation checksum when available, otherwise the source endpoint hashes while staging.
- Destination-local checksum verification is required before finalization.
- Destination work may be authorized before source staging completes, but finalization must wait for
  matching source proof/payload and destination-local verification.
- Source proof must detect source drift where endpoint-source work is used.
- Destination preconditions are rechecked before finalization.
- Endpoint failures and failed payloads are durable and inspectable.
- Completed rows remain completed across restart.
- Process-down recovery does not count as a row processing failure attempt.
- Real row processing failures retry twice, for three total attempts, before the row is failed.
- Recovery never invents endpoint success without durable endpoint item/result proof.
- Endpoint services do not execute arbitrary remote commands.
- Destructive operations require explicit approved planned actions.
- Suspicious batches are blocked or escalated before execution.
- Two-way sync uses immutable verified baseline generations owned by the Orchestrator. Each
  reviewed effect binds its direction, and recovery and control use durable endpoint operation routes.
  The Orchestrator applies verified actions to the reviewed inventories. Endpoints confirm root
  identity at completion without rescanning trees. See [ADR-025](decisions.md#adr-025---derive-the-two-way-baseline-from-review-and-verified-outcomes).

## Runtime surface

- `AegisSync.Service --role orchestrator` starts the orchestrator.
- `AegisSync.Service --role endpoint` starts an endpoint.
- `AegisSync.Service.Endpoint` is a Visual Studio launch helper for running extra endpoint service
  processes from the solution.
- `AegisSync.Presentation.Wpf --orchestrator-url <url>` points the WPF UI at the orchestrator.
- CLI commands are development/diagnostic helpers plus submit/status/report operations.

## Current implementation shape

The codebase has been cleaned around the no-compatibility topology:

- Orchestrator HTTP/control types use orchestrator names.
- Endpoint services run endpoint-work processing and recovery only.
- Orchestrator startup requires endpoint roots for `firebird` and `aegis`.
- Reports use the endpoint-coordinated execution model.
- Setup cleanup previews endpoint-work roots, submit queue, jobs, profiles, scratch, and reports
  without directly touching source/destination roots.
