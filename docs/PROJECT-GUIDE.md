# AegisSync Project Guide

## Purpose

AegisSync is a Windows-based .NET 10 verified file synchronization system. It uses Clean/Layered Architecture, SOLID design principles,
MVVM for WPF, and service-based backend execution.

AegisSync is not merely a file copy utility. It creates visible, reviewable, resumable, and verifiable synchronization jobs.
The central workflow is:

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

Keep the design simple, explicit, and resistant to drift. Classes should have clear responsibilities, dependencies should point inward,
long-running operations should live in services rather than the UI, and file-system mechanics should not become domain logic.

## Documentation map

- `README.md`: short repository overview, structure, setup, and build/test commands.
- `AGENTS.md`: concise entry point for coding agents.
- `docs/PROJECT-GUIDE.md`: human-facing architecture and workflow guide.
- `docs/AegisSync-Design.md`: product and design model.
- `docs/AegisSync-Requirements.md`: functional, GUI, CLI, service, data, safety, and non-functional requirements.
- `docs/AegisSync-ImplementationPlan.md`: staged implementation plan.
- `docs/AegisSync-SystemArchitecture.md`: runtime topology, services, communication paths, transfer lifecycle, and resumability.
- `docs/AegisSync-ResumeRecoveryDesign.md`: focused durable resume/recovery model and no-time-based stale classification rules.
- `docs/AegisSync-CliReference.md`: user-facing reference for the current `aegissync` CLI commands, artifacts, and file formats.
- `docs/AegisSync-Performance-Evaluation-Design.md`: live execution progress, throughput, ETA, and later historical performance design.
- `docs/AegisSync-NumberedRules-Index.md`: index of numbered rule catalogs.
- `docs/AegisSync-BusinessRules.md`: stable product and workflow rules.
- `docs/AegisSync-SafetyRequirements.md`: safety requirements.
- `docs/AegisSync-QualityRequirements.md`: quality requirements.
- `docs/AegisSync-UIBehaviour.md`: stable UI behaviour rules.
- `docs/AegisSync-UIConcept.md`: current WPF product-shape and plan-review concept.
- `.ai/context/*`: current architecture, decisions, progress, and handoff context for AI-assisted work.
- `.ai/implementation-plans/*`: short, task-specific implementation plans with milestones, acceptance criteria, and handoff context.
  The longer durable roadmap remains `docs/AegisSync-ImplementationPlan.md`; the `.ai/implementation-plans/active/`
  files are immediate runner plans for near-term work.
- `.ai/skills/*`: task-specific workflows for documentation, review, refactoring, architecture review, and handoff generation.
- `.ai/standards/*`: project standards for architecture, coding, services, persistence, safety, and UI mechanics.

## Runtime topology

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - orchestrator role
  AegisSync Service - endpoint role for FIREBIRD-local roots

AEGIS
  AegisSync Service - endpoint role
