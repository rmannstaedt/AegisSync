# AegisSync Decisions

This file records durable architectural and implementation decisions for AI-assisted work. Update it when a decision changes or a new durable decision is made.

## ADR-001 — Verified sync over blind copy

AegisSync exists to produce trustworthy synchronization jobs, not merely to copy files.

Consequences:

- Copy completion alone is not success.
- Modified/new files are checksum-verified by default.
- Reports and durable artifacts matter.

## ADR-002 — Staged workflow

The workflow is:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Compare and execution are intentionally separated by a reviewable plan.

## ADR-003 — Initial topology

The initial real-world topology is:

```text
FIREBIRD: UI + master service
AEGIS: endpoint service
```

The UI controls and observes. The master service executes. The endpoint service verifies and finalizes local payloads.

## ADR-004 — Service-owned long-running work

Long-running transfer, hashing, verification, finalization, durable execution, and resume logic belong in services and Application workflows,
not in WPF code-behind or UI ViewModels.

## ADR-005 — Endpoint-local verification

For networked folder pairs, destination-side verification should be performed locally by the endpoint service to avoid reading
multi-terabyte destination contents back over SMB.

## ADR-006 — File-based endpoint protocol first

The initial remote endpoint communication model uses SMB-visible job/staging/result folders rather than a custom remote API.

Consequences:

- Remote coordination remains inspectable.
- Job/result artifacts are ordinary files.
- Endpoint allowlists and ready markers are mandatory safety controls.

## ADR-007 — Destination-volume staging

Large payloads should be staged on the same volume as their final destination to permit cheap same-volume finalization moves.

## ADR-008 — Ready markers declare payload completeness

Endpoint services process ready markers, not raw payload files. A ready marker is written only after payload copy is complete and closed.

## ADR-009 — Job-level resume, not partial-file resume initially

AegisSync supports job-level resume. Interrupted individual file transfers may be redone from the beginning. Partial-file resume is not an early requirement.

## ADR-010 — One-way first, two-way later

The first stable feature set is verified one-way synchronization. Two-way sync requires stored baseline state and explicit conflict handling.

## ADR-011 — Inspectable artifacts

Profiles, manifests, plans, job state, endpoint results, and reports should use inspectable formats such as JSON, JSON Lines, Markdown, and HTML.

## ADR-012 — Hyphenated documentation filenames

Documentation filenames use hyphens, for example `PROJECT-GUIDE.md` and `AegisSync-SystemArchitecture.md`.
