# AegisSync Decision Context

This file records durable decisions that should guide future implementation.

## ADR-001 - UI Controls, Services Execute

Decision: WPF is a control and observation surface. Backend work belongs to the orchestrator and
endpoint services.

Rationale: Long-running filesystem work must be resumable, auditable, and independent of UI
lifetime.

Implications:

- ViewModels call Application services or orchestrator control ports.
- WPF code-behind remains WPF-only.
- Transfer, hashing, verification, finalization, persistence, and sync-policy decisions do not
  belong in the UI.

## ADR-002 - Three-Role Runtime Topology

Decision: The durable topology is:

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

Rationale: Both machines perform endpoint-local work. The policy and presentation responsibilities
are separate from endpoint execution.

Implications:

- The orchestrator coordinates two endpoint services instead of behaving as a special endpoint.
- Endpoint roots are addressed by endpoint id.
- Public service roles are `orchestrator` and `endpoint`.

## ADR-003 - File-Based Endpoint Work

Decision: Endpoint communication uses file-based endpoint-work request, progress, and result
artifacts rather than HTTP/HTTPS endpoint calls.

Rationale: SMB-visible files are simpler for the current environment and avoid firewall complexity.

Implications:

- Orchestrator startup requires endpoint root mappings for `firebird` and `aegis`.
- Each endpoint process has one local `--jobs <folder>` root.
- Endpoint-work artifacts must be durable, inspectable, and safe after restart.

## ADR-004 - Trusted-Orchestrator Authorization

Decision: Endpoint-work requests must be signed by the configured trusted orchestrator and matched
to the local endpoint id before endpoint-local I/O.

Rationale: Endpoint services must not become general remote execution agents.

Implications:

- Missing, malformed, mismatched, or invalid signatures fail closed.
- Optional restricted-path policy applies after authorization and before local path access.
- Endpoint services write durable failure artifacts for rejected work where safe.

## ADR-005 - Plan Before Execution

Decision: Sync plans are first-class artifacts that must be generated and reviewed before execution.

Rationale: Operators need visibility into what will change before any mutation occurs.

Implications:

- Destructive operations require explicit planned actions and approval.
- Suspicious-plan gates run before runnable work is submitted.
- CLI and service paths must not bypass plan review semantics.

## ADR-006 - Checksum Proof Before Success

Decision: Copy completion is not success. Destination finalization requires endpoint-local checksum
verification, and reports must distinguish copy, verification, finalization, and failure.

Rationale: Network copies can complete without proving destination content.

Implications:

- Destination endpoints hash staged payloads locally.
- Destination preconditions are rechecked before finalization.
- Failed payloads and failed endpoint operations leave durable evidence.

## ADR-007 - Same-Volume Staging

Decision: Large destination payloads should stage on the same volume as the final destination.

Rationale: Same-volume finalization can use atomic or near-atomic filesystem operations and avoids
cross-volume move surprises.

Implications:

- Staging path resolution is a neutral Application helper.
- Staged payloads use AegisSync-reserved names.
- Plain `.part` semantics are not trusted because real files may use that suffix.

## ADR-008 - Resume Without Time-Based Staleness

Decision: Startup recovery classifies durable artifacts by explicit state and ownership evidence,
not by age alone.

Rationale: Long transfers may legitimately take a long time, and wall-clock thresholds can create
false abandonment.

Implications:

- Orchestrator recovery needs durable dispatch proof and endpoint result proof.
- Endpoint recovery treats claimed endpoint-work artifacts according to ownership and terminal
  artifacts.
- Cleanup remains explicit, previewed, and reportable.

## ADR-009 - Fail Closed On Safety-Affecting Artifact Values

Decision: Invalid enum/status/policy values in profiles, plans, jobs, and endpoint-work artifacts are
errors, not permissive defaults.

Rationale: Silent defaulting can turn corrupt or unfamiliar data into unsafe actions.

Implications:

- Parsers reject unknown safety-affecting values.
- Reports and failed artifacts preserve diagnostic reason text.
- Format changes require documentation and tests.

## ADR-010 - Compatibility Is Not Preserved

Decision: The current cleanup does not preserve transitional aliases, old artifact schemas, or
singular endpoint-root assumptions.

Rationale: There is no production durable history to migrate, and simplifying the topology reduces
future safety and maintenance risk.

Implications:

- New docs and tests should describe only the three-role topology.
- Old compatibility-only tests and commands should not be reintroduced.
- Future work should build on endpoint-work contracts.

## ADR-011 - Endpoint-Owned Volume Lanes For Preparation Work

Decision: Endpoint services should own endpoint-local scheduling for preparation scan/hash work by
local volume. Work on the same endpoint-local volume is serialized. Work on different endpoint-local
volumes may run concurrently.

Rationale: The endpoint has the best local knowledge of its disks and must remain in control of
endpoint-local resource use. The orchestrator should decide what work is needed, but not micromanage
local disk concurrency.

Tradeoffs:

- This adds an endpoint-local scheduler and a volume identity abstraction.
- It may serialize more than strictly necessary when volume identity cannot be resolved.
- It avoids misleading orchestration-level assumptions about disk locality.

Implications:

- Windows volume identity is the preferred lane key when it can be resolved.
- Drive root, UNC/share root, or a conservative normalized root key may be used as fallback.
- Metadata scan work uses a distinct priority lane and does not wait behind content hashing for the
  same volume.
- Heavier content-hash, transfer, and verification work remains bounded by endpoint I/O lanes.
- Application owns the scheduler contract; Infrastructure owns concrete Windows volume identity
  resolution.
- Implemented in the endpoint preparation path on 2026-06-07.

## ADR-012 - Preparation Progress Separates Metadata Scan From Content Hash

Decision: Preparation progress should distinguish metadata scanning from content hashing. UI text
must not label metadata enumeration as file content being read.

Rationale: Fast compare only needs path, size, and modified timestamp metadata. Calling that work
`Read` suggests payload bytes were read, which is false and confusing. Checksum compare and deep
verification are the flows that read file content to hash it endpoint-locally.

Implications:

- Fast compare progress should use terms such as `Scanning metadata` and `Scanned metadata`.
- Checksum compare progress should use terms such as `Hashing content` and `Hashed content`.
- One preparation ETA should remain, but it should be based on the active preparation work model.
- Step 1 must warn about skipped failed folder pairs before the user advances to Plan review.
- Implemented in the run-preparation path on 2026-06-07.
