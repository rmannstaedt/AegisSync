# AegisSync Handoff

## Purpose

Use this file to continue work in a later AI-assisted session. Keep it current when substantial
design, implementation, documentation, or safety context changes occur.

## Project Summary

AegisSync is a Windows-based verified file synchronization system for controlled synchronization
between local and networked machines. Its initial target is FIREBIRD-to-AEGIS synchronization of
large multi-terabyte file sets with endpoint-local verification.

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

## Restart Handoff — 2026-05-31

Treat the current worktree and repository docs as the source of truth. At the start of the
documentation refresh, `git status --short` was clean.

Current implementation state:

- Implemented through Phase 9.1 for the current product surface.
- The WPF visible shell is now centered on the Jobs hub; the old left navigation rail is no longer
  the primary UI model.
- Jobs load quickly with an initial loading state, then populate run/details/task context in staged
  background refreshes.
- Run details show live per-file rows, copy/verify bytes, current and last-minute throughput,
  cautious sequential ETA, and paused ETA markers.
- Run details can be detached into windows pinned to the selected run snapshot.
- Deep verification is master-service owned, available from CLI and WPF, and writes Markdown/JSON
  reports.
- Reports include clear summaries plus per-action detail including expected/actual hashes. Cancelled
  jobs can still produce reports for actions that reached durable states.

Recent safety/code-review hardening now in the tree:

- Staged execution proves the reviewed plan checksum before copy/finalization and fails the job on
  source drift or plan checksum mismatch.
- Invalid plan action `approval` values and invalid profile enum values fail closed.
- `JobStatus.Failed` is a first-class terminal state for automatic safety/action failures.
- Case-only path conflicts become ignored `Report` actions with `ActionReason.NameConflict`.
- Preflight checks destination volume free space through the nearest existing parent/root when the
  configured destination folder does not exist.
- Failed file-based submissions become normal failed job artifacts when safe/readable, or
  `failed-submissions/<timestamp-safe-id>/failure.json` records when unsafe/unreadable.
- `FileSystemReader` streams scan/deep-verification enumeration and no longer materializes each
  directory level before yielding entries.
- CLI `execute` updates `job.json` to `Running` and then to the terminal outcome.

## Current Recommended Next Step

Check for active implementation plans in the `.ai/implementation-plans/active/` folder. If none exist or they are not relevant,
the next product slice is still Phase 9.2:

1. Implement hard destination-space preflight safety with per-volume peak-space accounting.
2. Preserve a minimum 1 MB free-space buffer after every simulated step.
3. Allow only explicit approved deletes or shrinking overwrites to release space.
4. Keep the model in Application/master-service code, not WPF.

After Phase 9.2, implement Phase 9.3 bounded concurrent staged execution so the master can copy
later files while the endpoint verifies/finalizes earlier files. The current executor is still
sequential, and ETA should remain sequential until that execution model changes.

## Must-Read Files For Code Work

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-CliReference.md`
- numbered rule catalogs under `docs/`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- relevant `.ai/standards/*`

For Phase 9.2, start with:

- `src/AegisSync.Application/Services/PreflightService.cs`
- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
- `src/AegisSync.Application/Services/MasterPlanSubmissionService.cs`
- `src/AegisSync.Domain` plan/action/job models
- existing Application and Service tests around preflight, staged execution, submit, and job status

For Phase 9.3, also inspect:

- `docs/AegisSync-Performance-Evaluation-Design.md`
- `src/AegisSync.Application/Services/JobExecutionProgressCalculator.cs`
- `src/AegisSync.Application/Services/JobPauseController.cs`
- `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
- `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`

## Critical Invariants

- Copy completion alone is not proof of success.
- Sync plans are generated and reviewed before execution.
- UI controls and observes; services execute long-running work.
- Durable wizard preparation work is master-owned, filesystem-path safe, cancellable, and drained
  on master-service shutdown.
- Modified/new files are checksum-verified by default.
- Staged execution must prove the reviewed plan checksum before trusting copied bytes.
- Endpoint services verify staged payloads locally before finalization.
- Ready markers are written only after payload copy is complete and closed.
- Endpoint work is authorized by trusted-pair ready-marker signatures in the service-host topology.
- Optional restricted-path mode may constrain endpoint roots when enabled.
- Destructive operations are valid only when explicitly planned and accepted.
- Suspicious mass overwrite/delete/extension-change plans must be blocked or escalated before
  execution.
- Invalid safety-affecting artifacts fail closed.
- Failed submit claims do not stay in the active queue indefinitely.
- Endpoint services do not execute arbitrary remote commands.
- Two-way sync requires baseline state.

## Verification Status

No build or test run is required for documentation-only changes. For the recent code hardening, the
relevant source and tests exist in the tree; run focused tests plus a full solution test before the
next implementation commit:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
```

## Session Completion Checklist

When ending a session, update this file if any of these changed:

- architecture decisions;
- implementation progress;
- test status;
- known risks;
- next recommended task;
- documentation filenames or structure.
