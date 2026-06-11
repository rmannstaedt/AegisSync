# AegisSync Progress Context

Current date: 2026-06-07

## Current state

AegisSync is centered on:

```text
UI -> Orchestrator -> Endpoint firebird + Endpoint aegis
```

Current application version: **0.8 beta** (`0.8.0-beta` package metadata).

Implemented for the current product surface:

- core scan, compare, plan, local execute, report, and deep verification CLI flows;
- WPF control surface for profiles, folder pairs, preparation tasks, combined plan review, run
  approval, progress/status, reports, and setup cleanup;
- console-runnable service host with `orchestrator` and `endpoint` roles;
- endpoint-id-rooted file-based endpoint-work protocol;
- signed trusted-orchestrator endpoint-work requests;
- endpoint-local file stats, enumeration, hashing, source proof, destination verification, and
  finalization;
- endpoint-work progress, completed result, failed result, and failed payload artifacts;
- orchestrator durable job state, recovery, reconciliation, progress aggregation, reports, and
  failed-submission handling;
- destination-space proof before copy-action execution;
- suspicious-plan guards and explicit reviewed approval for suspicious batches;
- fail-closed profile/plan parsing and terminal `Failed` job state;
- Visual Studio launch profiles for Orchestrator plus a local endpoint-pair helper that hosts both
  Endpoint.Firebird and Endpoint.Aegis in one endpoint console.

## Recent cleanup progress

The active topology cleanup removed transitional compatibility surfaces:

- only `orchestrator` and `endpoint` service roles remain;
- WPF uses `--orchestrator-url`;
- CLI exposes current helper commands only;
- endpoint services process endpoint-work artifacts only;
- service startup uses endpoint root maps such as `firebird=<path>` and `aegis=<path>`;
- orchestration, recovery, status, setup cleanup, and tests use Orchestrator/Endpoint terminology.

## Recent version/documentation progress

- Application package, assembly, file, and informational versions were updated to `0.8 beta`.
- Presentation test fixtures that surface orchestrator health versions now use `0.8 beta`.
- Root README and project guide now document the current application version.
- `.ai/context/HANDOFF.md` was refreshed after the topology cleanup plan was completed.

## Recent UI and preparation progress

- Step 1 and Step 2 labels were simplified:
  - `Prepare run`;
  - `Build plan`;
  - `Review: <job name>`.
- Step 1 rolling average preparation speed now starts after 5 seconds and grows toward a rolling
  60-second window. The UI suppresses ETA once endpoint preparation has completed and only plan
  assembly remains.
- Endpoint preparation now runs as a folder-pair/root-granular pipeline:
  - endpoints schedule scan/hash work through endpoint-owned volume lanes;
  - metadata enumeration uses a distinct priority lane and does not wait behind content hashing for
    the same endpoint-local volume;
  - heavier content-hash, transfer, and verification work remains bounded through endpoint I/O lanes;
  - Fast pairs can advance after metadata manifests are imported;
  - Checksum pairs dispatch targeted endpoint-local hash work only where policy requires it;
  - failed pairs are returned as skipped pair results, omitted from generated review plans, and
    shown on the Prepare screen before Plan review.
- Step 1 preparation progress now separates metadata scanning from content hashing. It avoids the
  `Read:` label for metadata enumeration and uses one ETA based on the active preparation work
  exposed by the service. During checksum preparation, the determinate progress bar is based on
  content-hash work once hash work is known; metadata-represented bytes remain visible in the text
  summary but are not counted as completed hash progress. For one-way checksum pairs, the
  authoritative side's discovered metadata contributes the expected hash-work lower bound, so the
  first ready checksum pair is not presented as the final hash total. Receiving-side content is
  hashed only when metadata matches and a content-hash comparison is needed.
- Metadata-only endpoint preparation progress is throttled and does not write per-file hash activity
  rows. Final manifest totals remain durable and are still published when enumeration completes.
- Review-plan UI polish improved folder rows, reason labels, selected-row/detail behavior, folder
  context, bulk include/skip controls, and metadata/hash detail display.
- Normal sync execution now stays on the retained Review plan surface. The planned `Action` column
  remains stable before/during/after execution, and the former `Reason` column is now `State`,
  showing the compare reason before submission and per-file execution state once events arrive.
- `Run with deep verify` now uses the normal run preparation and plan-review flow with every
  enabled folder pair overridden to checksum compare for that preparation only. The saved job
  definition is not mutated by the override.
- Legacy deep-verification task/report artifacts may still be inspected when present, but they are
  no longer the primary user path for starting a deep verification from the Jobs or Profiles pages.

## Active implementation plan

There are no active implementation plans at this time.

Recently completed plan:

- `.ai/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`

Current plan status:

Implementation stages 1-6 are complete and the plan has been archived under `completed/`.

Implemented from the plan:

- endpoint-owned per-volume preparation scheduling;
- Windows volume identity as the preferred lane key with conservative fallbacks;
- root/folder-pair granular metadata operations;
- pair-level orchestrator pipelining;
- skipped failed-pair reporting before Plan review;
- separate metadata-scan and content-hash progress metrics;
- Step 1 terminology that avoids calling metadata enumeration `Read`;
- a single preparation ETA based on active preparation lanes exposed by the service.

## Known future work

- bounded concurrent endpoint-coordinated execution;
- delete, quarantine, rename-incoming, and other non-copy action phases;
- two-way sync with baseline state and conflict handling;
- Windows service installation/operator documentation;
- broader performance history and dashboarding beyond the current progress display.

## Verification expectations

After meaningful source changes run:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
```

Run CLI tests explicitly when CLI code changes, because the solution file may not include every CLI
test project:

```powershell
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
```

Opt-in WPF smoke tests require:

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = "1"
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```
