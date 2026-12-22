# AegisSync

**Review what will change on two Windows PCs. Verify what arrives.**

You return from a survey with new readings on your field laptop. While you were
away, the office revised the project brief. Which files need to go where?

AegisSync compares the two folders and shows you a plan. With **Synchronise**, send the readings to
the office and bring the new brief back to the laptop in one approved run.
You can use the same process for project documents, drawings, recordings and
completed data exports.

![The laptop sends the new readings to the office. The office sends the revised brief to the laptop. Both folders end up current.](docs/screenshots/1.0-rc1/diagrams/two-folders.png)

The receiving PC checks the staged file against the source checksum before placing it
at the destination. The report shows which changes succeeded and which need attention.
Keep an independent backup. Approved mirror removals can be permanent.

**1.0 RC1** · Windows x64 · .NET 11 · C# · WPF · Windows services

[Try it with disposable files](docs/AegisSync-InstallationGuide.md) ·
[Engineering case study](#engineering-case-study) ·
[Reproduce a measurement](docs/AegisSync-Performance-Evaluation-Design.md#reproduce-the-rc1-preparation-measurement) ·
[Build](#build) · [Roadmap](docs/AegisSync-ImplementationPlan.md#project-direction)

RC1 supports one fixed pair of roles, FIREBIRD and AEGIS. Your PCs can have other
names. Installed-service and live two-PC acceptance are pending.

## User guides for 1.0 RC1

| What you need | Printable guide | Markdown |
| --- | --- | --- |
| See how a field laptop and an office PC exchange project files | [Product Brochure](output/pdf/AegisSync-1.0-RC1-Product-Brochure.pdf) | [Product Brochure](docs/AegisSync-ProductBrochure.md) |
| Follow the transfer from review to verification and recovery after a lost reply | [Engineering Case Study](output/pdf/AegisSync-1.0-RC1-Engineering-Case-Study.pdf) | [Engineering Case Study](docs/AegisSync-EngineeringCaseStudy.md) |
| Decide if AegisSync fits your work and get your first job running on your computers | [User Manual](output/pdf/AegisSync-1.0-RC1-User-Manual-Getting-Started.pdf) | [User Manual](docs/AegisSync-UserManual.md) |
| Look up a control, Review choice, status, report or recovery setting | [User Reference](output/pdf/AegisSync-1.0-RC1-User-Reference.pdf) | [User Reference](docs/AegisSync-UserReference.md) |
| Install AegisSync on two Windows PCs and prove a copy in both directions | [Installation Guide](output/pdf/AegisSync-1.0-RC1-Installation-Guide.pdf) | [Installation Guide](docs/AegisSync-InstallationGuide.md) |
| Deploy, operate, maintain and troubleshoot the services | [Administrator’s Guide](output/pdf/AegisSync-1.0-RC1-Administrators-Guide.pdf) | [Administrator’s Guide](docs/AegisSync-AdministratorsGuide.md) |

Keep the PDFs together for offline navigation. The RC1 guides use disposable files.
Some screenshots use local console roles to show the app’s controls. Follow the
Installation Guide for the two-PC checks. The installer includes the four operational
guides available when the kit was built. The brochure and case study are separate publications.

## Licensing

AegisSync is source-available under the Community and Professional licenses. Both licenses
also apply to the 0.98 beta distribution and its three guides. [Read both licenses](LICENSE).

- **Community License 1.0** covers personal use, nonprofit operations, education, evaluation
  and development at no charge. Prospective employers can inspect, build and test the software.
  Distributed forks must credit the original author and provide matching source under the same terms.
- **Professional License 1.0** covers paid production use outside the Community permissions.
  The base license includes three endpoints. Additional endpoints can be purchased separately.
  The desktop, CLI and Orchestrator are free. Receiving the software alone grants no Professional rights.

[Phase 16](docs/AegisSync-ImplementationPlan.md#phase-16---arbitrary-endpoints)
plans support for additional endpoints. Commercial licensing software, payment
enforcement and storefront work are suspended. The existing terms still apply.

Original project — [AegisSync](https://github.com/rmannstaedt/AegisSync), designed and developed by
Franz Ruben Mannstaedt. Copyright © 2026 Franz Ruben Mannstaedt.

## Engineering case study

Read [Two folders, one plan](docs/AegisSync-EngineeringCaseStudy.md) or
[open the illustrated case study](output/pdf/AegisSync-1.0-RC1-Engineering-Case-Study.pdf)
for the design decisions, failure reproductions and five paired measurements.

### The file arrived. Did the operation finish?

Suppose the laptop verifies the new brief, moves it into place and stops before
it can tell the office. On restart the staging file is gone. Retrying blindly could
repeat a replacement. Trusting the destination filename could give credit for an
unrelated file. A missing acknowledgement alone cannot tell us which happened.

**Design decision.** Give the receiving endpoint responsibility for proving the
outcome. Before the move it records the intended change, including the verified
file's identity and checksum. After a restart it checks the saved intent against
the approved work and the actual files. If the move already succeeded, the endpoint
can verify the result and report it without moving the file again. If the evidence
disagrees, it preserves the files and reports the uncertainty.

That choice costs a durable write and may require another local read after a crash.
It lets the desktop close while services continue and keeps a network interruption
from deciding whether the operation succeeded.

**How we tested it.** A regression test simulates a lost acknowledgement immediately
after a rename. During recovery the volume lookup fails four times. Once storage
returns, the test requires a successful result, exactly one rename and no failed
attempts charged to the file. A separate test checks that Pause and restart cannot
extend a Mirror source lock past its original deadline.

```powershell
dotnet test tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj -c Release -nodeReuse:false `
    --filter "FullyQualifiedName~RestartedRenameDefersVolumeErrorsWithoutSpendingAttempts|FullyQualifiedName~MirrorSourcePauseDuringDirectoryPinCannotReopenExpiredRoot"
```

These are controlled failure simulations. The [live test plan](.agents/implementation-plans/active/2026-12-14-acceptance-installer.md#final-user-test-instructions)
checks the separate deployment boundary. Follow the [recovery design](docs/AegisSync-ResumeRecoveryDesign.md),
[receiver implementation](src/AegisSync.Application/Services/EndpointFinalization.cs)
and [regression tests](tests/AegisSync.Application.Tests/Services/EndpointWorkServiceTests.cs).

**Engineering ownership.** Franz Ruben Mannstaedt defined the workflow and recovery
policy, including when a job may resume and when the operator must review it again.
Development used AI assistance for investigation, implementation, testing and
documentation. The [decision record](.agents/context/decisions.md#adr-030---keep-one-active-job-and-limit-automatic-recovery)
and [regression history](.agents/context/progress.md#endpoint-regression-checks)
show how those decisions were tested and revised.

## Core idea

AegisSync uses a staged workflow:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

The central safety rule is:

> Copy completion alone is not proof of success.

By default, AegisSync verifies copied or modified files with checksums. For networked folder pairs,
endpoint services calculate checksums locally where possible so large destination files do not need
to be read back across the network only for verification.

In a managed run, you choose the folder pairs and approve the actions. AegisSync schedules
independent work across available disks, so a later pair can finish first. See
[Choosing what to process](docs/PROJECT-GUIDE.md#choosing-what-to-process).

Choose **Mirror left to right** or **Mirror right to left** for a one-way pair. Review lists
files found only on the receiving side as proposed removals. Skip a removal to keep the item in
place or choose the opposite arrow to copy it back. **Run** in Review approves all included
actions. Approved removals can be permanent
when the receiving endpoint cannot recycle a file. See [Mirroring a folder pair](docs/PROJECT-GUIDE.md#mirroring-a-folder-pair).

**Upgrading from an earlier beta?** Check every pair before saving. The desktop editor activates
all listed pairs. A one-way job that previously only reported extra files can now propose removals.

## Runtime topology

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

- **AegisSync UI** manages profiles, folder pairs, compare runs, plan review, job approval,
  progress, setup cleanup, and reports. It controls and observes; it does not perform long-running
  file transfers.
- **AegisSync Orchestrator** owns durable approved jobs, sync policy, safety gates, run-level
  preparation coordination, endpoint manifest import, job-level resume/recovery, endpoint
  coordination, progress aggregation, reports, logs, and status.
- **Endpoint services** own local file stats, enumeration, hashing, endpoint-local source proof,
  destination verification/finalization, optional restricted-path enforcement, failed payload
  handling, and endpoint-work result artifacts for their assigned roots.

Endpoint communication is file-based. The orchestrator writes signed endpoint-work requests into
endpoint-id-specific roots. Each endpoint claims local work, writes progress, and publishes a
terminal completed or failed result artifact.

## Key safety principles

- Sync plans are generated and reviewed before execution.
- A one-way pair supplies the default direction. An explicit Review choice can change the
  direction for selected items. Each approved action identifies the side it will change.
- Destructive operations require explicit planned actions and approval before execution.
- Suspicious mass changes must be blocked or escalated before AegisSync propagates them to another
  machine or backup set.
- Fast compares each relative path by size and modification time only. Different timestamps
  keep a file in Review, even if an earlier transfer recorded identical checksums.
- Default verification is checksum verification of modified and new files.
- Run with deep verify compares SHA-256 for matching paths of equal size in either direction.
- Endpoint work requires a signed trusted-orchestrator request and terminal endpoint-work result
  evidence.
- Receiver-side finalization requires successful destination-local checksum verification.
- Destination-space safety is proved before execution for copy actions; execution is blocked when
  required source sizes, destination free space, or the current approved order cannot be proved safe.
- Safety-affecting artifact values fail closed: invalid plan approvals or profile enum values are
  rejected rather than silently defaulted.
- Jobs are resumable at job level.
- Interrupted individual file transfers may be redone from the beginning.
- Jobs have explicit terminal outcomes, including `Failed` for automatic safety failures or action
  failures.
- Two-way sync uses verified baseline generations. Review requires a decision for every unresolved
  conflict before the combined run can start.

## Current solution structure

```text
AegisSync.slnx

src/
  AegisSync.Domain/
  AegisSync.Application/
  AegisSync.Infrastructure/
  AegisSync.Cli/
  AegisSync.Service/             (console-runnable orchestrator/endpoint host)
  AegisSync.Service.Endpoint/    (Visual Studio FIREBIRD endpoint launch helper)
  AegisSync.Service.Endpoint.Aegis/
                                  (Visual Studio AEGIS endpoint launch helper)
  AegisSync.Presentation/        (ViewModels, no WPF dependency)
  AegisSync.Presentation.Wpf/    (WPF executable and composition root)

tests/
  AegisSync.Architecture.Tests/
  AegisSync.Domain.Tests/
  AegisSync.Application.Tests/
  AegisSync.Infrastructure.Tests/
  AegisSync.Cli.Tests/
  AegisSync.Presentation.Tests/
  AegisSync.Presentation.Wpf.Tests/
  AegisSync.Service.Tests/

docs/
  PROJECT-GUIDE.md
  AegisSync-Design.md
  AegisSync-Requirements.md
  AegisSync-ImplementationPlan.md
  AegisSync-SystemArchitecture.md
  AegisSync-ResumeRecoveryDesign.md
  AegisSync-CliReference.md
  AegisSync-Performance-Evaluation-Design.md
  AegisSync-NumberedRules-Index.md
  AegisSync-BusinessRules.md
  AegisSync-SafetyRequirements.md
  AegisSync-QualityRequirements.md
  AegisSync-UIBehaviour.md
  AegisSync-UIConcept.md

.agents/
  archive/
  context/
  implementation-plans/
  prompts/
  skills/
    <skill>/SKILL.md
    <skill>/references/
  standards/
```

Codex discovers the repository's skills under `.agents/skills/`. Edit the skill's `SKILL.md`
or its companion references there. AegisSync-specific skill guidance lives with the relevant skill
in `references/project-guidance.md`.

The exact project layout may evolve, but the dependency direction should remain stable.

## Project responsibilities

### `AegisSync.Domain`

Pure domain model: profiles, folder pairs, endpoints, manifests, sync plans, sync actions,
job/action state, enums, and value objects. Domain must not depend on WPF, file-system APIs, JSON
persistence, Windows services, SMB, or infrastructure details.

### `AegisSync.Application`

Use cases and policy: preflight, compare, plan generation, plan review rules, execution
coordination, endpoint-work coordination, verification coordination, report model creation, and
service interfaces. Application owns sync-policy decisions.

### `AegisSync.Infrastructure`

Concrete implementation details: file-system scanning, streaming copy, hashing, JSON/JSONL
persistence, job folders, endpoint-work artifact stores, report writing, operating-system
abstractions, and endpoint work transport. Infrastructure implements Application abstractions and
must not own sync policy.

### `AegisSync.Service`

Windows service host for orchestrator and endpoint roles. During development it is also runnable as
a console process. See the [Windows acceptance installation guide](docs/AegisSync-AcceptanceInstallation.md)
for the installer build and the two-machine service setup. The [operator guide](docs/AegisSync-Operations.md)
explains how to check activity, verify a restart and preview cleanup from the control machine.

### `AegisSync.Service.Endpoint` and `AegisSync.Service.Endpoint.Aegis`

Visual Studio launch helpers for endpoint service roles. `AegisSync.slnLaunch` starts
`AegisSync.Service.Endpoint` with the `AegisSync.Endpoint.LocalPair` profile so one endpoint console
hosts both local endpoint services: `firebird` drains `C:\Tmp\AegisSync\FirebirdEndpointJobs`, and
`aegis` drains `C:\Tmp\AegisSync\AegisEndpointJobs`. `AegisSync.Service.Endpoint.Aegis` remains a
manual convenience helper for launching only the AEGIS endpoint when needed. Both helpers link the
shared service-host sources and are not separate production endpoint architecture.

### `AegisSync.Cli`

Command-line tool for development, diagnostics, automation, local engine workflows, submit/status
helpers, and pairing-key generation.

### `AegisSync.Presentation`

WPF/MVVM presentation layer: view models, commands, profile editing, folder-pair editing, plan
review, progress/status, setup cleanup, and report-opening state. This project targets `net11.0`
and is independent of WPF.

### `AegisSync.Presentation.Wpf`

WPF executable and composition root. It wires dependencies and owns WPF application startup. Targets
`net11.0-windows`.

## Build

Build with the .NET 11 SDK. To run framework-dependent binaries, use the .NET 11 Desktop Runtime
for WPF and the ASP.NET Core Runtime for the service hosts.

Build the solution:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
```

The solution's tests use xUnit v3 with the Visual Studio test adapter.
Production builds run architectural checks. See [automated engineering checks](docs/PROJECT-GUIDE.md#automated-engineering-checks)
for Codex verification, optional staged checks and CI. Ordinary Git and Visual Studio commits
run no AegisSync checks.

```powershell
dotnet test AegisSync.slnx -nodeReuse:false
```

When working on CLI behavior, you can run its test project on its own:

```powershell
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
```

WPF UI automation tests live in `tests\AegisSync.Presentation.Wpf.Tests`. They launch the real WPF
executable plus orchestrator/endpoint service-host processes, so they are opt-in and skipped by the
normal solution test run unless explicitly enabled:

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = "1"
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```

If an app or service locks output files during development, stop the process or build to a temporary
output directory:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

## Use the current solution

The current runnable surface is the CLI, the console-runnable service host, and the WPF control
surface. The WPF app observes the Orchestrator through the Windows local control pipe, drives durable
scan/preflight/plan wizard tasks, supports named-job editing and combined multi-pair plan review,
starts approved runs through the orchestrator, and shows job status, events, reports, and
pause/resume/cancel controls. Live execution progress and cautious ETA are produced by
Application/orchestrator code and displayed by the UI; WPF does not own transfer, hashing,
verification, or ETA policy.

For a local development run, generate manifests, a plan, execute it locally, and inspect the report:

```powershell
aegissync scan "C:\Source" --hash --out "C:\Tmp\left.manifest.jsonl"
aegissync scan "D:\Dest"   --hash --out "C:\Tmp\right.manifest.jsonl"
aegissync plan --left "C:\Tmp\left.manifest.jsonl" `
               --right "C:\Tmp\right.manifest.jsonl" `
               --mode oneway-lr `
               --compare checksum `
               --out "C:\Tmp\plan.json"
aegissync execute --plan "C:\Tmp\plan.json"
aegissync report --job <runId>
aegissync verify --profile "C:\Tmp\profile.json" --mode deep-all --out "C:\Tmp\AegisVerify"
```

For the current service-host topology, run endpoint and orchestrator hosts in separate consoles, then
submit a plan:

```powershell
AegisSync.Service --role endpoint --console --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-id firebird --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
AegisSync.Service --role endpoint --console --jobs "D:\AegisDemo\AegisEndpointJobs" --endpoint-id aegis --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
AegisSync.Service --role orchestrator --console --submit-folder "C:\Tmp\AegisDemo\Submit" --endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-job-root aegis="D:\AegisDemo\AegisEndpointJobs" --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs" --profiles-folder "C:\Tmp\AegisDemo\Profiles" --http-port 9444 --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
aegissync submit --plan "C:\Tmp\plan.json" --submit-folder "C:\Tmp\AegisDemo\Submit"
aegissync status --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs"
AegisSync.Presentation.Wpf --orchestrator-url "http://127.0.0.1:9444"
```

See the [User Manual](docs/AegisSync-UserManual.md) to plan your setup and get your first job running,
the [User Reference](docs/AegisSync-UserReference.md) for controls and results, the
[Project Guide](docs/PROJECT-GUIDE.md) for development setups and the
[CLI Reference](docs/AegisSync-CliReference.md) for commands.

## Current progress

Implemented for the current product surface:

- core scan/compare/plan/execute/report engine;
- checksum and deep verification;
- fail-closed plan/profile parsing;
- terminal `Failed` job status;
- source-checksum proof before staged execution;
- case-only name-conflict report actions;
- durable failed-submission artifacts;
- streaming directory enumeration;
- explicit previewed `Clear setup`;
- hard destination-space proof before CLI/orchestrator execution;
- CLI job-status persistence;
- WPF control surface with combined multi-pair review and final `Run`;
- orchestrator service role;
- FIREBIRD and AEGIS endpoint service roles;
- endpoint-work preparation and execution contracts;
- signed trusted-orchestrator endpoint-work requests;
- endpoint-local verification/finalization and failed payload evidence;
- endpoint-id-rooted service execution when both `firebird` and `aegis` roots are configured;
- endpoint-owned per-volume preparation scheduling;
- folder-pair/root-granular preparation pipelining;
- split metadata-scan and content-hash preparation progress.

The **Synchronise** mode compares both sides against their last verified baseline. Review can show
copies in both directions, conflicting edits, and proposed deletions or folder changes in the same
run. Use matching Orchestrator and endpoint builds. [Two-way workflow](docs/PROJECT-GUIDE.md#synchronising-a-folder-pair)

Active implementation plans, when present, live under `.agents/implementation-plans/active/`.
See `.agents/context/progress.md` for the up-to-date breakdown and current limitations.

## Documentation

- `AGENTS.md` - required entry point for coding agents.
- `docs/PROJECT-GUIDE.md` - human-facing architecture and workflow guide.
- `docs/AegisSync-Design.md` - product and design model.
- `docs/AegisSync-Requirements.md` - functional, safety, GUI, CLI, data, and non-functional requirements.
- `docs/AegisSync-ImplementationPlan.md` - staged implementation plan.
- `docs/AegisSync-SystemArchitecture.md` - runtime topology, service roles, transfer lifecycle, and resumability.
- `docs/AegisSync-ResumeRecoveryDesign.md` - durable resume/recovery model and no-time-based stale classification rules.
- `docs/AegisSync-CliReference.md` - user-facing reference for the current `aegissync` CLI commands.
- `docs/AegisSync-Performance-Evaluation-Design.md` - live execution progress, throughput, ETA, and future performance history design.
- `docs/AegisSync-NumberedRules-Index.md` - index of numbered rule catalogs.
- `docs/AegisSync-BusinessRules.md` - stable product and workflow rules.
- `docs/AegisSync-SafetyRequirements.md` - file, endpoint, verification, staging, and operational safety requirements.
- `docs/AegisSync-QualityRequirements.md` - reliability, auditability, scalability, performance, maintainability, testability,
  and operational quality requirements.
- `docs/AegisSync-UIBehaviour.md` - stable UI behaviour independent of exact screen layout.
- `docs/AegisSync-UIConcept.md` - current WPF product-shape and plan-review concept.

## Development philosophy

AegisSync should be calm, explicit, and auditable.

Prefer small classes with clear responsibilities, streaming file operations, inspectable
JSON/JSONL/Markdown/HTML artifacts, conservative safety defaults, explicit state transitions,
durable logs and reports, and simple service boundaries.

Avoid hidden sync decisions, broad remote execution, loading large files into memory, UI-owned
backend work, silent destructive operations, and abstractions that add
ceremony without clarifying ownership.
