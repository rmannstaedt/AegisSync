# AegisSync Project Guide

This guide is the practical entry point for the current AegisSync solution.

The current source version is **1.0 RC1** (`1.0.0-rc.1`). Package and assembly metadata
are maintained in `Directory.Build.props`. The [User Manual](AegisSync-UserManual.md) covers
choosing a sync workflow and getting it running in your setup. The
[User Reference](AegisSync-UserReference.md) covers controls, reports and recovery.
The [Installation Guide](AegisSync-InstallationGuide.md) walks through a two-PC setup. The
[Administrator’s Guide](AegisSync-AdministratorsGuide.md) covers operation, maintenance and recovery.
The [README guide index](../README.md#user-guides-for-10-rc1) links the four operational guides,
the [Product Brochure](AegisSync-ProductBrochure.md) and the [Engineering Case Study](AegisSync-EngineeringCaseStudy.md).
The installer packages only the four guides in [guides.json](../installer/guides.json).

The [Community and Professional licenses](../LICENSE) accompany published builds.
Read both offline under **About AegisSync → View license**. Community covers personal use,
nonprofit operations, education, evaluation and development. Production use outside those
permissions requires a paid Professional license. Its base allowance of three endpoints is
separate from the current build's support for the fixed pair described below.

## Product purpose

AegisSync is a verified synchronization system for controlled Windows folder synchronization between
FIREBIRD and AEGIS. It is built for large file sets where plain copy tools and network-side
verification are not enough.

The core safety claim is:

> Copy completion alone is not proof of success.

AegisSync produces inspectable plans, durable jobs, endpoint-local verification, and reports.

## Runtime topology

```text
UI -> Orchestrator -> Endpoint firebird/FIREBIRD
                 \-> Endpoint aegis/AEGIS
```

- UI controls and observes.
- Orchestrator owns policy, safety gates, preparation coordination, durable jobs, upfront endpoint
  bucket dispatch, recovery/reconciliation, progress, reports, and setup cleanup.
- FIREBIRD owns the left-hand paths and AEGIS owns the right-hand paths. Each endpoint prepares its
  local inventory. The authoritative endpoint supplies copy proof and the receiving endpoint verifies
  and commits approved changes.

Endpoint communication is file-based. The orchestrator is configured with endpoint-work roots by id:

```powershell
--endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs"
--endpoint-job-root aegis="D:\AegisDemo\AegisEndpointJobs"
```

Each endpoint process has one local root:

```powershell
--role endpoint --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-id firebird
```

## Main workflow

```text
preflight -> compare -> plan review -> sync execution -> endpoint verification -> report
```

1. Profiles define folder pairs and sync direction.
2. Preflight validates profile shape, root accessibility, endpoint-root configuration, and safety
   prerequisites.
3. Scan/compare builds manifests and diffs.
4. Plan generation produces first-class JSON plan artifacts.
5. The operator reviews and approves the plan.
6. The orchestrator dispatches all authorized source and destination endpoint-work buckets for the
   approved run.
7. Endpoints autonomously execute signed buckets, recover valid in-flight buckets after restart,
   verify local content, and publish item/proof/result artifacts.
8. The orchestrator observes endpoint progress, reconciles durable job state, writes event logs,
   and reports.

### Choosing what to process

The saved job defines which folder pairs are scanned and compared. In Plan review, use the
action controls to choose which file and folder actions are included in the run.
Every listed pair participates in fresh preparation, even when an older definition
marked a pair as disabled. Choose **Skip** in Review to exclude a pair for this run.

The order of folder pairs in a named job and rows in Plan review is for display. AegisSync
determines the processing order and can run independent work concurrently within storage
and safety limits. For example, a pair on a fast SSD can finish before a pair on a slower
hard disk, even when the SSD pair appears later in the list. Use the **State** column to
follow the run.

Set **Sync** to **Mirror left to right** to copy from FIREBIRD to AEGIS or **Mirror right to left** to copy from
AEGIS to FIREBIRD. The arrow shows the receiving side. The same named job can have independent
pairs in both directions. Review shows each pair's direction and the paths it will change.

Select files and folders with Ctrl or Shift, then hover over or click an action icon on a selected row.
The menu shows the same labelled arrows as the Sync picker in Jobs. Either direction overrides
the job default for the selection. The two-way arrow compares the selection against the verified
baseline and may leave conflicts for Review. Use **–** to skip an action where available. A
folder choice applies to its contents, including files hidden by a filter. To limit a change
to specific files, select those file rows. A submitted run records skipped items.

Select **Refresh** next to **Close** in Review after changing either folder tree or saving a correction
in **Jobs**. Review compares the current trees and keeps applicable direction and Skip choices
for files and folders that still have actions in the same pair. That includes choices made
while another pair is unavailable. New rows use the saved defaults, including new files inside
a folder with an earlier direction or Skip choice. If preparation failed while applying a
direction change, choose that direction again after the folder pair returns to Review.

### Choosing the comparison in Jobs

**Run** uses Fast comparison and **Run with deep verify** uses Checksum comparison for all
pairs in the job. **Refresh** keeps that choice for the current Review.
Both paths verify every transfer with SHA-256 before finalization.

### Mirroring a folder pair

1. In **Jobs**, choose the direction for the folder pair. Left-to-right proposes removal of
   right-only items. Right-to-left proposes removal of left-only items.
2. Open **Run** to prepare a plan. Review the removal rows. Use **–** to keep an item in place
   or choose the opposite arrow to copy it back.
3. Click **Run** in Review to approve the included actions. The receiving endpoint removes the
   approved destination-only files and prunes the approved directories once empty. A skipped
   item keeps the folders that contain it.

The receiving endpoint sends eligible files to its Windows account's Recycle Bin. When
recycling is unavailable, that endpoint permanently deletes the approved files. Empty directories are removed
directly. The run report records the outcome for each item. For a recycled file, Windows restores it to
the holding path shown in the report. Move the restored file from there to its original destination path.

One-way and two-way removals require the reviewed path, size and modification time in both modes.
A content change that preserves these values can be deleted. One-way preparation blocks missing or
unreadable sources, reparse points, and file/directory conflicts. Use a destination staging location
on the same volume, outside the mirrored tree. The endpoint tracks the file by identity through disposal.

### Synchronising a folder pair

1. In **Jobs**, set **Sync** to **Synchronise** and save the named job. Use ordinary directories
   within a reachable drive or share on each endpoint. Install matching Orchestrator and endpoint builds.
   Review lists proposed removals, which can occur on either side.
2. Select **Run** to prepare Review. The first comparison captures both sides and asks for a decision
   on each differing file. Later comparisons propose the changes from either side since the last
   verified run. Fast uses size and modification time only. If just the timestamp differs,
   Fast shows the file and Deep checks whether the contents match.
   After a Fast baseline, **Run with deep verify** starts a fresh comparison of same-size files. When the two
   copies differ and the previous contents are unknown, choose a direction in Review.
3. Select one or more files or folders in Review and click an action icon on a selected row.
   The left and right arrows choose the source side. The double arrow uses the normal two-way
   comparison. Folder choices apply to differing descendants. Individual file choices take
   precedence. A direction from a missing side proposes removal of the counterpart. A
   conflict under the two-way comparison still needs an explicit choice or a manual correction.
4. Inspect the exact effects and press **Run**. Review lists deletions individually. To keep a file
   proposed for deletion, choose the direction from the surviving file to the missing side. The
   plan keeps its parent folders and adds any needed folder creation. If both sides already match,
   **Run** records the reviewed inventories as the baseline without changing either tree.

After a successful run the Orchestrator applies verified changes to the selection inventories.
It checks the configured roots without scanning both trees again. If someone edits an unrelated
file while you review or transfer other files, the next comparison uses the original observation
for that file. Fast can miss an edit that preserves both file size and modification time.

**Refresh** compares the current trees against the last successful baseline after manual changes.
Review keeps direction choices that still apply to the same items with the same effect. If a folder
has new differences, the earlier choice does not decide those new rows.
An unavailable drive or incomplete scan blocks the combined run. Restore access or save corrected
paths in **Jobs**, then select **Refresh**. A missing folder on a verified reachable
drive counts as a deletion. When the complete counterpart tree qualifies, Review can include removal
of the configured root itself. The saved pair remains available. When either root reappears, the next
Review can create its counterpart, including an empty directory.

Eligible files go to the receiving endpoint account's Recycle Bin. When recycling is unavailable,
the receiving endpoint permanently deletes the approved files and records the outcome. A rename
appears as removal of the old path and addition of the new path. Directory removal requires an empty
directory. A failed or cancelled run keeps the prior verified baseline.

## Safety model

- Plans before actions.
- The saved direction supplies the default receiver. An explicit Review override can choose either
  receiver for the selected files or folders.
- Destructive operations require explicit planned actions and approval.
- Suspicious batches are blocked or escalated before execution.
- Fast compare means file size plus modified timestamp.
- Checksum hashes only same-path, same-size counterparts. Fast never requests comparison hashes.
  For absent or differently sized counterparts, compare each side with its
  recorded size and modification time. Copies without a digest obtain SHA-256 during staging.
- Copied payloads still require source proof and destination-local staged-payload checksum
  verification before finalization.
- Destination buckets wait for source proof/payload and must not finalize from source proof alone.
- Destination finalization requires destination-local checksum verification.
- Destination preconditions are rechecked before finalization.
- Endpoint work must be signed by the trusted orchestrator and match the local endpoint id.
- Optional restricted-path policy fails closed before endpoint-local I/O.
- Endpoint/process restart recovery does not count as a row processing failure attempt.
- File locks defer dependent work locally for the configured minimum (default ten minutes). Once the endpoint
  has finished other work, expiry permanently bars file access for that operation. See
  [recovery rules](AegisSync-ResumeRecoveryDesign.md).
- Real row processing failures retry twice, for three total attempts, before the row is marked
  failed. A folder pin or staging-volume lookup can fail for one file while other files
  finish. When storage goes offline, either endpoint saves the retry time for that file
  without spending an attempt. Check for an outstanding rename intent before interpreting
  a receiver failure.
- If a root is busy, progress identifies the endpoint and path. The endpoint keeps the
  original wait across restarts. A missing or inaccessible ordinary Mirror source stops
  the batch before destination changes. Restore access and prepare a fresh comparison
  before approving removals again. See [Mirror recovery](AegisSync-ResumeRecoveryDesign.md#mirror-removal-recovery).
- Failed endpoint work writes durable evidence.
- Two-way submission reserves both physical roots and the capacity required by copies on each receiving volume.

## Solution layout

```text
src/
  AegisSync.Domain/
  AegisSync.Application/
  AegisSync.Infrastructure/
  AegisSync.Cli/
  AegisSync.Service/
  AegisSync.Service.Endpoint/       # VS local endpoint-pair helper
  AegisSync.Service.Endpoint.Aegis/ # manual AEGIS-only endpoint helper
  AegisSync.Presentation/
  AegisSync.Presentation.Wpf/

tests/
  AegisSync.Architecture.Tests/
  AegisSync.Domain.Tests/
  AegisSync.Application.Tests/
  AegisSync.Infrastructure.Tests/
  AegisSync.Cli.Tests/
  AegisSync.Service.Tests/
  AegisSync.Presentation.Tests/
  AegisSync.Presentation.Wpf.Tests/
```

## Layer ownership

- Domain has no inward dependencies.
- Application depends only on Domain.
- Infrastructure depends on Application and Domain.
- Presentation depends on Application and Domain.
- Executable hosts compose.

Domain contains the model. Application owns workflow and policy. Infrastructure implements concrete
filesystem, hashing, JSON, endpoint-work, report, and HTTP-client details. Presentation owns
ViewModels and UI state. Service/CLI/WPF hosts wire the system.

## Automated engineering checks

**You can commit from Visual Studio or Git whenever you need a checkpoint.** Ordinary
commits run no AegisSync verification. Codex checks its own changes, and Windows CI
checks pushes and pull requests. A local commit alone does not publish your files.

The build-only analyzer in `tools/AegisSync.Architecture` checks production references and selected
responsibility boundaries. The [acceptance rules](../.agents/standards/automated-review.md) cover
the SOLID review, baseline and failure policy. Production binaries do not require the analyzer.

Use the .NET 11 SDK, PowerShell 7.4 or newer, Git and an authenticated Codex CLI supporting
read-only sandboxing, ephemeral sessions, `--ignore-user-config` and structured output. The reviewer
prefers `codex.exe` and isolates personal model and tool settings. The gate sets the approval policy
to `never` and on Windows explicitly selects [MXC](https://developers.openai.com/codex/windows/).
This requires a compatible Windows installation and CLI. To test support without changing user
settings, run the following at the repository root. Expect the current commit ID and exit code zero.

```powershell
codex.exe -c windows.sandbox=mxc sandbox --include-managed-config --permission-profile :read-only -- git rev-parse HEAD
```

Codex runs preflight before editing and checks its work after a meaningful change.

```powershell
pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode Preflight
pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode Accept
```

For an authorized commit, Codex can use `-Mode Commit` on the staged changes in place of
`-Mode Accept`. This works without configuring Git hooks. If `git config --get core.hooksPath`
already points to `.githooks`, Codex can instead set `AEGISSYNC_VERIFY_COMMIT=1` for that
one Git process. Leave it unset in the user and system environment. Preserve existing
hooks and remove any older custom dispatcher call that unconditionally runs the AegisSync gate.
For code changes, confirm that the new `accepted.txt` matches the parent and tree of the commit.

Documentation-only changes stop after consistency and link checks. For example, updating
[`decisions.md`](../.agents/context/decisions.md) and this guide checks local links, headings,
solution document entries and the [installer guide list](../installer/guides.json).
Each required PDF must exist, have a PDF header and match the setup files and shortcuts.
Adding a CLI code change also selects the CLI and architecture tests. Editing agent instructions,
standards or the gate itself requires code verification.
Installer changes add script, role and source checks, plus architecture, CLI and desktop tests.
Version-only changes check compiled metadata across the executable projects. Core sync and domain
changes, shared configuration, unresolved scope, gate changes and final integration require all suites.
Use `-FullSuite` for integrated local verification. When tests are selected, check `selection.json`
for the actual scope. See the [selection rules](../.agents/standards/automated-review.md#local-test-selection).

Staged verification runs on a private copy of the proposed index. This includes
partially staged application changes. The gate checks the hook's executable bit and compares the bootstrap
scripts to the staged blobs before loading helpers. It checks those same entries and the exported
script text again in the private snapshot. Working-tree acceptance also matches the loaded script text
against its private snapshot, without requiring staging. Working-tree checks reject hidden tracked paths
marked skip-worktree or assume-unchanged. They leave the Git flags intact. The staged gate exports the
complete proposed index, including those paths. The eight required suites still apply if a project disappears.
Each invocation gets its own evidence folder under
`artifacts/architecture/runs`. Inspect the proposal, test results, signals, review and acceptance
record there. Each review covers the proposed fix and affected behavior. At remediation plan
closure, review the entire solution. Follow-up reviews check prior blockers,
corrections and affected behavior using the full current evidence for context. New serious
regressions still block acceptance. These files include diffs, source and local paths. Keep them private.
Ordinary test additions alone have a `test-additions.txt` receipt after deterministic checks.
Changes to existing tests receive focused coverage review. Test infrastructure and gate changes
always require independent review.
The independent reviewer reads Git and the complete proposed solution on demand from an isolated
directory. A private Git database names the parent and proposed tree under `refs/review/` and reads
existing objects by hash. No temporary commits, branches or refs are added to the developer's repository.
The short initial request contains instructions only. Content read by the reviewer enters its model
context and uses Codex allowance. A failed sandbox blocks acceptance. The ten-minute limit
includes prompt delivery and output. A timeout blocks acceptance and leaves `review.log.timeout.txt`
beside `review.log`. A failed gate returns a nonzero exit code. The author handles corrections without
an owner review step.

The Windows [workflow](../.github/workflows/architecture.yml) runs `-Mode CI` on pushes and pull requests.
It checks the whole change against the push or pull request base. A known documentation-only
change gets the same lightweight checks. Code changes and unknown comparisons run all suites.
It uses no Codex account. It cannot certify a local independent review. Local hooks can be bypassed.
No remote branch protection or service configuration is implied.

## Build and tests

Build and test the solution with the .NET 11 SDK.

```powershell
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
```

Run CLI tests explicitly when CLI behavior changes:

```powershell
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
```

Run opt-in WPF smoke tests when WPF composition, service startup, or UI control flow changes:

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = "1"
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false
Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```

If service or WPF processes lock output files:

```powershell
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false
```

## Local CLI workflow

```powershell
aegissync scan "C:\Source" --hash --out "C:\Tmp\left.manifest.jsonl"
aegissync scan "D:\Dest" --hash --out "C:\Tmp\right.manifest.jsonl"
aegissync plan --left "C:\Tmp\left.manifest.jsonl" --right "C:\Tmp\right.manifest.jsonl" --mode oneway-lr --compare checksum --out "C:\Tmp\plan.json"
aegissync execute --plan "C:\Tmp\plan.json"
aegissync report --job <runId>
```

Use `--mode oneway-rl` to make the right manifest's root authoritative. The command keeps the
left and right arguments in their displayed positions.

The local `execute` command is a diagnostic path. Service-owned execution uses the Orchestrator
and endpoints. To stop a diagnostic run, press Ctrl+C and wait for `Cancelled` and exit code `130`
while it publishes the action snapshot and both final reports. The next valid `execute` against that jobs
root records a cancelled outcome for unfinished diagnostic runs whose writer has exited. Use
`status --job <runId>` and `report --job <runId>` to inspect the result.

## Local service workflow

For an installed stack on FIREBIRD and AEGIS, use the
[Windows acceptance installation guide](AegisSync-AcceptanceInstallation.md). The console workflow
below still supports isolated development and testing.

Managed work binds FIREBIRD to the left side and AEGIS to the right. Either endpoint can receive
work. Run all three service processes using matching builds.

```powershell
AegisSync.Service --role endpoint --console --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-id firebird --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
AegisSync.Service --role endpoint --console --jobs "D:\AegisDemo\AegisEndpointJobs" --endpoint-id aegis --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
AegisSync.Service --role orchestrator --console --submit-folder "C:\Tmp\AegisDemo\Submit" --endpoint-job-root firebird="C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-job-root aegis="D:\AegisDemo\AegisEndpointJobs" --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs" --profiles-folder "C:\Tmp\AegisDemo\Profiles" --http-port 9444 --orchestrator-id local-orchestrator --pairing-key "local-dev-pairing-key"
```

Then use:

```powershell
aegissync submit --plan "C:\Tmp\plan.json" --orchestrator-url "aegissync://localhost:9444"
aegissync status --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs"
AegisSync.Presentation.Wpf --orchestrator-url "aegissync://localhost:9444"
```

### Isolated two-pair acceptance on H:

Run this in PowerShell from the repository. It starts all three service consoles and the WPF app
with matching .NET 11 builds. Keep the PowerShell session open to restart the exact test processes.
The dated root holds the submit queue, job records, profiles, staging, and inputs for this run.

```powershell
Set-Location -LiteralPath 'D:\Visual Studio\AegisSync'
$repo = (Get-Location).Path
dotnet build AegisSync.slnx -nodeReuse:false
if ($LASTEXITCODE -ne 0) { throw 'AegisSync build failed.' }

$testRoot = 'H:\AegisSync-Architecture-Acceptance-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
foreach ($directory in @('Left-A', 'Right-A', 'Left-B', 'Right-B', 'Submit',
        'Jobs', 'Profiles', 'Scratch', 'Firebird', 'Aegis', 'Staging')) {
    New-Item -ItemType Directory -Path (Join-Path $testRoot $directory) | Out-Null
}
$testConfig = Join-Path $testRoot 'service.json'
Set-Content -LiteralPath $testConfig -Value '{}' -Encoding UTF8
$service = Join-Path $repo 'src\AegisSync.Service\bin\Debug\net11.0\AegisSync.Service.exe'
$wpf = Join-Path $repo 'src\AegisSync.Presentation.Wpf\bin\Debug\net11.0-windows\AegisSync.Presentation.Wpf.exe'
$selector = 51428
$address = "aegissync://localhost:$selector"
$testKey = [Guid]::NewGuid().ToString('N')
$roleCommon = "--console --config `"$testConfig`" --orchestrator-id acceptance --pairing-key $testKey --destination-staging-root `"$testRoot\Staging`""
$roleArguments = @{
    Firebird = "--role endpoint --endpoint-id firebird --jobs `"$testRoot\Firebird`" $roleCommon"
    Aegis = "--role endpoint --endpoint-id aegis --jobs `"$testRoot\Aegis`" $roleCommon"
    Orchestrator = "--role orchestrator --http-port $selector --submit-folder `"$testRoot\Submit`" --jobs-root `"$testRoot\Jobs`" --profiles-folder `"$testRoot\Profiles`" --scratch-folder `"$testRoot\Scratch`" --endpoint-job-root `"firebird=$testRoot\Firebird`" --endpoint-job-root `"aegis=$testRoot\Aegis`" $roleCommon"
}
$acceptanceProcesses = @{}

function Start-AcceptanceService([string] $roleName) {
    $previousLogRoot = $env:AEGISSYNC_DIAGNOSTIC_LOG_ROOT
    try {
        $env:AEGISSYNC_DIAGNOSTIC_LOG_ROOT = Join-Path $testRoot "Logs\$roleName"
        $acceptanceProcesses[$roleName] = Start-Process -FilePath $service `
            -WorkingDirectory $repo -ArgumentList $roleArguments[$roleName] -WindowStyle Normal -PassThru
    }
    finally {
        $env:AEGISSYNC_DIAGNOSTIC_LOG_ROOT = $previousLogRoot
    }
}

function Restart-AcceptanceService([string] $roleName) {
    $testProcess = $acceptanceProcesses[$roleName]
    if ($testProcess -and !$testProcess.HasExited) {
        Stop-Process -Id $testProcess.Id -Force
        if (!$testProcess.WaitForExit(15000)) { throw "$roleName did not exit." }
    }
    Start-AcceptanceService $roleName
}

Start-AcceptanceService Firebird
Start-AcceptanceService Aegis
Start-AcceptanceService Orchestrator
Start-Process -FilePath $wpf -WorkingDirectory $repo -ArgumentList "--orchestrator-url $address"
$testRoot
```

Wait for the Orchestrator status to read **Ok**. Place the disposable data in `Left-A` and
`Left-B` and select the corresponding right folders. In the retained Review, call
`Restart-AcceptanceService Firebird` during copy or `Restart-AcceptanceService Aegis` during
verification. To test Orchestrator recovery, call `Restart-AcceptanceService Orchestrator`.
Use an unused selector if another Orchestrator is already using 51428. Keep the dated root and
its logs until the run IDs, hashes, and report outcomes are recorded.

### Separate-machine paths and staging

Use the path visible to the Orchestrator in the named job and its reviewed plan. For endpoints
that address the same storage under different names, set `EndpointPathMappings` in the
Orchestrator's service JSON. The most specific matching root wins. UNC paths can also be used
as-is by multiple identities when they refer to the same storage and those identities have access.
For example, use `\\FIREBIRD\SyncData\Left` and `\\AEGIS\SyncData\Right` as the folder pair.
Make the staging directories siblings of the sync trees. The Orchestrator's JSON would include
the following mappings and receiving-endpoint staging paths.

```json
{
  "EndpointPathMappings": [
    { "EndpointId": "firebird", "OrchestratorRoot": "\\\\FIREBIRD\\SyncData", "EndpointRoot": "D:\\SyncData" },
    { "EndpointId": "aegis", "OrchestratorRoot": "\\\\AEGIS\\SyncData", "EndpointRoot": "E:\\SyncData" }
  ],
  "DestinationStagingRoots": {
    "firebird": "\\\\FIREBIRD\\SyncData\\.AegisSyncStaging",
    "aegis": "\\\\AEGIS\\SyncData\\.AegisSyncStaging"
  }
}
```

In each endpoint's service JSON, set `DestinationStagingRoots` to the same directories as seen by
that process. FIREBIRD uses `D:\SyncData\.AegisSyncStaging` for `firebird` and the AEGIS UNC path for
`aegis`. AEGIS uses `E:\SyncData\.AegisSyncStaging` for `aegis` and the FIREBIRD UNC path for `firebird`.
These entries take precedence over the shared `--destination-staging-root` fallback.
Use a consistent UNC address for the same storage so the Orchestrator can identify shared capacity.
Windows payload writes require direct paths without junctions or other reparse points.
Each receiving endpoint needs read access to the other endpoint's source proof spool.
Map the proof paths if the receivers address those spools by different names.
Re-prepare and review the plan after changing mappings.

### Shared-workstation control

Set `OperatorGroup` in the Orchestrator service JSON to the Windows group entitled to use the
GUI. Set `EndpointWriterPrincipals` to a map with the distinct `firebird` and `aegis` Windows
service accounts. The Orchestrator runs as a third service account. Ordinary operators receive
the same job actions through the named pipe, including actions on jobs created by another operator.

Pre-create the dedicated submit, job, profile, and scratch roots with the Orchestrator as their
writer. On each endpoint spool, grant only the respective endpoint and the Orchestrator the
rights required for intake and results. The `control` folder has the Orchestrator as writer and
is readable by its endpoint. Each receiver also reads the authoritative endpoint's source proofs.
Pairing keys and spool write privileges belong to the service identities. Shared mode verifies
configured directory owners and writers before admitting work on that root.

Operators can open published run and deep-verification reports through the named pipe. WPF opens
a copy in the current user's temporary directory. **More → Open report** offers a choice of
folder pair for a multi-pair run. **Open report folder** goes directly to that launch's shared
folder. Opening a folder uses the caller's filesystem permissions.

## Endpoint-work artifacts

Each endpoint-work root contains:

```text
incoming\
working\
  <operationId>.endpoint-progress.json
  <operationId>.endpoint-activity.jsonl
  <operationId>.<actionId>.endpoint-item-state.json
  <operationId>.<actionId>.endpoint-source-proof.json
completed\<operationId>\result.json
failed\<operationId>\failure.json
failed\<operationId>\payload.aegissync-failed
```

The orchestrator publishes signed source and destination requests up front after plan approval. The
endpoint claims requests, writes progress/activity/item state/source proof artifacts, retries real
item failures according to policy, and publishes one terminal result. The orchestrator reconciles
durable job state from endpoint item state, source proof, and terminal result evidence.
Use a distinct spool for each endpoint. A worker holds the spool lease through shutdown cleanup.
The status bar indicates spool reachability from the Orchestrator. Use the endpoint consoles or
logs to confirm the workers are running and claiming work.

## Performance-history artifacts

Saved-job performance history is stored outside the job definition, under the configured profiles
folder:

```text
<ProfilesFolder>\performance\<profileId>.performance.json
```

These JSON sidecars are schema-versioned and inspectable. Records are scoped by saved job, folder
pair, sync direction, source/destination root identity, hash algorithm, and transfer mode so
different roots and storage backends do not contaminate each other's estimates. Historical
performance can seed early ETA text and report comparisons, but live execution progress remains the
primary truth source and safety/verification decisions do not depend on performance history.
Worker timing summaries use a versioned history format. Compatible runs seed separate copy and
verification costs for tiny, small, and large files. A clean first run learns from the work it
already performs.

## Operator checks

The [operator guide](AegisSync-Operations.md) covers startup, service activity, maintenance,
restart checks and evidence collection. Use `aegissync maintenance check` on the Orchestrator
machine. It reports the current workload, the two bounded scheduler loops and spool reachability.
The CLI and desktop use the same local operator entitlement. Calendar jobs remain in the backlog.

## Setup cleanup

The UI can preview and clear owned setup data:

- submit queue;
- orchestrator jobs, including verified two-way baseline generations and Review inventories;
- reports;
- profiles;
- scratch/wizard artifacts;
- endpoint-work roots.

Inspect any scope with `aegissync maintenance preview`, optionally with `--target WizardScratch`
or another [area](AegisSync-CliReference.md#maintenance-preview). In the desktop app,
review the owned setup artifacts in the preview and confirm the selected scope. Cleanup is available
once accepted jobs and active wizard tasks have settled. If a scope or listed directory changes,
generate and confirm a fresh preview. Cleanup records are stored in the submit folder under
`.aegissync-maintenance/cleanup`. Source and destination data are outside the cleanup scope.
Clearing Jobs removes its baseline store. The next preparation starts a fresh two-way comparison
for each saved pair.

## Current limitations

- Two-way sync supports manual reviewed runs over file contents and folder structure. Scheduled runs
  and rename detection remain in the backlog.
- Disjoint approved work can proceed concurrently within bounded scheduling lanes. Admission
  reserves overlapping paths and destination capacity while a run is active. The capacity
  allowance is conservative while verification catches up with staging.
- Endpoint preparation now uses folder-pair/root-granular work, endpoint-owned volume scheduling,
  pair-level orchestration, and separate metadata-scan/content-hash progress. Metadata enumeration
  uses a distinct priority lane and does not wait behind same-volume content hashing.
  By default an endpoint runs up to four workers. Up to 32 additional claimed scan
  sessions can wait without holding execution slots or volume lanes. All claims
  still belong to the same launch. A recent checkpoint for a sibling in that launch
  distinguishes a busy queue from an endpoint that has stopped picking up requests.
  Repeated observations of an unclaimed execution request use its original signed
  publication time. A queue notice does not authorize abandoning an active writer.
- The endpoint-preparation implementation plan has been archived under
  `.agents/implementation-plans/completed/2026-06-07-endpoint-preparation-pipeline-volume-scheduler.md`.
- The Windows acceptance installer is a candidate for live installation and restart verification.