```

- **UI**: control surface for named jobs, folder pairs, compare runs, plan review, job approval, progress, and reports.
- **Orchestrator service**: durable approved jobs, sync policy, safety gates, run-level preparation coordination, endpoint manifest import, progress aggregation, resume/recovery, reports, logs, and status.
- **Endpoint services**: local file stats, enumeration, hashing, endpoint-local verification/finalization, trusted-pair authorization, optional restricted-path policy, failed payload handling, and endpoint results.

The UI controls and observes jobs. It must not perform long-running transfer, hashing, verification, endpoint finalization, durable job execution, or resume logic.
The service host still accepts `master` terminology as a compatibility alias; new design and implementation work should use Orchestrator terminology.

## Current user-facing capabilities

The current implemented solution is a Phase 9.1 command-line, console-service, and WPF
control-surface system with the Orchestrator + two Endpoint topology refactor in place. Job-level
resume is wired for service-host execution, with endpoint-symmetric dispatch proof for the primary
path and compatibility ready-marker recovery preserved for the older staged path.

You can currently:

- Scan folders into progressive JSON Lines manifests, optionally with SHA-256 hashes.
- Inspect a single file's metadata and SHA-256 hash.
- Compare two manifests by fast metadata or checksum.
- Generate immutable, reviewable sync plans.
- Create, show, validate, and preflight JSON sync profiles.
- Execute a plan locally from the CLI.
- Execute a plan through the staged orchestrator/endpoint protocol from the CLI.
- Run an endpoint marker-drain loop from the CLI.
- Run separate console service-host processes for the orchestrator and endpoint roles. When both
  `firebird` and `aegis` endpoint job roots are configured, the orchestrator service uses the
  endpoint-symmetric file-based endpoint-work path as primary execution; with only the singular
  `--endpoint-jobs` root, it uses compatibility ready-marker staged execution.
- Submit an approved plan to the orchestrator host through an inspectable file-based submit folder.
- Reuse plan artifacts safely: new CLI, HTTP, and grouped submissions mint fresh execution run IDs;
  existing run IDs are reserved for job recovery and resume paths.
- Use the WPF Run flow to drive scan, preflight, plan creation, combined plan review, and approved execution through the orchestrator HTTP channel for a selected named job.
- Run wizard scan/plan/preflight work as orchestrator-owned durable tasks with persisted status/progress records, an in-wizard activity log, and task cancellation.
- Prepare run-level manifests through endpoint preparation contracts. The current implementation validates endpoint-returned folder-pair IDs, root paths, file counts, and byte counts before importing endpoint manifests; missing allowed right-side roots can produce explicit empty manifests. The fully remote file-based endpoint-preparation transport remains a later integration step.
- Treat wizard tasks as temporary job-definition preparation records: unfinished definitions are cleared when WPF starts, task IDs are constrained to safe filesystem path segments, running task work is cancelled/drained with orchestrator shutdown, unreferenced scratch manifests/plans are garbage-collected during wizard-task cleanup while submit-referenced plans are retained, saved jobs always prepare a fresh reviewed run, and submitted jobs can expose retained preparation task details from the Jobs details pane.
- Create a WPF job with a required human-readable name; that name becomes the saved reusable job definition. Saved definitions can start a Run flow, prepare all enabled folder pairs, review one combined folder-structured action list, switch between Grouped by Folder and Folder tree review modes, filter the per-file action list by path/action/reason/approval, detach the review into a large resizable window, inspect selected folder/file decision details, use keyboard navigation to move and expand/collapse folder rows, view action statistics and run-summary text, and persist per-file `Process` / `Ignore` choices into the correct plan artifact before execution.
- Pick an existing parent folder for a new right-side destination folder instead of manually creating the destination folder before planning.
- Block preflight and execution when destination-space safety for approved copy actions cannot be
  proved. The Application-owned proof models destination-volume staging peaks, the configured
  post-step free-space buffer (1 MB by default), ignored/non-copy actions, shrinking overwrites,
  and nearest-existing-parent probing when the destination folder does not yet exist. If a plan can
  be safe only by changing execution order, AegisSync blocks instead of running until reordered
  execution is implemented. Grouped multi-folder-pair submissions are proved as one aggregate
  action set per destination volume so separate child plans cannot each appear safe while the
  combined run would overfill the same drive.
- For checksum one-way preparation, allow an early metadata-only capacity gate before expensive
  hash compare only when the destination scan proves there are no destination files that could
  release space through overwrite or future delete actions. If destination files exist, continue to
  full compare/plan generation before deciding whether destination space is sufficient.
- Start reviewed multi-pair work with one user-facing `Run` command. Internally, the orchestrator still writes grouped parent job artifacts with child run IDs and per-folder-pair status streams on the Jobs page.
- Treat the wizard's final `Run` command from the reviewed plan surface as the operator escalation
  for suspicious-batch findings, while leaving direct/manual submissions blocked unless they have an
  explicit safety approval.
- Use the WPF Jobs page as the named-job hub: saved definitions are listed with kind, folder-pair count,
  latest run, current/latest status, total runs, selected-definition folder pairs, and selected-run history.
- Select a saved named job in the WPF Jobs page and choose `Run` to begin the prepare/plan-review/submission flow for a fresh execution run.
- Choose `Add job` to create an empty named job, or `Copy` to clone the selected named job into the editor for copy-and-edit workflows.
- Edit saved named job definitions from the WPF Jobs page. Use `Delete` to remove the selected saved job definition after confirmation. Profile JSON remains the storage/CLI artifact, not the primary WPF creation flow.
- Observe jobs, live progress counts, current and last-minute copy/verify throughput, cautious ETA,
  latest activity, per-action events, JSON report summaries, pause/resume/cancel request state, and
  job details that stay tied to the current selection in the WPF Jobs page. Run details can be
  detached into a separate window pinned to the selected run snapshot; selecting another run changes
  the embedded details pane, not already detached windows. The Jobs page and detached details
  windows expose `Run details` for live/retained execution details and `Review plan` for the
  retained submitted plan. Technical artifact actions are grouped behind a secondary `More` menu:
  open artifact folder(s), open report/report folder, and retained preparation tasks.
- Use the focused WPF run shell without accidentally exiting the app: closing the main window from
  Stage 1/Prepare, Stage 2/Plan review, Stage 3/Run details, or a retained submitted-run view
  returns to the Jobs page. Closing from the Jobs page still closes the application.
- Inspect durable job status from the orchestrator job folder.
- Generate and print Markdown/JSON reports.
- Run a deep verification audit from CLI or the WPF Jobs page; it hashes all files in enabled
  saved-definition folder pairs, appears in job-context task/run details, and writes Markdown/JSON
  audit reports.
- Rely on fail-closed artifact parsing for safety-sensitive values: invalid plan action approvals
  and invalid profile enum strings are rejected instead of silently defaulted.
- Inspect durable failures for file-based submissions. Safe/readable pre-execution failures create
  normal failed job artifacts; unsafe or unreadable claims move to `failed-submissions/` with a
  `failure.json` record.
- Use WPF `Clear setup` to preview and clear selected AegisSync setup-data areas, including submit
  queue records, job/run history, scratch preparation artifacts, endpoint job/result artifacts,
  saved profiles/job definitions, and deep-verification reports. The preview lists exact files and
  folders, explains application effects, blocks unsafe active wizard-task cleanup, does not remove
  source/destination folders, and refreshes after a successful clear. AegisSync-created setup roots
  can prove ownership with `.aegissync-owned-root.json`; only a valid matching marker allows an
  empty root folder itself to be removed. If unrecognized entries keep a marked root in place, the
  marker is preserved so future cleanup can still prove ownership.
- Use WPF `Configuration` from the gear menu to view and update orchestrator runtime safety
  policy: suspicious overwrite/new-extension/same-size overwrite thresholds, large-overwrite byte
  threshold, and the destination free-space buffer. The UI writes these settings through the orchestrator
  HTTP control channel so the same values drive WPF plan-review warnings and orchestrator submission
  blocking. For suspicious-plan guard fields, `0` intentionally disables that specific guard or
  threshold; the destination-space buffer uses `0` to mean no extra buffer while space proof still
  runs.

Still not implemented:

- Advanced plan-review UI polish: click-to-drill folder summary rows, column customization, pinned
  or richer hover cards, and later action categories as Phases 10-13 introduce quarantine,
  right-to-left, and two-way choices.
- Remaining Phase 9.2 execution-order polish: the hard destination-space proof and execution block
  are implemented for current copy plans, but the executor still preserves reviewed action order.
  Plans that are safe only if actions are reordered are blocked until an approved/reviewable
  reordered execution schedule exists.
- Phase 9.3 bounded concurrent staged execution: current execution is still sequential and
  waits for endpoint verification/finalization before starting the next copy.
- Retry control channel.
- Windows service installation and production ACL/service-account hardening.
- Two-way sync, right-to-left execution, and quarantine/rename-incoming workflows.

## Projects

Suggested projects:

- `AegisSync.Domain`: domain entities, value objects, enums, and state models only.
- `AegisSync.Application`: use-case services, orchestration, abstractions, validation, plan generation, workflow coordination, and application DTOs.
- `AegisSync.Infrastructure`: file-system scanning/copying, hashing, JSON/JSONL persistence, report writing, service/job-folder implementations, OS abstractions, and external implementation details.
- `AegisSync.Service`: Windows service host for orchestrator and endpoint roles; also runnable as a console host during development. `master` remains a compatibility alias for `orchestrator`.
- `AegisSync.Service.Endpoint`: Visual Studio launch helper used by `AegisSync.slnLaunch` to start endpoint service processes with FIREBIRD/AEGIS arguments while `AegisSync.Service` starts the orchestrator role. It links the shared service-host sources and is not a separate production endpoint architecture.
- `AegisSync.Cli`: command-line access for development, diagnostics, automation, and isolated engine workflows.
- `AegisSync.Presentation`: WPF view models, commands, UI state, job-definition editing, plan review, progress display, and UI abstractions. Targets `net10.0` with no WPF dependency. Plan-review projection helpers may live under `ViewModels/PlanReview/`; they organize filters, rows, display text, and warning projection from Application facts, but they do not own sync or safety policy.
- `AegisSync.Presentation.Wpf`: WPF executable and composition root. Targets `net10.0-windows`.
- `AegisSync.Domain.Tests`, `AegisSync.Application.Tests`, `AegisSync.Infrastructure.Tests`: xUnit test projects, one per implemented production layer. Additional service- and presentation-layer test projects are added as those layers come online.

The exact project names may change, but the layer boundaries and ownership rules should remain stable.

## Dependency direction

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

Application defines abstractions. Infrastructure implements them. Composition roots wire concrete implementations.
Presentation view models should depend on Application services and abstractions, not directly on concrete Infrastructure implementations.

## Core concepts

- **Named Job / Job Definition**: user-facing reusable synchronization definition with a required human-readable name, one or more folder pairs, and zero or more execution runs.
- **Sync Profile**: JSON storage/CLI artifact containing one or more folder pairs and related settings; in WPF this backs named job definitions rather than appearing as a separate primary creation workflow.
- **Folder Pair**: 1-to-1 mapping between a left-side root and a right-side root. The internal model uses `Left` and `Right`; UI labels may show source/destination for one-way workflows.
- **Endpoint**: machine or local execution context responsible for accessing and optionally hashing one side of a folder pair.
- **Manifest**: durable file-state record, preferably written progressively as JSON Lines.
- **Sync Plan**: first-class artifact containing proposed file actions; it must be reviewed before execution.
- **Job**: durable execution instance based on an approved plan; jobs may span hours or days and must be resumable at job level.
- **Action**: per-file operation in a plan/job. Individual file transfers do not need partial resume initially.
- **Ready Marker**: small JSON file written after a staged payload has been fully transferred and closed.
- **Report**: human-readable and machine-readable record of what was compared, planned, executed, verified, skipped, failed, and mismatched.
- **Suspicious batch**: a plan whose delete, overwrite, extension-change, timestamp-change, or changed-byte pattern is unusual enough that AegisSync should stop or escalate before execution.

## Synchronization modes

The model should support:

- Verify only.
- Copy left to right.
- Mirror left to right.
- One-way right to left counterparts.
- Two-way.

Initial implementation should focus on verify-only and copy left-to-right.
Copy left-to-right updates/adds source-side content on the destination but does not manage
destination-only files. Mirror left-to-right is the later mode that makes the destination match the
source by planning destination-only cleanup actions.
Two-way sync is a later feature and requires stored baseline state from a previous successful sync or initialization run.

## Compare and verification modes

Compare modes:

- Fast compare: relative path + file size + modified timestamp.
- Checksum compare: relative path + file size + content checksum.

There is no filesize-only compare mode.

Verification modes:

- Verify modified/new files only; this is the default.
- Deep verify all files.
- No verification, optional and non-default.

Copy completion alone is not proof of success.

## Transfer and staging rules

- The orchestrator performs approved transfer coordination and uses endpoint-symmetric execution for
  service submissions when both FIREBIRD and AEGIS endpoint job roots are configured. The ready-marker
  staged executor remains available as a compatibility path.
- The orchestrator evaluates plans for suspicious mass-change patterns before execution,
  including scheduled jobs. Reviewed WPF wizard submissions may include an explicit safety approval
  so legitimate first-sync or repair batches can proceed after the user has inspected the plan; direct
  submissions without that approval remain blocked with concrete findings.
- The orchestrator and CLI `execute` also prove destination-space safety before creating
  runnable work for copy actions. Unknown source sizes, unreadable destination free space,
  insufficient projected free space, or a safe schedule that would require currently unsupported
  action reordering block execution.
- Payloads should be staged on the same destination volume as the final destination file.
- FIREBIRD should not require direct write access to final AEGIS backup folders when receiver-side finalization is available.
- Staged payloads use AegisSync-specific names and suffixes, not final user filenames.
- Do not rely on `.part` as the only state indicator; compatibility staged payloads use `.aegissync-part`
  names plus JSON ready markers, while endpoint-symmetric work uses signed endpoint-work artifacts.
- Endpoint services process compatibility ready markers only after payload copy has completed and the marker has been atomically written/renamed into place.
  Endpoint-work requests require signed authorization before endpoint-local I/O.
- Receiver-side finalization occurs only after destination-local hash verification succeeds.
- Same-volume moves/renames are cheap but can still fail; record finalization failures explicitly.
- Deletes and overwrites are valid when the selected sync/copy policy planned them, but they must be
  visible, counted, accepted, and reported.

## Job-level resumability

Services must persist enough state to resume safely:

- Jobs are resumable.
- Interrupted individual file transfers may be redone from the beginning.
- Completed and verified actions should not be repeated unnecessarily.
- Copied but unverified staged payloads must be verified or abandoned according to clear rules.
- A compatibility staged payload without a ready marker is not trusted; endpoint-symmetric work requires signed endpoint-work request/result evidence.
- Completed/failed endpoint result files must survive service restarts.

## Coding conventions

- Target .NET 10 unless a project-specific reason says otherwise.
- Use `net10.0` for non-Windows libraries and console projects where possible.
- Use `net10.0-windows` for WPF and Windows-specific projects where required.
- Keep nullable enabled.
- Keep Domain persistence-agnostic and free of OS, filesystem, service, JSON, or WPF dependencies.
- Keep Application independent from concrete Infrastructure and Presentation.
- Put Application-owned abstractions around filesystem, hashing, time, logging, endpoint jobs, and reporting when use cases need them.
- Put concrete filesystem, hashing, JSON/JSONL, report, and service-hosting implementations in Infrastructure or host projects.
- Prefer small, bounded classes with one clear reason to change.
- Prefer composition over inheritance.
- Add abstractions only when they clarify ownership, isolate dependencies, or remove real duplication.
- Use streaming APIs for file hashing/copying; never load large files into memory.
- Use cancellation tokens in long-running scan, copy, hash, verification, finalization, and service operations.
- Keep comments selective and useful.

## Design drift checks

Before accepting a change, check:

- Does each changed class still have one clear reason to change?
- Did any dependency start pointing outward across the intended boundary?
- Did WPF code-behind gain transfer, hashing, verification, persistence, or sync-decision logic?
- Did the UI or Presentation layer gain long-running execution responsibility?
- Did Domain gain file-system, JSON, service, WPF, OS, SMB, or transport concerns?
- Did Application gain concrete filesystem/UI/Windows-service implementation details?
- Did Infrastructure start making business/sync-policy decisions?
- Did the endpoint service gain arbitrary command execution capability?
- Did a new abstraction simplify the code, or only make it more indirect?

## Build commands

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
```

