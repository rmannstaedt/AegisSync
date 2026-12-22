# AegisSync Administrator's Guide

**1.0 RC1** | Windows x64 | 22 December 2026

An operator says the archive stopped updating after the right PC restarted. Your first job is to find out what the existing run still owns, which files reached their final locations, and whether it is safe to continue. This guide takes you from a fresh deployment through those decisions, using the same two-PC example throughout.

Use the worked example for a clean, disposable evaluation. The screen captures come from an isolated RC1 exercise. Substitute your own paths, hosts and service identities. Live acceptance on two installed PCs remains pending.

- [The archive stopped updating](#the-archive-stopped-updating)
- [Plan and install a deployment](#plan-and-install-a-deployment)
- [Know which service owns the work](#know-which-service-owns-the-work)
- [Verify and install the kit](#verify-and-install-the-kit)
- [Prepare accounts and storage](#prepare-accounts-and-storage)
- [Pair the roles and map one file](#pair-the-roles-and-map-one-file)
- [Configure all three roles](#configure-all-three-roles)
- [Configure the endpoint workers](#configure-the-endpoint-workers)
- [Register and start the services](#register-and-start-the-services)
- [Accept a new deployment](#accept-a-new-deployment)
- [Prove the path in both directions](#prove-the-path-in-both-directions)
- [Start the day and check activity](#start-the-day-and-check-activity)
- [Run a job and hand off its result](#run-a-job-and-hand-off-its-result)
- [Hand over an exception](#hand-over-an-exception)
- [Manage permissions and settings](#manage-permissions-and-settings)
- [Check the endpoint paths](#check-the-endpoint-paths)
- [Tune the safety review](#tune-the-safety-review)
- [Set recovery and waits for new work](#set-recovery-and-waits-for-new-work)
- [Find the right evidence](#find-the-right-evidence)
- [Verify results independently](#verify-results-independently)
- [Troubleshoot installation and startup](#troubleshoot-installation-and-startup)
- [Trace a startup or access failure](#trace-a-startup-or-access-failure)
- [Respond to interrupted work](#respond-to-interrupted-work)
- [Rehearse a restart with disposable data](#rehearse-a-restart-with-disposable-data)
- [Recover a file or investigate a failure](#recover-a-file-or-investigate-a-failure)
- [When two-way history or a root is in doubt](#when-two-way-history-or-a-root-is-in-doubt)
- [Diagnose a batch that seems stuck](#diagnose-a-batch-that-seems-stuck)
- [Back up the service state](#back-up-the-service-state)
- [Preview a deliberate cleanup](#preview-a-deliberate-cleanup)
- [Upgrade or remove an installed deployment](#upgrade-or-remove-an-installed-deployment)
- [Replace, roll back, or uninstall](#replace-roll-back-or-uninstall)
- [Keep a license and deployment record](#keep-a-license-and-deployment-record)

## The archive stopped updating

The right PC restarted overnight. An operator asks whether to click **Run again**. First establish which work was accepted and whether either service can still write. An old-looking queue entry, a quiet share or a closed desktop cannot answer that question.

### The first five checks

1. **Hold new submissions.** Identify the owner. Ask for the original run ID, the time of approval and the last confirmed state. If it was a group, keep the group ID and each pair’s ID together.
2. **Check the hosts.** Confirm the intended volumes are mounted and both machines have the same build. Check the actual services on their own machines. Manual startup makes a stopped worker plausible after a reboot.
3. **Observe from the controller.** Use the [activity check](#start-the-day-and-check-activity). Match the current run to the original. If the check fails, treat activity as unknown.
4. **Preserve evidence before intervention.** Save the relevant role logs, reports and a coherent copy of the records under your site’s procedures. Leave live claims, staging files and pairing untouched.
5. **Follow the same operation.** Restore access to the original storage and the affected role. Read the terminal outcome and compare the affected files before considering a new plan.

### Choose the next action

| Finding | Safe next step |
| --- | --- |
| A worker is stopped and the original disk is present. | Start the matching installed role. Observe the same job. |
| A drive letter now points to a different device. | Hold work. Resolve the physical identity before allowing an operation to resume. |
| The controller reports uncertainty after all writers stop. | Preserve both versions and the final record. Investigate what cannot be verified. |

> **Stop condition.** If the physical destination, approved operation or ownership of an active request is uncertain, keep new work on hold. Never manufacture an empty tree to stand in for unavailable storage.

## Plan and install a deployment

Start with the [Installation Guide](AegisSync-InstallationGuide.md) for the full two-PC walkthrough and editable JSON examples. Use this chapter as the administrator’s deployment record and decision guide. Treat `FIREBIRD` and `AEGIS` as example host names. Service identities and the logical endpoint IDs stay distinct even when Orchestrator shares a PC with either worker.

| Decision | Worked example | What to record |
| --- | --- | --- |
| Control computer | FIREBIRD runs desktop, CLI, Orchestrator and left endpoint. AEGIS runs the right endpoint. | Host names, site owner and each installed role |
| Build | One RC1 acceptance kit, verified on both PCs | Version, build ID, source revision, kit digest and bundled guide edition |
| Identities | `LAB\svcSyncControl`, `LAB\svcSyncLeft`, `LAB\svcSyncRight` and `LAB\SyncOperators` | Service account and operator group names, with credentials held separately |
| Path mapping | `\\AEGIS\SyncData\Right` and `E:\SyncData\Right` refer to the same tree. | Share root, local root, volume and staging location for each side |
| Work and recovery | `C:\SyncControl` for controller state, and a distinct private `SyncWork\Spool` on each endpoint | Queue, jobs, profiles, scratch, spools, configuration, logs and backup location |
| Pairing and local control | Orchestrator ID `acceptance`, key ID `acceptance` and selector `aegissync://localhost:51428` | Label and storage reference for the secret, with no secret value in the record |

Use the same verified installer on both hosts. On FIREBIRD, select **Custom selection** for the three control components plus the FIREBIRD endpoint. On AEGIS, choose **AEGIS endpoint**. Provision the Windows accounts, protected folders and shares before registration. Configure the three roles using the [complete examples](AegisSync-InstallationGuide.md#configure-all-three-roles). Register with the dedicated account for each role, start both endpoints, then start the Orchestrator.

### Start with a clean pair

Use the following chapters in order for a new installation. For a registered deployment, go directly to [upgrade or removal](#upgrade-or-remove-an-installed-deployment). Do not install over a service that might resume old work.

## Know which service owns the work

In RC1 the desktop and command-line interface use a local Windows named pipe on the control machine for managed operations. The Orchestrator exchanges signed requests and results with two endpoint services through private folders called spools.

| Component | What it owns |
| --- | --- |
| Desktop | Job editing, Review, operator decisions, progress and report viewing. Closing it leaves accepted jobs with the services. |
| Orchestrator | Saved definitions, reviewed plans, approval checks, reservations, dispatch, recovery, verified history and reports. |
| FIREBIRD endpoint | Local work on the left. It can supply a file, verify an incoming copy or apply an approved removal. |
| AEGIS endpoint | Local work on the right, with the same responsibilities. Direction determines which worker receives each change. |

<!-- figure:roles -->

### Trace a copy

1. The Orchestrator checks the reviewed revision, safety findings, physical paths and space. It reserves the required resources and sends authorized work to both endpoints.
2. The source stages a file on the destination volume. It uses an approved preparation checksum when available or hashes the file while staging. The source publishes evidence for the completed, closed stage.
3. The receiver checks the staged bytes against that evidence. It rechecks the approved destination before putting the verified file into place. A mismatch prevents that finalization.
4. The Orchestrator reconciles item results and records the outcome. A successful two-way settlement publishes a verified baseline for the next comparison.

> **Check the report as well as the copy.** A 100% transfer can still be awaiting verification or finalization. Previously authorized endpoint work can continue while the control computer is unavailable.

A saved pair can send data in either direction through Review. Plan service access and staging space for both directions, even when the usual job runs one way.

## Verify and install the kit

Use a Windows x64 acceptance kit from the release owner. Obtain its reference digest independently. Record the service host names, planned operator and release identity before running Setup. RC1 kits can share a version string and still contain different binaries.

### Check the download

Get the RC1 executable and its SHA-256 digest from the kit supplier. This check catches a wrong or damaged download before different binaries reach the two PCs. Open 64-bit PowerShell in a folder containing exactly one setup executable and its matching `.exe.sha256` file.

```powershell
$kit = @(Get-ChildItem -File 'AegisSync-Acceptance-*.exe')
if ($kit.Count -ne 1) { throw 'Select exactly one kit.' }
$file = $kit[0].FullName
$expected = (Get-Content -LiteralPath "$file.sha256" -Raw).Trim()
$actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
if ($actual -ne ($expected -split '\s+')[0]) { throw 'Hash mismatch' }
$actual
```

Compare the printed hash with a trusted digest from the supplier before using the executable. Copy the same verified kit to the other PC and check it there too. The kit includes its runtime.

### Select the components

1. **On FIREBIRD**, run Setup as administrator. Choose **Custom selection** and tick **AegisSync desktop app**, **AegisSync command-line tool**, **Orchestrator service files** and **FIREBIRD endpoint service files**. The **Control machine** preset includes the first three. Adding the endpoint lets this PC work with the left folder.
2. **On AEGIS**, run the same Setup as administrator. Choose **AEGIS endpoint**. Each selection puts the binaries in place. You’ll register the services once you have working paths and identities.
3. **On both PCs**, run the following. Record `version` and `buildId`. A build ID distinguishes two kits even if both show the same version. Both values should match across the two PCs.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
Get-Content .\build-info.json -Raw | ConvertFrom-Json |
    Select-Object version, buildId, sourceRevision, runtime, guideEdition
```

The installed `docs` folder contains the guides bundled when the kit was built. Check the guide edition in the manifest. An older kit can carry an earlier revision of the same guide.

## Prepare accounts and storage

### Give each service a Windows identity

Windows runs each service under its own account. The Orchestrator reads and queues work across both PCs. Each endpoint works on its own files and reaches the other PC’s staging and proof folders. Your interactive account opening a folder in Explorer demonstrates only your own access.

| Account or group in the example | Use it for |
| --- | --- |
| `LAB\svcSyncControl` | The Orchestrator service on FIREBIRD |
| `LAB\svcSyncLeft` | The FIREBIRD endpoint service |
| `LAB\svcSyncRight` | The AEGIS endpoint service |
| `LAB\SyncOperators` | Users who may open AegisSync and approve or manage jobs on FIREBIRD |

Provision three distinct service accounts with **Log on as a service** on the machines where they run. Keep the operator group separate. In a managed environment, have the Windows administrator set the right through the applicable policy. A deny right takes precedence if it also applies. [Microsoft’s service logon policy](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/log-on-as-a-service)

### Give each kind of file its own place

On FIREBIRD, create `C:\SyncControl` with four dedicated folders called `Submit`, `Jobs`, `Profiles` and `Scratch`. These hold the queue, run history, saved jobs and preparation files. The Orchestrator uses them to recover and explain what happened.

| Purpose | On FIREBIRD | On AEGIS |
| --- | --- | --- |
| Empty practice folder | `D:\SyncData\Left` | `E:\SyncData\Right` |
| Temporary space for incoming copies | `D:\SyncData\Stage` | `E:\SyncData\Stage` |
| Private work exchange, or spool | `D:\SyncWork\Spool` | `E:\SyncWork\Spool` |

On each PC, share the local `SyncData` and `SyncWork` directories under those names. Use Windows folder **Properties → Sharing** to set sharing and **Security** to set folder permissions. The Windows administrator may provision these centrally. In each spool, create `incoming`, `working`, `completed`, `failed` and `control`. Both PCs need their own spool.

The sender writes an incoming copy to Stage. The receiver verifies it there before moving it into its final folder on the same volume. Select only **Left** and **Right** in Jobs so the temporary copies stay outside the pair. Use direct paths without junctions or symbolic links.

> **Before registration.** Apply the [access matrix](#manage-permissions-and-settings) to both the share and local permissions. Check the spool’s control folder separately. Verify that every mapped path identifies the intended local volume.

## Pair the roles and map one file

### Create the pairing secret once

The endpoints use pairing to recognize work approved by this Orchestrator. All three role files use the same `OrchestratorId`, `KeyId` and `PairingKey`. The value in `PairingKey` is private. The key ID is a label you can compare when diagnosing an installation.

1. Make protected working copies of the templates from the installed `Roles` folder. Put `Firebird.json` and `Orchestrator.json` on FIREBIRD and `Aegis.json` on AEGIS. This guide uses `C:\PrivateSync` on each PC.
2. In a private PowerShell session on FIREBIRD, from the installation directory, run the command below. Place the full generated value, including `base64:`, in each private `PairingKey` field. Transfer it securely and keep a protected recovery copy. Keep the value out of tickets and screenshots.

```powershell
.\Cli\aegissync.exe pairing generate-key
```

### Follow one filename through the configuration

Imagine that the left endpoint sends `hello.txt` to the right. Trace the following names on paper before registering anything. If two rows identify different disks, correct the configuration before you run the job.

| Where you are looking | Example value | Why it matters |
| --- | --- | --- |
| Right side in Jobs | `\\AEGIS\SyncData\Right` | The operator and controller refer to the same network tree. |
| Right worker | `E:\SyncData\Right` | The receiving service checks this local path. |
| Sender’s staging map for aegis | `\\AEGIS\SyncData\Stage` | The left worker needs to write here. |
| Receiver’s staging map for aegis | `E:\SyncData\Stage` | This must be the same Stage directory on the receiving volume. |
| Exchange folder for aegis | `E:\SyncWork\Spool` | The work record travels separately from the photograph. |

Follow the reverse path on FIREBIRD as well. A valid forward path gives no assurance that the right account can stage on the left. Keep secret values out of the worksheet and change record.

## Configure all three roles

The same storage has a network name and a local name. The Orchestrator and job editor use `\\AEGIS\SyncData\Right`. The AEGIS endpoint works with `E:\SyncData\Right`. The mapping below tells the Orchestrator that these are two names for the same folder. The same idea applies to the two Stage folders.

Use the examples to fill in the private templates. Replace the hosts, accounts, drives and `REPLACE_ME`. The two example ID labels are both `acceptance`. JSON doubles each backslash. In the desktop app and PowerShell paths, use the ordinary Windows form.

### Orchestrator.json on FIREBIRD

```json
{
  "Role": "orchestrator",
  "OrchestratorId": "acceptance",
  "KeyId": "acceptance",
  "PairingKey": "REPLACE_ME",
  "HttpPort": 51428,
  "OperatorGroup": "LAB\\SyncOperators",
  "EndpointWriterPrincipals": {
    "firebird": "LAB\\svcSyncLeft",
    "aegis": "LAB\\svcSyncRight"
  },
  "SubmitFolder": "C:\\SyncControl\\Submit",
  "JobsRoot": "C:\\SyncControl\\Jobs",
  "ProfilesFolder": "C:\\SyncControl\\Profiles",
  "ScratchFolder": "C:\\SyncControl\\Scratch",
  "EndpointJobRoots": {
    "firebird": "\\\\FIREBIRD\\SyncWork\\Spool",
    "aegis": "\\\\AEGIS\\SyncWork\\Spool"
  },
  "EndpointPathMappings": [
    { "EndpointId": "firebird",
      "OrchestratorRoot": "\\\\FIREBIRD\\SyncData",
      "EndpointRoot": "D:\\SyncData" },
    { "EndpointId": "aegis",
      "OrchestratorRoot": "\\\\AEGIS\\SyncData",
      "EndpointRoot": "E:\\SyncData" }
  ],
  "DestinationStagingRoots": {
    "firebird": "\\\\FIREBIRD\\SyncData\\Stage",
    "aegis": "\\\\AEGIS\\SyncData\\Stage"
  }
}
```

Use `51428` for the installed Start shortcut. The setting is called `HttpPort`, but the desktop and managed CLI use a **local Windows named pipe**. You open the desktop on FIREBIRD. Endpoint work travels through the Windows shares.

## Configure the endpoint workers

### Firebird.json on FIREBIRD

```json
{
  "Role": "endpoint",
  "EndpointId": "firebird",
  "OrchestratorId": "acceptance",
  "KeyId": "acceptance",
  "PairingKey": "REPLACE_ME",
  "Jobs": "D:\\SyncWork\\Spool",
  "Allowlist": [
    "D:\\SyncData\\Left",
    "D:\\SyncData\\Stage",
    "\\\\AEGIS\\SyncData\\Stage"
  ],
  "DestinationStagingRoots": {
    "firebird": "D:\\SyncData\\Stage",
    "aegis": "\\\\AEGIS\\SyncData\\Stage"
  }
}
```

### Aegis.json on AEGIS

```json
{
  "Role": "endpoint",
  "EndpointId": "aegis",
  "OrchestratorId": "acceptance",
  "KeyId": "acceptance",
  "PairingKey": "REPLACE_ME",
  "Jobs": "E:\\SyncWork\\Spool",
  "Allowlist": [
    "E:\\SyncData\\Right",
    "E:\\SyncData\\Stage",
    "\\\\FIREBIRD\\SyncData\\Stage"
  ],
  "DestinationStagingRoots": {
    "firebird": "\\\\FIREBIRD\\SyncData\\Stage",
    "aegis": "E:\\SyncData\\Stage"
  }
}
```

Each endpoint uses a local path for its own Stage and a network path for its peer’s Stage. Compare all three maps before registration. Entries for the same recipient must lead to the same folder. These examples restrict allowed paths to the practice roots and staging. Plan any expansion of that scope before adding real folders.

## Register and start the services

Registration tells Windows which executable, settings and account to use. It validates the role file, then puts a protected copy in `%ProgramData%\AegisSync.Acceptance\<Role>\Config\service.json`. Windows registers the role for **manual** startup. The sibling `Logs` folder is where you look if the service starts and then stops.

### On FIREBIRD

Use elevated 64-bit PowerShell. Enter the matching account for each credential prompt, `LAB\svcSyncLeft` for Firebird and `LAB\svcSyncControl` for Orchestrator.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
.\Configure-Service.ps1 -Role Firebird `
    -ConfigurationPath 'C:\PrivateSync\Firebird.json'
.\Configure-Service.ps1 -Role Orchestrator `
    -ConfigurationPath 'C:\PrivateSync\Orchestrator.json'
Start-Service AegisSync.Endpoint.Firebird
```

### On AEGIS

Use elevated 64-bit PowerShell. Enter `LAB\svcSyncRight` at the prompt.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
.\Configure-Service.ps1 -Role Aegis `
    -ConfigurationPath 'C:\PrivateSync\Aegis.json'
Start-Service AegisSync.Endpoint.Aegis
```

### Back on FIREBIRD

Check the FIREBIRD endpoint on FIREBIRD and the AEGIS endpoint on AEGIS with `Get-Service -Name 'AegisSync.Endpoint.*'`. Once both show **Running**, start the Orchestrator. The workers are then ready to take requests when it begins polling.

```powershell
Start-Service AegisSync.Orchestrator
Get-Service -Name 'AegisSync.*' | Select-Object Name, Status, StartType
```

If registration refuses a file, check the message before retrying. If a protected configuration already exists, preserve it and inspect it while the service is stopped. When registering again with that configuration, omit `-ConfigurationPath`. See [Troubleshoot installation and startup](AegisSync-AdministratorsGuide.md#troubleshoot-installation-and-startup).

> **After startup.** Use the operator identity for the [activity check](#start-the-day-and-check-activity) and compare the [runtime paths](#check-the-endpoint-paths) with this installation. A successful console exercise alone cannot establish that the registered accounts can complete a transfer.

## Accept a new deployment

<!-- figure:proof -->

Use the actual service and operator accounts. A comparison from an administrator’s Explorer window can succeed even when a worker will fail.

### Collect the evidence

1. **Check the build on both hosts.** Compare `build-info.json`. Confirm the role is registered with the intended Windows account, the private configuration is in place and the service starts.
2. **Check the actual operator.** Sign in on the control machine as a member of the operator group. Check the local selector and a quiet **Idle** snapshot. Check the endpoint services on their own machines.
3. **Prove the two directions with disposable files.** Use the [forward and reverse practice runs](AegisSync-InstallationGuide.md#test-both-transfer-directions). Save each run ID, terminal report and independent file hash comparison.
4. **Exercise recovery on a disposable run.** Use [the restart rehearsal](#rehearse-a-restart-with-disposable-data). Preserve the reports and check the same run settles. For broader release acceptance, follow the [RC1 operator checks](../.agents/implementation-plans/completed/2026-12-18-whole-solution-remediation.md#final-user-test-instructions).
5. **Record the boundary of what was tested.** Note the accounts, shares, volumes and restart scenario. For a new real folder or reversed direction, check that path and permissions before asking the operator to approve it.

> **Use versioned backups for the data.** A verified mirror keeps selected folders aligned. An approved removal or overwrite can also remove the last reachable copy of an earlier version.

### Keep a commissioning record

| Record | Minimum evidence |
| --- | --- |
| Host pair and kit | Both computer names, build IDs, roles, paths and service identities. |
| Operator and exercise | Operator group, date in UTC, test directories, forward and reverse run IDs. |
| Recovery | Role restarted, last phase observed, final status and independent hash check. |
| Release decision | Owner, unresolved issues and the folders actually covered by the exercise. |

## Prove the path in both directions

Use two new practice folders and the same operator account used for the activity check. Keep an untouched source copy elsewhere. Open **Start → AegisSync Acceptance → AegisSync** on the controller.

1. Put `hello.txt` on the left only. In **Jobs → Add job**, create `Practice copy` with your two network paths and **Mirror left to right**. Save it. Choose **Run** and check for one new file, no overwrites and no removals. Approve only that plan in Review.
2. Check for one finalized file and zero verification failures in the terminal report. Record the run ID. Put `extra.txt` on the right only. Prepare the same job again.
3. The default mirror proposes removing `extra.txt`. Select that file and choose **Mirror right to left**. Expect one copy to the left and zero removals. Approve only that result. Keep the second report and ID.

### Check the files from both sides

Use an account with permission to read both practice shares. This independent check compares the contents at their final paths. Run it for `hello.txt` and again for `extra.txt`. Substitute your own host and share names.

```powershell
$name = 'hello.txt'
$left = Join-Path '\\FIREBIRD\SyncData\Left' $name
$right = Join-Path '\\AEGIS\SyncData\Right' $name
$leftHash = (Get-FileHash -LiteralPath $left -Algorithm SHA256 -ErrorAction Stop).Hash
$rightHash = (Get-FileHash -LiteralPath $right -Algorithm SHA256 -ErrorAction Stop).Hash
if ($leftHash -ne $rightHash) { throw "$name differs between the two PCs." }
"Matching copies of $name"
```

> **Pass criteria.** Both final reports identify the expected receiver. Each records one finalized copy and no failures. Both file comparisons match. A new comparison proposes no further changes. Record the observed results separately for each direction.

## Start the day and check activity

After a reboot, check the services on the hosts where they are registered. The acceptance installer uses manual startup. Start both endpoints first and the Orchestrator last. Compare the installed `build-info.json` on all hosts before taking submissions.

```powershell
Get-Service -Name 'AegisSync.*' | Select-Object Name, Status, StartType
```

### Check from the control machine

Use an authorized operator account. Keep this PowerShell window open for the later commands. Change the selector if you changed `HttpPort` in the Orchestrator settings.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
$selector = 'aegissync://localhost:51428'
$cli = '.\Cli\aegissync.exe'
& $cli maintenance check --orchestrator-url $selector --format json
$LASTEXITCODE
```

| Result | Operator response |
| --- | --- |
| **Idle** / 0 | No active work was observed. Confirm final reports and coordinate with other operators before maintenance. |
| **Busy** / 2 | Inspect job and preparation IDs, accepted submissions and scheduler activity. An accepted run can appear in more than one count during handover. |
| **Attention** / 2 | Check recovery, current polling, spools, unreadable records and submissions awaiting a receipt. Recheck after resolving the cause. |
| Request failed / 1 | Verify the Orchestrator, selector, group membership and installed build. Activity is unknown. |

### Interpret the evidence

A reachable spool means the service can see an exchange directory. Check Windows Services and the endpoint logs for actual worker activity. The submission and observation counters track queue processing and progress checks. They do not measure simultaneous file transfers.

An operator can act on jobs started by another operator. Agree who will submit or control a run. A maintenance check does not reserve a quiet period.

## Run a job and hand off its result

For a routine archive update, agree who will manage the run, then check the build, role status and maintenance snapshot. Open the saved job from **Jobs**. **Run** starts preparation with Fast comparison. **Run with deep verify** compares contents for same-size files at the same path. Either opens Review. In both cases each transferred file still goes through verification on the receiving PC.

1. In Review, clear filters and check the prepared pairs against the saved pairs you meant to use. Check warnings, directions, receiving volumes and all overwrites and removals. Inspect an omitted pair before approving a partial plan. Resolve two-way differences before approving the included actions.
2. Choose **Run** in Review when the plan matches the work you intend. Note the run ID. For more than one pair, record the group and the affected child run IDs.
3. During execution, look at file states and verification as well as the copy bar. A locked file may wait while other files in the job continue. The Orchestrator admits one active job at a time. A paused or disconnected run may still hold its workspace.
4. In Jobs, open the original run’s **Review plan** and **More → Open report**. Compare the included actions with finalized work, intentional skips, failures and verification failures. Hand off unresolved rows with the run ID and the affected side. **Run again** prepares a new plan using current saved settings.

![The RC1 Run details pane shows one finalized practice file, no failures, the run ID and the report menu.](screenshots/1.0-rc1/run-details.png)

## Hand over an exception

### Example of an intentional exception

An operator mirrors from the editing PC to the archive. Review finds a right-only file that they want to keep. They choose **Skip**, confirm the removal is excluded, and approve only the remaining work. Record the skip as an operator decision. The next comparison can propose the removal again. If the file should stay outside the mirror on every run, narrow the folder pair or move the file to the archive-only collection after preserving a backup.

![In this RC1 Review, the right-only file is skipped and excluded. The summary distinguishes skipped work from a failed transfer.](screenshots/1.0-rc1/review-skip.png)

### Example of an incomplete result

Suppose a report shows 12 planned actions, 10 finalized copies, one intentional skip and one failed verification. The totals reconcile, but the destination is missing a verified update. Keep the original report, the failed item’s evidence and any previous version. Ask the owner to confirm the source before preparing more work.

### Handover checklist

| Include | Example |
| --- | --- |
| Ownership | Operator, contact for the data, control PC and time in UTC. |
| Scope | Build ID, job, group or child ID, pair, source and receiver. |
| Result | Terminal status, finalized items, approved skips, failures and mismatches. |
| Next decision | Who will examine the failed item, when to recheck, and whether submissions remain on hold. |

## Manage permissions and settings

Each registered role reads `Config\service.json` beneath its own directory in `%ProgramData%\AegisSync.Acceptance`. The role directory is `Orchestrator`, `Firebird` or `Aegis`. Use the installed protected copy when diagnosing a live deployment. The Orchestrator can update its configuration when an authorized operator saves runtime settings. The endpoint accounts read their configuration and write their own logs.

### Audit access by identity and location

For a domain installation, check the share permissions and the effective Windows folder permissions for the service’s domain account. For example, FIREBIRD can see `\\AEGIS\SyncData` as an administrator while `LAB\svcSyncLeft` lacks access to Stage. The reverse can also occur if the right service can receive a file locally but cannot read the left service’s source proof. Prove both directions with the real services.

| Where | Check |
| --- | --- |
| Dedicated control roots | The Orchestrator account owns operational writes. Check the owner and inherited writers on Submit, Jobs, Profiles and Scratch. |
| Each spool and `working` | Only the Orchestrator and that spool’s worker have the required write access. The peer receiver can read the corresponding source proof. |
| Spool `control` | The Orchestrator can write. The worker can read. Remove inherited writes from other service identities through the site’s permission procedure. |
| Stage on each receiving volume | The remote sender has write access through the share. The receiver can verify and move the staged file using the local path. Check available bytes on the physical receiving volume. |
| Synchronized tree | The local worker can scan and apply approved changes. The Orchestrator can inspect the roots and receiver capacity. Keep spools, staging, scratch and backups outside the selected trees. |
| Operator group | Authorized members use the named pipe. Published reports can be opened in the desktop. **Open report folder** requires the caller’s Windows filesystem access. |

If restricted-path mode is enabled, include the required local roots and staging paths in the correct endpoint’s private allowlist. Keep the scope tied to the folders you intend to synchronize. Windows permissions and work authorization still apply. The effective account also needs the Windows service logon right on its own host. [Microsoft’s service logon policy](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/log-on-as-a-service)

### When paths or identities change

1. Coordinate a maintenance window, settle current work and preserve the old settings. Stop the affected services before editing protected files. Never change pairing or path mappings while a job still needs the old routing.
2. Verify the three distinct service identities, operator group and endpoint writer assignments. Check share access, directory ownership and inherited write permissions. A shared workstation checks both spool owners and writers.
3. Trace the same test file from its operator-visible network path to its endpoint-local path. Check both staging maps, peer proof access and any restricted roots. A receiver must stage and finalize on the same volume.
4. Start endpoints first. Check activity, prepare a fresh Review and test both directions using disposable files. Do not reuse approvals made under different mappings.

## Check the endpoint paths

In the gear menu choose **Runtime details** and select **Refresh**. Check **Orchestrator service** for the selector, version and configured roots. Under **Endpoint**, compare both spool paths and the key ID with the deployment record. The screenshot uses isolated RC1 console roles and a temporary selector. On the two-PC installation you should see your actual network paths for the spools.

![RC1 Runtime details shows service status, configured paths and the two distinct spools. The selector and paths belong to a disposable local exercise.](screenshots/1.0-rc1/runtime-details.png)

Treat the displayed paths and launch commands as private. Share only the fields needed to identify the problem.

## Tune the safety review

Open the gear menu and choose **Configuration**. Record existing values before changing them. Use **Save** and reopen the settings to confirm. If someone else saved first, reload and reconcile the settings.

The top of **Configuration** contains the safety findings and free-space settings. Farther down are the recovery window, waits and completion sounds. **Reset to default** fills the controls. Use **Save** when you intend to apply the values.

| Setting | Default and interpretation |
| --- | --- |
| Overwrite wave | At least 20 included actions, with 80% or more overwrites. |
| Large overwrite data | 1,024 GB using the application's binary units. |
| New-extension wave | At least 50 new files, with 80% or more using one extension. |
| Same-size overwrite wave | At least 50 overwrites, with 80% or more having unchanged size. |
| Free-space buffer | 1 MB beyond required space. Zero removes the extra cushion. Space checks still run. |

> **Investigate an unexpected warning before adjusting thresholds.** Zero can disable a wave or volume check. The final Run in Review can authorize the displayed findings. Verify the changed files and affected receiver first.

### Example of a large import

A fresh batch of hundreds of JPEGs can trigger a new-extension wave. Check the expected number of JPEGs, the source folder and the receiving drive. Read the other findings independently. A large import can be expected while a nearby removal or overwrite is still a mistake. Preserve the plan if the changes are unexplained and ask the data owner before approving.

### Example of an overwrite wave

A plan includes 25 changes, 21 of them overwrites. That is 84%, above the default threshold. Compare the affected extensions, paths and source dates with the work the owner expected. If yesterday’s exports suddenly replace the original camera files, stop and verify the selected folder and direction.

## Set recovery and waits for new work

The default **Automatic recovery** limit is 24 hours per interruption. A new approved job captures the current settings. An existing job keeps its approved limits after the desktop closes or a service restarts. Zero disables automatic recovery. Real work progress can end one interruption and allow a later interruption to have its own window. A restart, a failed retry or a poll gives the old interruption no extra time. An acknowledged operator pause is handled separately.

| Control | Default | What to look for |
| --- | ---: | --- |
| Locked file | 10 minutes | The worker can retry a blocked file while other files proceed. An expired file action cannot be resumed by closing the locking app later. |
| Transfer proof or rename record | 2 minutes | Controls the wait for evidence. A report that cannot confirm a transfer deserves investigation before new work. |
| Job record | 2 minutes | Applies to a job record temporarily in use. |
| Preparation pickup | 5 minutes | Applies while an endpoint has yet to pick up preparation. Check worker status when an accessible spool remains unserved. |
| Show stalled endpoint after | 2 minutes | Controls when Jobs shows the elapsed wait. It does not stop work. |

![The RC1 Configuration window shows the 24-hour recovery window, waits in minutes and the completion sound setting.](screenshots/1.0-rc1/configuration.png)

If a run cannot recover automatically, read the original terminal or recovery state first. Preserve uncertain work and resolve it through the existing run before preparing a new Review. See [Respond to interrupted work](#respond-to-interrupted-work).

## Find the right evidence

In **Jobs**, select the original run by time. **Review plan** shows the approved snapshot. Choose **More → Open report** and select a pair if prompted. **Open report folder** opens the shared folder for a multi-pair launch or the reports directory for a single pair.

### On the control machine

| Location | What to preserve |
| --- | --- |
| `ProfilesFolder` | Named job files and `performance\<profileId>.performance.json`. Timing history helps estimates. It cannot prove a successful copy. |
| `JobsRoot\<runId>` | For one pair, keep `job.json`, `plan.json`, `action-events.jsonl`, `current-state.json`, dispatch records and both files in `reports`. |
| `JobsRoot\_groups\<groupId>` | Keep the entire folder. `group.json` lists pairs in submission order. Each subfolder such as `pair-001` contains the same evidence as a single run. |
| `JobsRoot\_two-way` | Captured reviews, verified generations and their current pointers. Preserve the whole store with job history. |
| `JobsRoot\_groups` | Admission receipts and `.failed-submissions` history. |
| `SubmitFolder` | Queue entries, receipts and `failed-submissions\<runId>\failure.json` with the retained claim when applicable. |
| `ScratchFolder` | Preparation tasks, scans, manifests and review material. A pending submission can still depend on this data. |

### On each endpoint

In the configured `Jobs` spool, check `incoming` for queued work, `working` for claims, progress, activity, per-item state and source proofs, and `control` for control requests. Terminal records include `completed\<operationId>\result.json` and `failed\<operationId>\failure.json`. A failed transfer can also retain `payload.aegissync-failed`.

Each installed role keeps its own `Logs` folder beside `Config`. Copy relevant logs promptly. Rotation occurs around 10 MiB and older logs can expire after 24 hours.

> **Protect the evidence.** Keep the originals private. For support, record UTC times, roles, build ID, run IDs and redacted errors. Remove pairing keys, credentials, private paths and identifying filenames from shared copies. Treat downloaded reports as private data too.

## Verify results independently

A run may finish with deliberate skips. A safety failure, a mismatch or cancellation deserves separate investigation. Compare the reviewed action count, finalized changes and exceptions across the whole run and each pair.

### Inspect a recorded run

An administrator with direct read access can substitute the configured jobs root and the run ID below. For a multi-pair launch, use the child run ID from `group.json` or the pair's report. Operators without file access can open published reports through the desktop.

```powershell
$jobs = 'C:\SyncControl\Jobs'
$id = Read-Host 'Run ID from Jobs'
& $cli status --job $id --jobs-root $jobs
& $cli report --job $id --jobs-root $jobs --format json
```

An interim report describes events observed so far. For final acceptance, check the published terminal status, completion revision, job ID, per-file outcomes and any two-way baseline generation. If the published report cannot be validated, preserve the records and investigate.

### Run a separate read-only comparison

Use an authorized account that can read both trees directly. Specify an existing profile file and a new report directory outside both trees. The following example prompts for the profile path and gives the output directory a unique name.

```powershell
$profileFile = Read-Host 'Full path to the saved profile JSON'
$out = Join-Path $env:LOCALAPPDATA ("SyncAudit-" + [guid]::NewGuid())
& $cli verify --profile $profileFile --mode deep-all --out $out
$LASTEXITCODE
```

This command reads every listed pair and writes `deep-verification.md` and `deep-verification.json`. Equal-size counterparts are hashed. Missing files and different sizes are reported directly. Exit 0 means no reported problems, 2 means differences or problems, and 1 can indicate invalid input. Check errors and confirm the reports were created.

The audit does not repair files or advance a managed baseline. The desktop's **Run with deep verify** prepares a normal job that can change files after approval. Use desktop Review for managed removals and two-way changes.

## Troubleshoot installation and startup

Work from the first check that failed. A role missing from Windows Services has a different remedy from one that runs but cannot reach its spool.

| Observation | Check first | What success looks like |
| --- | --- | --- |
| Setup says a role is registered | Identify the role and its current work. Follow the [upgrade procedure](#upgrade-or-remove-an-installed-deployment) after all work settles. | Windows lists no registered AegisSync role on that host before replacing binaries. |
| Registration rejects the config | Check that the component is installed, Role and EndpointId match, paths are absolute and direct, and the pairing fields are filled. A preserved config is edited separately while stopped. | The script registers the exact intended service with **Manual** startup. |
| Service fails to start or immediately stops | Check Service Control Manager events, the role log, account name, password and **Log on as a service**. Compare the installed config with your expected settings. | Windows reports **Running** and the role log shows successful startup. |
| App cannot connect on FIREBIRD | Check Orchestrator service, local selector and operator group. If membership changed, use a fresh Windows sign-in. Test with the same operator as the app. | **Runtime details** is **ok** and the maintenance snapshot is returned. |
| Orchestrator connects but an endpoint is unavailable | Check that worker on its own PC. Compare spool root, name resolution, share and Windows folder access. An operator’s Explorer session can have different credentials. | The worker is running, both spools are reachable, and a disposable transfer completes. |
| Unauthorized or rejected endpoint work | Compare endpoint ID, Orchestrator ID and key ID. Inspect the protected key settings privately and check build IDs. Check the allowlist when logs identify a disallowed path. | The endpoint takes fresh, approved work under the intended identities. Keep evidence of the original rejection. |

## Trace a startup or access failure

On the PC that owns the service, use an authorized PowerShell session to find the process identity and recent Windows service errors. Restrict this output when forwarding diagnostics.

```powershell
Get-CimInstance Win32_Service -Filter "Name LIKE 'AegisSync%'" |
    Select-Object Name, StartName, State, StartMode
Get-WinEvent -FilterHashtable @{
    LogName = 'System'
    ProviderName = 'Service Control Manager'
    StartTime = (Get-Date).AddHours(-2)
} -MaxEvents 40 |
    Where-Object { $_.Message -match 'AegisSync' } |
    Select-Object TimeCreated, Id, Message
```

Compare event times with the matching role log in `%ProgramData%\AegisSync.Acceptance\<Role>\Logs`. An empty event selection means no matching event in this sample. Look in **Event Viewer → Windows Logs → System** and widen the time window if necessary. [Microsoft’s Get-WinEvent reference](https://learn.microsoft.com/powershell/module/microsoft.powershell.diagnostics/get-winevent)

### Example of a one-direction failure

The copy from FIREBIRD to AEGIS succeeds. The reverse waits. On the reverse run AEGIS is the sender and FIREBIRD is the receiver. Confirm AEGIS can write to `\\FIREBIRD\SyncData\Stage` and the FIREBIRD receiver can read AEGIS’s proof in `\\AEGIS\SyncWork\Spool\working`. Compare the mapped destination and free space on FIREBIRD. Diagnose the existing run before changing permissions or trying a fresh copy.

### Isolate the failing boundary

| Observation | Investigate next |
| --- | --- |
| The controller never sees the operator’s request. | Check the local channel and the signed-in operator. Keep an existing approval window open while you establish whether the request arrived. |
| A request reaches the spool but stays in incoming. | Check the registered worker, the path it polls and its own account’s access. A visible share proves only that your account can reach it. |
| A stage exists but verification is waiting. | Check the matching source proof, receiver access and original operation ID. A stage can still be open. Leave it under worker control. |

## Respond to interrupted work

Ask operators to hold new submissions. Record the original IDs, build, time, affected side and last visible file state. Inspect both endpoint logs and the original job before deciding whether a restart is necessary.

| Observation | Response |
| --- | --- |
| UI disconnected just after approval | Reconnect and look for the run, accepted submission and group receipt. Confirm its status before trying again. |
| Source stopped mid-copy | Restore access to the original source and stage. Restart the affected service. An interrupted file may transfer again from the beginning. |
| Receiver stopped while committing | Preserve the stage, prior version, destination and finalization records together. Let the original worker reconcile them. |
| Proof missing for a running job | Preserve both spools and the job folder. Reservations can block other work. Recover the matching original evidence before reconciliation. |
| Submission rejected before a job existed | Look for the failure record and retained queue claim. Check the jobs store's failure history. Resolve the cause and review a fresh plan when appropriate. |

### Recover the original run

1. Re-establish the same storage, permissions, endpoint identities and pairing. A reachable drive containing a missing folder can mean deletion. An unavailable drive requires investigation.
2. Start the affected role if stopped. For a complete outage, bring both endpoints back before the Orchestrator. Recheck the original run and each child's ID.
3. Confirm that completed actions remain complete. Compare hashes and check both reports. A two-way run that failed or was cancelled should leave its previous verified baseline available.

**Pause** preserves work and can survive a restart. **Resume** continues that job. **Cancel** requests a stop and can take time to reach both endpoints. A commit already in progress may finish. Retryable item errors have up to three attempts. A service interruption alone does not consume an attempt.

> **Avoid duplicate work.** Run again prepares a new plan. Never rename an active claim, manually promote a stage or clear old-looking records to force a retry. Elapsed time alone cannot establish that a worker stopped.

## Rehearse a restart with disposable data

Use a test pair and a file large enough to observe during copy. Confirm the receiving volume has enough space. Choose a maintenance window where no real pair can be affected.

1. Prepare and approve a run that copies only the planned disposable data. Record its ID and both endpoint roles. Keep the source files present on disk.
2. From elevated PowerShell on the test receiver, restart only that role at the intended phase. For a left-to-right run, an example is `Restart-Service -Name 'AegisSync.Endpoint.Aegis'` on AEGIS. Verify **Running** afterward. The original job can keep working on other files while a role or individual item is being recovered.
3. On the control PC, reopen the same run. Check whether the transferred file resumes its recorded phase or starts its transfer again. Previously completed actions stay complete. A verified result already published can settle without another transfer.
4. Check the terminal report, hashes in the destination and absence of unexpected overwrites or removals. Save the original ID, the time of the restart and the logs from both endpoints. Repeat in the other direction or with the source service only if those cases are in your acceptance scope.

Stop the exercise and preserve evidence if the same run remains uncertain, a physical path has changed, original dispatch evidence is missing, or an endpoint reports conflicting results. The [RC1 acceptance checklist](../.agents/implementation-plans/completed/2026-12-18-whole-solution-remediation.md#final-user-test-instructions) covers additional cases.

### Write down what survived

For a useful restart record, capture the same run ID before and after the interruption. Note the last row completed, the first row to move again and whether the same file restarted. Record what you actually observed. A service that restarted after a small transfer had already finished cannot demonstrate interrupted-copy recovery.

### Example of a lost approval reply

You clicked **Run**, then the desktop lost the reply. The Orchestrator might already have accepted the plan. If the original Review window remains open and the service is back, use **Run** in that same window to retry the same request. If the window closed, check Jobs for the original run before preparing anything new. Match the group receipt or job and its pair reports. Escalate a genuinely unknown outcome with the queue and scratch intact.

## Recover a file or investigate a failure

First stop new runs for the affected pair. Establish whether the job is still active. Take protected copies of the relevant evidence and any surviving versions. Work from the recorded receiving side, which can differ from the saved job direction.

### Restore a removal

1. Find the action in the final report. Record its original destination, holding path, disposal outcome and expected checksum. Check which Windows account ran the receiving service.
2. For a recycled file, arrange authorized recovery from that account's Recycle Bin. Windows restores it to the recorded holding location. Do not assume that it has returned to the synchronized folder.
3. Check the recovered content in an isolated location. Compare its hash with trusted evidence. If a replacement now occupies the original path, preserve both and ask the owner which version to use.
4. Once outstanding work has settled, restore the chosen version to the intended folder under change control. Prepare a new Review. If the other side is absent, choose copy-back or Skip to avoid repeating the removal.

For permanent removal, restore from an independent backup. An approved empty directory can be removed directly. Recovery of its contents depends on the individual file outcomes.

### Diagnose other failures

| Symptom | Safe next action |
| --- | --- |
| Hash mismatch | Record the expected and actual checksums and retained payload location. Investigate storage and the source. Never install a failed payload as a shortcut. |
| File changed after Review | Preserve current contents and obtain a fresh comparison. A previously approved overwrite may now target different data. |
| Insufficient space | Check the actual receiving volume, the staging volume, reserved jobs and free-space buffer. Allow room for the previous destination during replacement. |
| Progress appears stationary | Check the active phase, disk activity, worker logs and control acknowledgements. Verification may continue after copying reaches 100%. |

Escalate ambiguous outcomes with the original evidence intact. Avoid changing permissions or discarding recovery files solely to remove an error message.

## When two-way history or a root is in doubt

A two-way baseline is the last verified common starting point for the pair. If a folder disappears, first decide whether the registered storage is available and the root is the same one as before. A disconnected disk or failed share does not establish a deletion. When the drive returns, refresh and check the pair before approving. If a file was deleted on one side and edited on the other, preserve both surviving versions and decide explicitly how to proceed.

![In RC1 Review, question marks on notes.txt flag a difference that needs an operator decision.](screenshots/1.0-rc1/review-conflict.png)

A failed or cancelled run can leave changes that already finished. Check the terminal report and the recorded verified generation. Preserve the history while you decide what to reconcile. Creating a fresh profile or clearing Jobs to get past a conflict can lose the history that explains it.

### Example of a missing album

A mapped photo volume disappeared during preparation. The operator sees an empty share after someone recreated its folder. Compare the volume and registered paths with the original deployment before trusting the empty folder. Restore access to the original tree and prepare a fresh Review after old work settles. Do not remove and recreate the saved pair to make the warning disappear.

On the correct reachable volume, a real root deletion can propose removals on the other side. Review each survivor. Preserve backup copies before choosing copy-back or removal. Keep the original pair identity so the next verified result belongs to the correct history.

## Diagnose a batch that seems stuck

An operator reports a wait on `A\raw.tif`, yet `B\notes.txt` has arrived. Check the operation, item and receiver before calling the whole job stalled. On RC1, independent rows can finish while an affected file waits for storage.

| Observation | Evidence to compare | Operator action |
| --- | --- | --- |
| One path is unavailable | The item reports `WaitingForStorage` with `retryAfterUtc`. Look for its matching source or destination record. | Restore access to the same disk. Watch that row and the other completed rows separately. |
| A file is in use | First lock time, waiting path and any named application. | Ask the editor to save and close normally. A restart or late Resume cannot renew the deadline. |
| The Mirror source is inaccessible | Source check, service identity, share and local directory. | A permanent failure must stop ordinary Mirror before receiver dispatch. Correct access and review a new plan after settlement. |
| Finalization is uncertain | Existing intent, verified stage, previous and current destination identities. | Preserve the complete set. Let the original worker reconcile it before any replacement is considered. |

### What to record in a support ticket

For example, “10:04 UTC, FIREBIRD to AEGIS. Pair 1. One item waiting for the right volume, two other items finalized. AEGIS service running. Original run still active. Last confirmed update 10:06 UTC.” Add the actual run and operation IDs, build ID, impact and actions already taken. Keep sensitive paths and unredacted logs in the protected incident record.

> **Escalate immediately** if a destination identity has changed, records disagree about a rename or the previous owner cannot be identified. Repeated retries can destroy the evidence needed to decide what happened.

## Back up the service state

Keep independent, tested backups of both data trees. For service recovery, also protect role settings and keys, account and permission records, job definitions, jobs and baselines, spools, queue, scratch and any outstanding stages. Store the matching kit and its hash with your recovery records.

### Schedule a maintenance window

1. Coordinate a stop to new submissions. Let approved work settle. Use the following check from the control session.

```powershell
& $cli maintenance check --orchestrator-url $selector --wait-seconds 120
$LASTEXITCODE
```

2. If Busy persists or Attention appears, investigate first. A paused job can still hold reservations. Confirm that the last jobs have terminal reports and there is no unfinished endpoint work.
3. Stop the Orchestrator and then endpoints for a consistent offline backup. Preserve the related stores together. For upgrades follow the Installation Guide. Verify all roles after restarting.
4. Test recovery in isolation with disposable trees and no access to live spools or shares. Restore a consistent set, compare the recorded paths and identities and check the same run IDs and hashes. Never connect a restored clone to live work.

### Compare the restored run with the original

Select the original run in **Jobs**. Match the complete **Run id** to the backup record. In this example the run finalized one file. No action was skipped and no verification failed.

Use **Review plan** to inspect the saved actions and **More** to open the report. Use **Run again** only when you intend to prepare a new run. If a record is missing, keep the restored environment isolated until you can account for the difference.

### Restore check

| Compare | Evidence to retain |
| --- | --- |
| Role configuration | Correct build, service identity, selector, spool and volume on each isolated host. |
| Job history | The same group and pair IDs, plan, outcome, final reports and two-way generation. |
| Files | Independent hashes for a sample on each volume and a record of any missing versions. |

## Preview a deliberate cleanup

Use the control session from the daily checks. To inspect temporary preparation files, request a preview for the scratch area.

```powershell
& $cli maintenance preview --orchestrator-url $selector `
    --target WizardScratch --format json
```

Preview is read-only. You can also target `SubmitQueue`, `JobsRoot`, `EndpointJobsRoot`, `Profiles` or `DeepVerificationReports`. Omit the target to inspect all areas. Pre-existing folders without ownership evidence may be excluded or blocked.

### Read the list before clearing anything

Open **Clear setup** from the gear menu. Select the intended areas and choose **Refresh preview**. Inspect the **Area**, **Kind** and **Path** of every entry in the lower list. In this example the two entries are a scratch directory and its ownership marker.

![The RC1 read-only preview shows two scratch entries in an isolated practice setup. Close leaves both in place.](screenshots/1.0-rc1/cleanup-preview.png)

> **Clearing Jobs removes two-way history.** The next comparison needs a fresh baseline. Clearing Profiles removes saved definitions. Neither operation belongs in normal upgrade or incident recovery.

For a practice check, choose **Close**. For an authorized cleanup, use **Clear selected** only if the list is correct. If the scope changes, preview again. Check the outcome under `SubmitFolder\.aegissync-maintenance\cleanup` before repeating an interrupted cleanup.

## Upgrade or remove an installed deployment

Arrange the change with operators on both PCs. Confirm there is space and time to take a backup, verify a matching replacement kit and repeat the test copies. Read the release’s compatibility guidance before reusing saved service state. A newer binary may understand a state format an older one cannot.

### Stop work and preserve the current deployment

1. Stop new submissions. Check maintenance status, visible runs, terminal reports and both endpoint logs. Let approved work settle. A paused job can continue to own a destination.
2. Save the settings, private pairing recovery copy, ACL and account record, prior kit and its digest, profiles, job history and baseline store, spool and recovery evidence. Keep independent backups of the two data trees.
3. Close the desktop. Stop the Orchestrator first, then each endpoint. Take the consistent offline backup while the services are stopped.
4. If a run still has uncertain dispatch or recovery evidence, keep the deployment intact and account for that run before unregistering or replacing anything.

### Unregister the roles

Run these commands only after the workers and their storage have been accounted for. Use elevated 64-bit PowerShell. On FIREBIRD, after the stop and backup described above, unregister the two stopped roles.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
Get-Service -Name 'AegisSync.*' | Select-Object Name, Status
.\Configure-Service.ps1 -Role Orchestrator -Remove
.\Configure-Service.ps1 -Role Firebird -Remove
```

On AEGIS, verify the stopped state and unregister its role.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
Get-Service -Name 'AegisSync.*' | Select-Object Name, Status
.\Configure-Service.ps1 -Role Aegis -Remove
```

For the preceding stop step, use `Stop-Service -Name 'AegisSync.Orchestrator'` and then `Stop-Service -Name 'AegisSync.Endpoint.Firebird'` on FIREBIRD, and `Stop-Service -Name 'AegisSync.Endpoint.Aegis'` on AEGIS. Recheck that the relevant registrations are absent before running Setup or using Windows **Installed apps**.

## Replace, roll back, or uninstall

Decide which outcome you need before running Setup. All three paths assume the original work has settled, the offline backup is complete and the old services have been unregistered. Keep the two machines on a compatible build throughout the return to service.

| Change | Procedure and verification |
| --- | --- |
| Replace the kit | Install the same verified kit on both PCs. For compatible preserved configurations, re-register with the same accounts and omit `-ConfigurationPath`. Start endpoints first. Check build IDs, operator access, saved pair roots and a disposable copy in each direction. |
| Roll back | Use a matched prior kit and a compatible consistent backup. Preserve the newer state separately and test the restored combination in isolation. Keep pending work under its original authorities until it settles. |
| Remove the application | After unregistering, uninstall **AegisSync Acceptance** through Windows **Installed apps**. Preserve separate role settings, logs, jobs and sync data according to your retention requirements. Review any later deletion as a separate task. |

Before your first real run after an upgrade, check all saved pairs and proposed removals. A pair that an earlier build marked disabled can participate in current Review. A one-way job can propose deleting files that exist only on the receiver. Create a fresh Review after changing binaries, roles, paths or permissions.

### Return to service after replacement

1. Compare both installed build IDs with the change record. Check the effective service identities and the protected role configurations. Keep the earlier kit and backup available.
2. Start both endpoints and then the controller. Sign in as the regular operator. Check the selector, spools, local mappings and saved pair list.
3. Repeat the two disposable transfers. Compare each final hash and run ID. Confirm that the last verified two-way history still belongs to the expected pair.
4. Ask the owner to check the first real plan while it can still be closed safely. Record any new warnings and the final outcome in the change log.

> **Hold the change** if the old state cannot be read, a drive resolves differently or the verified history is missing. Preserve both generations and investigate before allowing another write.

## Keep a license and deployment record

RC1 is distributed with **AegisSync Community License 1.0** and **AegisSync Professional License 1.0**. Read the supplied `LICENSE` or open **About AegisSync** and **View license**. The following is an operational summary. Use the full terms and the accepted order for decisions about your deployment.

### Determine the use

- **Community** includes personal noncommercial use, qualifying nonprofit operations, education, evaluation and development. A business can evaluate the software. Depending on an evaluation for day-to-day operations or recovery is outside that permission.
- **Professional** covers qualifying paid production use outside the Community permissions. Retain the accepted order, acceptance of the terms, payment record and corresponding certificate. Receiving the files or generating a pairing key does not grant Professional rights.

### Count production assignments

Count each independently provisioned Professional endpoint instance once across the license holder's deployment. A Community-only endpoint consumes no paid place. A mixed-use endpoint counts once. The desktop, CLI and Orchestrator carry no endpoint fee.

| Example | Capacity used |
| --- | --- |
| Two Professional endpoints running 15 jobs | Two of the three base places. |
| Two Professional endpoints on one host | Two places. Changing direction or adding storage leaves the count unchanged. |
| One active and one standby Professional endpoint | Two places. Stopping a service temporarily does not retire it. |
| Four Professional instances across a deployment | Base plus one additional place. |

Keep a register of the holder, order, covered version, term, service instance, host, purpose, assignment date and retirement date. Before reassigning capacity, withdraw the old instance, settle or safely recover its work and prevent independent restart.

> **Capacity and connectivity are separate.** An RC1 Orchestrator uses the FIREBIRD and AEGIS roles. This version has no certificate import screen or automatic capacity tracking. Maintain the register separately. Scheduled submission is also outside this build.

For redistribution, consult Community sections 3 and 4 for source, notices and attribution requirements. Check the full terms before offering services or distributing a derivative.

---

Original project - [AegisSync](https://github.com/rmannstaedt/AegisSync), designed and developed by Franz Ruben Mannstaedt. Copyright (c) 2026 Franz Ruben Mannstaedt.

This guide accompanies AegisSync under the [Community and Professional licenses](../LICENSE). The full terms govern use and distribution.
