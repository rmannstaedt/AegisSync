# Phase 14A — Windows installation set for acceptance testing

- **Status** Implemented and packaged for acceptance. Installed-service lifecycle and two-host acceptance are pending.
- **Created** 2026-12-14. **Updated** 2026-12-22.
- **Owner** Franz Ruben Mannstaedt sets deployment requirements. Codex prepares the implementation and verification.
- **Next stage** Verify install, service lifecycle, and removal on a disposable Windows installation.
  Use the same 1.0 RC1 acceptance kit with all four RC1 guides on both hosts.

## Goal and scope

Deliver one Windows x64 installer built from the same AegisSync source for both acceptance machines.
It should install the desktop app and CLI where needed and provide setup for the Orchestrator,
FIREBIRD endpoint, and AEGIS endpoint as separately manageable Windows services. Run the separate-host
acceptance scenarios using the installed binaries. The rest of Phase 14 covers scheduler behavior,
broader observability, and operational maintenance.

Related project guidance includes the [roadmap](../../../docs/AegisSync-ImplementationPlan.md#phase-14---operational-hardening),
[separate-machine storage setup](../../../docs/PROJECT-GUIDE.md#separate-machine-paths-and-staging),
[shared-workstation control](../../../docs/PROJECT-GUIDE.md#shared-workstation-control),
[system architecture](../../../docs/AegisSync-SystemArchitecture.md),
[recovery design](../../../docs/AegisSync-ResumeRecoveryDesign.md),
[safety requirements](../../../docs/AegisSync-SafetyRequirements.md), and
[service and job standards](../../standards/service-and-job-design.md).

## Starting point and ownership

`AegisSync.Service` composes the Orchestrator and endpoint workers. Both builders previously used
the console lifetime. The endpoint launch projects are Visual Studio helpers that share the
service host sources. The console log fallback could depend on the working directory. Installed
service mode now uses explicit role-local paths and the Windows Service Control Manager lifetime.

The service executable owns Windows host lifetime and role configuration. The installer owns the
delivered binaries and service registration. The Orchestrator remains the owner of job state and
approval. The endpoints retain signed-work authorization, path checks, verification and finalization.
Preserve the console entry point, existing local named pipe, endpoint identities and artifact formats.

## Acceptance build setup

- Use one self-contained Windows x64 package with selectable app and service roles. Inno Setup is
  available on the build workstation. Publish one `AegisSync.Service` executable and configure it
  for the selected roles. Use distinct Windows service names and separate configuration and log paths
  even when the Orchestrator and an endpoint share a machine. Place the desktop app on the
  Orchestrator's machine because the operator pipe is local.
- Place binaries in the installation directory. Keep role configuration in a dedicated location under
  `%ProgramData%`. Operators supply the acceptance pairing key, service accounts, operator group,
  spool and staging paths, and UNC mappings during setup. Use credentials only through Windows service
  registration. Restrict key access to the authorized service account and administrators. Ship role
  templates with placeholders and keep keys, credentials and workstation configuration out of the
  package and logs. Preserve the existing shared-workstation and signed-work checks.
- Register the selected services with manual startup for the first acceptance build. Start after
  account rights, trusted pairing, and paths are configured. Preserve profiles, jobs, baselines, logs,
  and payload data when upgrading or removing installed binaries. Scope the first artifact to internal
  Windows x64 acceptance and include the root `LICENSE`, a build identifier and a SHA-256 hash.

The target machines' configuration remains an operator input at deployment time. Record an explicit
decision if implementation requires a new default principal, a trust-policy change, or a cleanup policy
that removes acceptance data. Treat the two target machines as x64 for the first build and confirm
their architecture before installation.

## Implementation stages

### Stage 1 — Native Windows service hosting

**Type and status** Implemented. Release build and console regression checks passed. Windows Service
Control Manager startup and shutdown verification remain pending.

- Add Service Control Manager integration at the executable host boundary for both roles. Configure
  the name and lifecycle for each installed role and retain the current console behavior. Account for
  the launch helpers that compile the shared host sources. Use explicit working, configuration, and
  log paths under the service identity. Use the existing cancellation and durable recovery paths.
- Verify a Release build and the existing console service smoke tests. Exercise service start and
  stop and failed configuration on a disposable Windows installation. The controller must report
  failures accurately, diagnostics must identify the role without secrets, and the same binaries must
  still prepare a reviewed run from the console. Use the
  [Microsoft Windows Service hosting guidance](https://learn.microsoft.com/en-us/dotnet/core/extensions/windows-service).
- Stop at the verification checkpoint if the host cannot safely start or stop. Roll back by using the
  previous console build for isolated testing and retaining the state used by the new build.

### Stage 2 — Build the acceptance installer

**Type and status** Installer candidate built with Inno Setup. Run the lifecycle checks on a disposable
Windows installation before treating it as verified.

- Add a repeatable Release publish and packaging command, a selectable installer and an elevated
  service configuration and registration workflow. Keep editable config and application data outside
  the binary installation. Verify role-specific configuration before starting a service and handle
  existing registrations explicitly so a repeat install cannot take over an unrelated instance.
- Inspect the resulting package for the app, CLI, shared service binary, role templates and license.
  Include the Installation Guide, User Manual, User Reference and Administrator's Guide for every role.
  Check their shortcuts and compare the PDF hashes with the reviewed source files.
  Record the build identity and package SHA-256. Test installation, repair or reinstall, and removal
  in an isolated Windows environment. Check that failed setup and removal leave acceptance data
  available and never touch configured sync roots. Use Windows service credentials through the OS
  registration API. [Microsoft New-Service reference](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.management/new-service?view=powershell-5.1)
- Verify role selection and the generated setup instructions before calling the kit ready. Roll back by
  stopping and removing its service registrations and reinstalling a matching prior package.

### Stage 3 — Verify the installation and document acceptance

**Type and status** Operator guide written. Live installation and two-host verification remain pending.

- Use `dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false`, the relevant service and WPF tests,
  and the full standard solution test suite. Run `architecture-review`, `code-review`, and
  `documentation-refresh` for the deployment boundary and role-specific operator steps.
- Provide exact build, installation, service configuration, restart, and removal commands. Demonstrate
  the desktop app under an authorized operator account and an approved sync through installed
  services. Check rejection with an incorrect pairing key, recovery after a service restart, and data
  retention after removal. Record whether each test used isolated local or separate-machine storage.
- Continue between stages when the checks pass. Record live installation faults as open against the
  candidate and use the exact user test steps for evidence the build workstation cannot supply.

## Final User Test Instructions

Use the [Windows acceptance installation guide](../../../docs/AegisSync-AcceptanceInstallation.md)
for the installer build, exact registration and removal commands, and startup checks. Live installation
and two-host acceptance are pending.

To guide setup improvements, record the elapsed time from opening Setup to the first
verified copy, manual configuration edits, repeated values and any steps requiring help.
Capture the failing step and how the operator recovered without recording credentials.
Repeat the same walkthrough after simplifying setup.

1. Copy the same kit to both acceptance machines and check its build identifier and SHA-256. Install
   the Orchestrator and desktop app on the control machine, then install each endpoint service on
   its named machine. A host may carry its endpoint and the control components together.
   On both hosts open the four PDF shortcuts under **Start → AegisSync Acceptance**, check the
   illustrated pages offline and [verify the installed hashes](../../../docs/AegisSync-AcceptanceInstallation.md#install-the-components).
2. Configure dedicated acceptance accounts, operator pipe access, test shares, and staging with the
   included setup instructions. Use the same acceptance pairing settings for the intended roles.
   Start both endpoints and the Orchestrator in Windows Services. Open the installed desktop app
   as the operator. Check the Orchestrator connection, endpoint spools, and role logs. Verify that a
   wrong acceptance key blocks work, then restore the agreed configuration.
3. Use disposable storage and follow the [Phases 12 and 13 acceptance scenarios](../completed/2026-12-14-two-way-sync.md#final-user-test-instructions).
   Restart the configured roles using Windows Services during the recovery scenarios. Record the
   package hash, service state, run IDs, reports, and baseline generation.
4. Stop the acceptance services after recording the evidence. Uninstall the test registration and
   binaries through the documented procedure. Verify that Setup removed the four PDF shortcuts
   and installed copies. Confirm the test profiles, jobs, reports, baselines
   and sync data remain available for inspection.

## Completion log

- 2026-12-14. Scoped the installation set ahead of separate-machine acceptance. Confirmed the console
  hosting gap, the local named-pipe boundary, the installed .NET SDK, and Inno Setup availability.
- 2026-12-14. Added the Windows hosting lifetime at the executable host boundary. Reviewed the service
  setup for role/config binding, protected configuration, repeat registration, and data-preserving
  removal. Installed-service verification requires an elevated disposable Windows target with the
  configured service and operator accounts.
- 2026-12-14. The Release build completed with zero warnings and errors. The standard suite passed
  1,219 tests with seven opt-in skips. Both isolated service smoke tests passed when enabled separately.
  The published CLI started, and the published service accepted completed configurations for all three
  roles while rejecting unfilled templates and role overrides without creating work or log directories.
- 2026-12-14. Built the unsigned Inno Setup candidate `20261214T081227Z-2f4bcf7d` under
  `artifacts/acceptance-installer/`. Package SHA-256
  `6870A75487763F83A89237CFA3A8750846B53A254E73373FC21979584603FE4E`.
  Live installation, Windows service restart and removal, and the FIREBIRD/AEGIS SMB runs remain open.
- 2026-12-14. The [14B–D implementation](../completed/2026-12-14-operational-hardening.md)
  supersedes the earlier candidate with `20261214T084419Z-03859bd3`, SHA-256
  `59BD5C77E49CD40C8FD24A20486AA26CD1408BC2F038DB27733EDF994BEAFC4B`.
  The published console stack passed local maintenance and restart checks. Keep this plan active
  for actual installation, service lifecycle and separate-host verification.
- 2026-12-14. Rebuilt the acceptance kit as 0.95 beta, build `20261214T085350Z-7bcc3530`.
  Setup SHA-256 `B0E07F749D432C89B1B657AC665F8CCBBC37DF8E3FBDFF025B4AA07F18E80623`.
  The Release build completed with zero warnings and errors. The standard suite passed 1,240 tests
  with seven opt-in skips. Verified the installer checksum and the versions and hashes of the desktop,
  CLI and service payloads. Windows service lifecycle and two-host acceptance remain pending.
- 2026-12-15. Owner resumed installer work for 0.98 beta. The packaging script stages the three
  reviewed PDFs under stable names, records their edition and SHA-256 values and rejects missing
  PDFs and invalid headers before publishing. Inno Setup installs all three under `docs` with
  shortcuts for every selection. The existing registration and service boundaries are unchanged.
  Checked each missing input and a non-PDF in isolated copies of the build script.
- 2026-12-15. Ran `dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false -p:UseSharedCompilation=false`
  with zero warnings and errors. The first standard suite had one right-to-left mirror failure.
  All six `Mirror_RequiresReviewedRemovalsAndPreservesADestinationFileChangedAfterReview` cases
  passed in isolation. `dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false`
  then passed all 1,334 standard tests with 11 opt-in skips. The first failure remains unexplained.
  With `AEGISSYNC_RUN_UI_TESTS=1`, the Release WPF filter for `JobsViewDefinitionTests`,
  `RunPreparationViewModelSmokeTests` and `AboutWindowTests` passed 8/8. Results are under
  `artifacts/installer-checks/`.
- 2026-12-15. Ran `.\installer\build-installer.ps1`. Pre-commit verification build
  `20261215T224513Z-26262a35` had SHA-256
  `B49427641370C3CC025221A5908253FF5D40D8D4308B9F5C353E529F6E37AE4B`.
  Verified the sidecar, three published executable versions and hashes, the embedded and
  published license copies, and all three role configurations with placeholders and test keys.
  Confirmed the setup payload contains the exact PDFs, license, manifest, templates and
  registration script. An isolated Inno fixture used the kit's component, file and icon rules,
  redirecting installation and shortcuts to temporary folders without system registration.
  Control, FIREBIRD, AEGIS and custom control plus FIREBIRD passed their file and shortcut checks.
  For live acceptance use the subsequent build from the clean commit, identified by its own
  `build-info.json` and SHA-256 sidecar. Actual Windows installation, service lifecycle,
  uninstall and separate-host acceptance still require disposable targets.