WPF UI automation tests live in `tests/AegisSync.Presentation.Wpf.Tests`. They launch the
real WPF executable plus orchestrator/endpoint service-host processes, so they are opt-in and skipped
by the normal solution test run unless explicitly enabled:

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = "1"
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```

If the final project layout differs, adjust commands accordingly.

## Testing strategy

Automated tests should focus first on non-UI logic:

- Path normalization.
- Folder pair validation.
- Manifest writing/reading.
- Fast compare and checksum compare.
- Plan generation and safe plan editing.
- Source-changed-during-read detection.
- Streaming hash calculation.
- Staged copy naming.
- Ready marker handling.
- Endpoint trust authorization and optional restricted-path enforcement.
- Receiver-side verification/finalization.
- Failed payload handling.
- Job state persistence and resume.
- Report summary generation.
- Two-way baseline conflict detection when implemented.

Use temporary-directory integration tests for filesystem behavior. Keep large-file tests optional and outside the default fast test suite.

## How to use the solution today

The commands below assume a Debug build and PowerShell. Replace paths with your real source, destination, job, and submit folders.

Build first:

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
```

If another AegisSync process has the normal output DLLs locked, build to a temporary output directory:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

Use `aegissync.exe` from `src\AegisSync.Cli\bin\Debug\net10.0\`, or run the DLL:

```powershell
dotnet .\src\AegisSync.Cli\bin\Debug\net10.0\aegissync.dll --help
```

Use `AegisSync.Service.exe` from `src\AegisSync.Service\bin\Debug\net10.0\`, or run the DLL:

```powershell
dotnet .\src\AegisSync.Service\bin\Debug\net10.0\AegisSync.Service.dll --help
```

### Local CLI workflow

Use this when you want a simple one-machine development run without service hosts.

```powershell
$root = "C:\Tmp\AegisDemo"
$left = "$root\Left"
$right = "$root\Right"

