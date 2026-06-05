# AegisSync Progress Context

Current date: 2026-06-05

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
- `.ai/context/HANDOFF.md` was refreshed after the topology cleanup plan was completed; there are
  currently no active implementation plans under `.ai/implementation-plans/active/`.

## Known future work

- bounded concurrent endpoint-coordinated execution;
- delete, quarantine, rename-incoming, and other non-copy action phases;
- two-way sync with baseline state and conflict handling;
- scheduler hardening;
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
