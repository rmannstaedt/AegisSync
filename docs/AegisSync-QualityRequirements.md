# AegisSync Quality Requirements

Quality requirements describe how AegisSync should behave as a system, independent of individual feature details.

## Reliability

### QR-REL-001 — Explicit failure over silent success

AegisSync shall prefer explicit failure reporting over silent success.

### QR-REL-002 — Long-running work survives UI closure

Long-running sync jobs shall not depend on the WPF UI remaining open.

### QR-REL-003 — Restart recovery

AegisSync shall reconstruct non-terminal job state after service or machine restart.

### QR-REL-004 — Per-action state is inspectable

Action state transitions should be durable and inspectable.

## Auditability

### QR-AUDIT-001 — Runs leave an audit trail

Each run shall leave sufficient artifacts to understand what was compared, planned, executed, verified, skipped, failed, and reported.

### QR-AUDIT-002 — Artifacts use inspectable formats

Configuration, manifests, plans, jobs, action logs, endpoint results, and reports should use JSON, JSON Lines, Markdown, HTML, or similarly inspectable formats.

### QR-AUDIT-003 — Reports contain summary and detail

Reports should contain both high-level summaries and enough detail to investigate failures or mismatches.

## Scalability and performance

### QR-SCALE-001 — Multi-terabyte posture

AegisSync shall be designed for multi-terabyte datasets and large file sets.

### QR-SCALE-002 — Streaming file operations

AegisSync must not require large file contents to be loaded into memory.
Directory traversal for scan and manifest/deep-verification workflows should also stream entries
instead of materializing large directory levels before progress can continue.

### QR-SCALE-003 — Progressive output

Long-running scan, hash, transfer, and verification operations should write progress and results incrementally where practical.

A scan waiting on a lock should release its execution slot and storage lane while
retaining its claim. Measure retry costs with locks at both ends of a large batch.
On a warm retry, read states and proofs for pending rows only. Include complete
validation at publication and after losing the in-memory hint. Scan lock journal
writes should grow with transitions, including publication headers. A poll that
does not change a scan lock must not rewrite the journal.

### QR-NET-001 — Avoid network read-back verification

AegisSync shall avoid reading all destination file contents over the network for verification when an endpoint service can hash locally.

### QR-PERF-001 — Fast compare remains lightweight

Fast preparation, Refresh and Review edits must perform zero file-content reads for comparison.
The source and receiver still verify every transfer.

### QR-PERF-002 — Run with deep verify is allowed to be slow

Run with deep verify is intentionally slower because it uses checksum compare for every enabled
folder pair in the current preparation. The UI should label it explicitly and route the user to the
normal review plan before execution.

## Maintainability

### QR-MAINT-001 — Clean/Layered Architecture is required

AegisSync shall preserve Clean/Layered Architecture and inward dependency direction.

### QR-MAINT-002 — SOLID design principles are required

Classes should be small, clear, and have one primary reason to change.

### QR-MAINT-003 — Abstractions justify themselves

Add abstractions only when they clarify ownership, isolate dependencies, or remove real duplication.

### QR-MAINT-004 — UI mechanics stay in UI layers

WPF-specific mechanics belong in Presentation or WPF code-behind, not Domain or Application.

### QR-MAINT-005 — Infrastructure does not own policy

Infrastructure implements Application abstractions and must not make sync-policy decisions.

## Testability

### QR-TEST-001 — Core logic is testable without GUI

Core sync logic shall be testable without the WPF UI.

### QR-TEST-002 — Filesystem behaviour uses temporary-directory integration tests

Filesystem scanning, hashing, staging, endpoint-work artifacts, finalization, and failure handling should be covered with temporary-directory integration tests where practical.

### QR-TEST-003 — Safety rules receive test coverage

Critical safety rules should be covered by automated tests when implementation exists.

### QR-TEST-004 — Large-file tests are optional

Large-file and stress tests should be optional and outside the default fast test suite.

## Usability

### QR-UX-001 — Calm operational UI

The UI should feel like a calm operational tool, not a decorative dashboard.

### QR-UX-002 — Dangerous states are visible

The UI should clearly show deletion, overwrite, conflict, no-verification, mismatch, source-changed, and failed states.

### QR-UX-003 — Progress uses meaningful categories

Progress should distinguish planned, approved, pending, copying, awaiting verification, verified, finalized, skipped, failed, cancelled, and mismatched where relevant.

### QR-UX-004 — ETA is cautious and execution-model aware

Throughput and ETA should be produced by Application/orchestrator code, not reconstructed in the
UI. ETA should separate copy and verification work, include enough action overhead to avoid
obvious optimism for many-small-file jobs, mark low confidence when samples are thin, and reflect
the actual execution model: sequential while execution is sequential, pipelined only after
concurrent execution exists.

## Deployment and operations

### QR-OPS-001 — Windows compatibility

AegisSync targets Windows desktop environments and Windows filesystems.

### QR-OPS-002 — Services support console mode

Service roles should be runnable in console mode during development and troubleshooting.

### QR-OPS-003 — Runtime deployment does not require SDK

Runtime machines require the appropriate .NET runtime for framework-dependent deployments, or no separate runtime for self-contained deployments.
They require the .NET SDK only for build/test/debug workflows.

### QR-OPS-004 — Artifact cleanup is conservative

Cleanup of job, staging, failed, abandoned, and report artifacts must be conservative and reportable.