New-Item -ItemType Directory -Path $left, $right -Force | Out-Null

aegissync scan $left  --hash --out "$root\left.manifest.jsonl"
aegissync scan $right --hash --out "$root\right.manifest.jsonl"

aegissync compare --left "$root\left.manifest.jsonl" `
                  --right "$root\right.manifest.jsonl" `
                  --mode checksum `
                  --out "$root\diff.json"

aegissync plan --left "$root\left.manifest.jsonl" `
               --right "$root\right.manifest.jsonl" `
               --mode oneway-lr `
               --compare checksum `
               --out "$root\plan.json"

aegissync execute --plan "$root\plan.json"
aegissync report --job <runId>
```

This path writes the standard job artifacts under `%ProgramData%\AegisSync\Jobs\<runId>\`.

### Staged CLI workflow

Use this when you want to exercise endpoint-local verification and finalization, but still run everything from CLI commands.

Window A, endpoint loop:

```powershell
$key = aegissync pairing generate-key
aegissync endpoint run --jobs "D:\AegisDemo\Jobs" --pairing-key $key
```

Window B, orchestrator/master compatibility execution:

```powershell
aegissync execute --plan "C:\Tmp\AegisDemo\plan.json" `
                  --mode staged `
                  --endpoint-jobs "D:\AegisDemo\Jobs" `
                  --pairing-key $key
```

