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
  root routing, endpoint-work request creation, recovery/reconciliation, progress aggregation, and
  reports.
- Endpoint firebird owns FIREBIRD-local file stats, enumeration, hashing, source proof, optional
  restricted-path policy, and endpoint-work result/progress artifacts for FIREBIRD roots.
- Endpoint aegis owns AEGIS-local file stats, enumeration, hashing, destination verification,
  finalization, optional restricted-path policy, failed payload evidence, and endpoint-work
  result/progress artifacts for AEGIS roots.

## Preparation Pipeline State

Current implementation:

- The orchestrator builds endpoint preparation requests by endpoint/side and waits for the broad
  metadata phase before importing manifests.
- Selective checksum work is dispatched after metadata import. Fast compare uses metadata only;
  checksum compare asks endpoints to hash content where policy requires it.
- Step 1 progress still uses overloaded byte/file fields and UI wording that can imply file
  payload bytes were read during metadata enumeration.

Active target design:

- Preparation should become folder-pair/root granular.
- Endpoints should schedule endpoint-local scan and hash work through endpoint-owned volume lanes:
  one operation at a time per endpoint-local volume, concurrent work across independent volumes.
- Windows volume identity is the preferred lane key when available. Drive roots, UNC/share roots,
  or normalized root keys are conservative fallbacks.
- Metadata scanning and content hashing should be separate progress concepts. Fast compare scans
  metadata only; checksum compare hashes content endpoint-locally only when required by policy.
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

Endpoint-work roots contain:

- `incoming/*.endpoint-work.json` request artifacts;
- `working/*.endpoint-work.json` claimed artifacts;
- `working/*.endpoint-progress.json` progress artifacts;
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
- Destination-local checksum verification is required before finalization.
- Source proof must detect source drift where endpoint-source work is used.
- Destination preconditions are rechecked before finalization.
- Endpoint failures and failed payloads are durable and inspectable.
- Recovery never invents endpoint success without terminal endpoint-work result evidence.
- Endpoint services do not execute arbitrary remote commands.
- Destructive operations require explicit approved planned actions.
- Suspicious batches are blocked or escalated before execution.
- Two-way sync requires stored baseline state and remains future work.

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
