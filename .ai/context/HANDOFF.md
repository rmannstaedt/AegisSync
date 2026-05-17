# AegisSync Handoff

## Purpose

Use this file to continue work in a later AI-assisted session. Keep it current when substantial design, implementation, or documentation changes occur.

## Project summary

AegisSync is a Windows-based verified file synchronization system for controlled synchronization between local and networked machines.
Its initial target is FIREBIRD-to-AEGIS synchronization of large multi-terabyte file sets with endpoint-local verification.

Core workflow:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Runtime topology:

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - master role

AEGIS
  AegisSync Service - endpoint role
```

## Must-read files

- `README.md`
- `AGENTS.md`
- `CLAUDE.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- numbered rule catalogs under `docs/`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`

## Critical invariants

- Copy completion alone is not proof of success.
- Sync plans are generated and reviewed before execution.
- UI controls and observes; services execute long-running work.
- Modified/new files are checksum-verified by default.
- Endpoint services verify staged payloads locally before finalization.
- Ready markers are written only after payload copy is complete and closed.
- Endpoint jobs are constrained by allowlists.
- Endpoint services do not execute arbitrary remote commands.
- Deletion is never default.
- Two-way sync requires baseline state.

## Current recommended next step

Begin implementation with a narrow, testable slice:

1. Define core domain model.
2. Implement relative path normalization.
3. Add initial tests.
4. Add manifest scan/write for local folders.
5. Add checksum support after metadata manifest generation works.

## Session completion checklist

When ending a session, update this file if any of these changed:

- architecture decisions;
- implementation progress;
- test status;
- known risks;
- next recommended task;
- documentation filenames or structure.