The orchestrator/master compatibility executor stages payloads on the destination volume, writes ready markers, waits for endpoint result artifacts, updates the job event log, and writes reports.

### Service-host workflow

Use this when you want the current target topology: an orchestrator host and endpoint hosts running as separate console processes. For smoke testing, all roles can run on one machine.
Both service roles also support `--config <file>`; when omitted, the host reads
`%ProgramData%\AegisSync\Config\service.json` if present, and command-line options override the
configuration file.
The orchestrator also persists operator-editable runtime safety policy in the same file under
`planSafety` and `destinationSpace`; invalid policy values are rejected instead of being made more
permissive.

Window A, FIREBIRD endpoint service host:

```powershell
$key = aegissync pairing generate-key
AegisSync.Service --role endpoint --console `
                  --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" `
                  --endpoint-id firebird `
                  --pairing-key $key
```

Window B, AEGIS endpoint service host:

```powershell
AegisSync.Service --role endpoint --console `
                  --jobs "D:\AegisDemo\AegisEndpointJobs" `
                  --endpoint-id aegis `
                  --pairing-key $key
```

Window C, orchestrator service host:

```powershell
AegisSync.Service --role orchestrator --console `
                  --submit-folder "C:\Tmp\AegisDemo\Submit" `
                  --endpoint-jobs "D:\AegisDemo\AegisEndpointJobs" `
                  --endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs" `
                  --endpoint-job-root aegis="D:\AegisDemo\AegisEndpointJobs" `
                  --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs" `
                  --profiles-folder "C:\Tmp\AegisDemo\Profiles" `
                  --master-id local-orchestrator `
                  --endpoint-id aegis `
                  --pairing-key $key
```

