# Implementation Plan: .NET 11 and NuGet upgrade

Status: Completed
Created: 2026-12-10
Last updated: 2026-12-10
Owner/context: Ruben / Codex
Plan file: `.agents/implementation-plans/completed/2026-12-10-dotnet-11-and-nuget-upgrade.md`

Related docs and guidance: `AGENTS.md`, `README.md`, `docs/PROJECT-GUIDE.md`,
`docs/AegisSync-CliReference.md`, `.agents/standards/coding-standards.md`, and the active
endpoint-autonomous restore/recovery plan. Follow `plan-runner`, `code-review`, and
`documentation-refresh` for execution, review, and closeout.

## Goal and boundaries

Upgrade all solution projects to stable .NET 11 and all existing direct NuGet references to the
latest compatible stable versions. Preserve the CLI and service command contracts, project
dependencies, WPF behavior, endpoint authorization, and persisted schemas. Keep the existing
xUnit test framework and VSTest discovery path. The endpoint recovery plan retains its separate
live acceptance test.

## Inventory and decision points

The solution had 16 projects targeting .NET 10 at the start of the upgrade. The WPF executable and
desktop test project use a Windows-specific target. SDK `11.0.101` and runtime `11.0.1`, including the Windows Desktop and
ASP.NET Core runtimes, are installed. The NuGet v3 package index published the following stable
versions on 2026-12-10.

| Package | Original | Initial upgrade |
| --- | --- | --- |
| CommunityToolkit.Mvvm | 8.4.0 | 8.4.2 |
| FlaUI.UIA3 | 5.0.0 | 5.0.0 |
| Microsoft.Extensions.Hosting | 11.0.0-preview.4.26230.115 | 11.0.1 in WPF, ASP.NET Core shared framework in service hosts |
| Microsoft.Extensions.Logging.Abstractions | 11.0.0-preview.4.26230.115 | .NET 11 shared framework |
| Microsoft.NET.Test.Sdk | 17.11.1 | 18.13.0 |
| System.CommandLine | 3.0.0-preview.4.26230.115 | 3.0.1 |
| xunit | 2.9.2 | 2.9.3 |
| xunit.runner.visualstudio | 2.8.2 | 4.0.2 |

Stable packages align the host and logging libraries with .NET 11 and replace the preview
dependency chain. The initial upgrade used v2 with the updated VSTest adapter. The follow-up below
records the migration to v3.

## Stages and verification

1. Retarget the solution projects to `net11.0` or `net11.0-windows` and update direct package
   references. Update the desktop smoke harness to look for the matching executable outputs.
   Restore with dependency auditing across the graph. Use isolated build and restore paths so
   verification can run alongside the current developer stack. Continue automatically after restore.
2. Build the solution and run the standard automated suite. Verify CLI and service help entry
   points, service integration, test discovery, and the resolved dependency graph. Fix any concrete
   compatibility regressions within those boundaries. Review changes and audit direct and transitive
   packages before continuing. Keep the opt-in desktop and recovery acceptance scenarios pending.
3. Refresh current framework references in the build documentation and agent guidance, then archive
   this plan and update the Visual Studio solution entry. The recovery plan stays active until its
   live acceptance test passes.

Isolation provides the rollback point for verification. A build or test failure must be diagnosed
before accepting the upgrade. A dependency that cannot move to its latest stable version must be
documented with the compatibility evidence.

## Final User Test Instructions

Post-completion user test: mandatory.

Build or launch the fresh .NET 11 local stack with the installed SDK and runtime. In WPF, wait for
the orchestrator to report **Ok**, then run the saved two-pair control scenario using fresh test
destinations. Confirm that both pairs reach **Completed** and every approved file reaches **Done**.
Use the endpoint recovery plan for the process-interruption scenarios and preserve the existing H:
failure artifacts for comparison.

## xUnit v3 follow-up

Status: Completed on 2026-12-10.

Visual Studio flagged `xunit` 2.9.3 after the version update. A NuGet deprecation scan confirmed
that the v2 package and four of its transitive packages are deprecated. Replace `xunit` in all
seven test projects with xUnit v3 4.0.4 and make the test projects executable as required by v3.
Use the official `xunit.v3.mtp-off` package to retain VSTest on .NET 11 with the existing Visual
Studio adapter 4.0.2 and Microsoft.NET.Test.Sdk 18.13.0. The default v3 package includes Microsoft
Testing Platform and requires a different `dotnet test` runner on .NET 11.

Restore and build in separate output. Run the standard test suite and compare its discovery and
outcomes with the .NET 11 baseline of 1,013 passes and four opt-in skips. Check direct and transitive
packages for deprecations, vulnerabilities, and newer direct versions. The live acceptance tests
remain part of the separate recovery plan. Archive this plan again after verification.

The CLI tests use the v3 serial-execution attribute. The desktop and performance test attributes
pass source locations to xUnit v3 and still honor their opt-in settings. The test-scoped editor
configuration keeps `xUnit1051` as a suggestion for adopting cancellation tokens in tests.

## Completion log

- 2026-12-10: SDK, runtimes, project targets, direct package versions, and the active recovery plan
  inventoried. User authorized the upgrade before live recovery acceptance resumes.
- 2026-12-10: Initial .NET 11 restore identified four redundant package references through NU1510.
  The .NET and ASP.NET Core reference packs supply the relevant assemblies. WPF keeps its explicit
  Hosting dependency because that project uses the desktop framework.
- 2026-12-10: Retargeted all 16 projects and updated the test harness executable paths. Isolated
  restore and build succeeded with zero warnings and errors. The standard test run passed 1,013 tests
  and skipped three opt-in desktop tests and one performance test. CLI and service help commands
  succeeded. NuGet reported zero available direct updates and zero known vulnerabilities across
  direct and transitive dependencies.
- 2026-12-10: Updated the build documentation and agent guidance and archived the upgrade plan.
  The endpoint recovery plan retains the pending live acceptance scenario.
- 2026-12-10: The xUnit v3 build succeeded with zero warnings and errors. The test run matched
  all 1,017 baseline cases by method and outcome, with 1,013 passes and four skips. The isolated
  NuGet audit reported zero deprecated package versions, vulnerabilities, or direct updates.
  The normal solution restore also reported zero deprecated package versions.