Window D, create and submit work:

```powershell
aegissync scan "C:\Tmp\AegisDemo\Left" --hash --out "C:\Tmp\AegisDemo\left.manifest.jsonl"
aegissync scan "D:\AegisDemo\Dest"     --hash --out "C:\Tmp\AegisDemo\right.manifest.jsonl"

aegissync plan --left "C:\Tmp\AegisDemo\left.manifest.jsonl" `
               --right "C:\Tmp\AegisDemo\right.manifest.jsonl" `
               --mode oneway-lr `
               --compare checksum `
               --out "C:\Tmp\AegisDemo\plan.json"

aegissync submit --plan "C:\Tmp\AegisDemo\plan.json" `
                 --submit-folder "C:\Tmp\AegisDemo\Submit"

aegissync status --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs"
```

With both endpoint job roots configured, the service host publishes signed endpoint-work requests
into the endpoint-specific job roots. The source endpoint proves source metadata/checksum while
staging the payload, and the destination endpoint verifies/finalizes locally before writing result
artifacts. The singular `--endpoint-jobs` value remains a compatibility/default surface for older
submit artifacts and ready-marker staged execution.

The submit command mints a fresh execution run id for each submission, then writes
`<runId>.submit.json` through a temporary file and atomic rename. The orchestrator host claims it as
`<runId>.processing.json`, executes the plan, writes the normal job/report artifacts, and removes
the processing file after successful completion, terminal failed-job creation, or after an operator
cancel request has stopped the current service run. If the claim is unsafe or unreadable before a
job can be created, it is moved to `failed-submissions/<timestamp-safe-id>/` with `failure.json`.
If the plan can be read safely but fails validation before execution, the orchestrator creates a normal
failed job artifact with `job.json` status `Failed` and `reports/failure.md`. A restart requeues
claimed submissions that never created a job and were not moved to a durable failed-submission
folder. Reusing an existing run id is reserved for recovery/resume paths, not new submissions of a
plan artifact.

When using a custom `--jobs-root`, inspect the generated report files under that folder directly. The current `aegissync report --job <runId>` command reads the default `%ProgramData%\AegisSync\Jobs` root.

### Artifact map

The main inspectable artifacts are:

```text
%ProgramData%\AegisSync\Submit\
  <runId>.submit.json
  <runId>.processing.json
  failed-submissions\<timestamp-safe-id>\
    <runId>.processing.json
    failure.json

%ProgramData%\AegisSync\Jobs\<runId>\      # or the orchestrator --jobs-root folder
  job.json
  plan.json
  action-events.jsonl
  current-state.json
  reports\report.md
  reports\report.json
  reports\failure.md        # pre-execution validation failure with a safe readable plan

<endpoint-jobs>\
  incoming\*.ready.json
  working\
  completed\<runId>\<actionId>\result.json
  failed\<runId>\<actionId>\failure.json
  failed\<runId>\<actionId>\payload.aegissync-failed

<destination-volume>\.AegisSyncStaging\
  incoming\
  working\
  failed\
  abandoned\

%ProgramData%\AegisSync\DeepVerification\<runId>\   # or the configured deep-verification root
  deep-verification.md
  deep-verification.json
```

`Clear setup` can remove AegisSync setup-data artifacts from these roots only after showing the
exact preview. Shared/configured containers remove recognized AegisSync artifacts only. Owned roots
created by AegisSync may contain `.aegissync-owned-root.json`; a valid marker can allow the root
folder itself to disappear after cleanup, but only when no unrecognized entries remain. Source and
destination folders are never cleanup targets. When unrecognized entries keep a marked root in
place, the marker remains for future cleanup attempts.

For the full command-by-command reference, see `docs/AegisSync-CliReference.md`.

## Dangerous areas

- Do not let the WPF UI perform long-running transfers or hashing.
- Do not put sync-policy decisions in Infrastructure.
- Do not put file-system implementation details in Domain.
- Do not allow endpoint services to execute arbitrary commands.
- Do not accept endpoint work from an untrusted or unpaired orchestrator.
- Do not let an unpaired endpoint perform sync work. Deployment bootstrap mode is pairing-only.
- Do not bypass optional restricted-path policy when restricted mode is enabled.
- Do not perform silent destructive operations.
- Do not let scheduled jobs bypass suspicious-batch safety checks.
- Do not treat copy completion as verification success.
- Do not process compatibility staged payloads without ready markers; do not process endpoint-work
  requests without signed endpoint-work authorization.
- Do not rely solely on `.part` as a state suffix.
- Do not stage large payloads on a different volume from the final destination unless explicitly intended.
- Do not update two-way baseline state for files that were not successfully verified.
- Be careful changing artifact formats once real jobs have been produced.
