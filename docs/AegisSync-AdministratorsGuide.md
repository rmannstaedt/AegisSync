# AegisSync Administrator's Guide

**1.0 RC1** | Windows x64 | 19 December 2026

An operator says the archive stopped updating after the right PC restarted. Your first job is to find out what the existing run still owns, which files reached their final locations, and whether it is safe to continue. This guide takes you from a fresh deployment through those decisions, using the same two-PC example throughout.

- [Plan and install a deployment](#plan-and-install-a-deployment)
- [Know which service owns the work](#know-which-service-owns-the-work)
- [Start the day and check activity](#start-the-day-and-check-activity)
- [Run a job and hand off its result](#run-a-job-and-hand-off-its-result)
- [Manage permissions and settings](#manage-permissions-and-settings)
- [Tune the safety review](#tune-the-safety-review)
- [Find the right evidence](#find-the-right-evidence)
- [Verify results independently](#verify-results-independently)
- [Troubleshoot installation and startup](#troubleshoot-installation-and-startup)
- [Respond to interrupted work](#respond-to-interrupted-work)
- [Recover a file or investigate a failure](#recover-a-file-or-investigate-a-failure)
- [Back up the service state](#back-up-the-service-state)
- [Preview a deliberate cleanup](#preview-a-deliberate-cleanup)
- [Upgrade or remove an installed deployment](#upgrade-or-remove-an-installed-deployment)
- [Keep a license and deployment record](#keep-a-license-and-deployment-record)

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

### Accept a new deployment

1. **Check the build on both hosts.** Compare `build-info.json`. Confirm the role is registered with the intended Windows account, the private configuration is in place and the service starts.
2. **Check the actual operator.** Sign in on the control machine as a member of the operator group. Check the local selector and a quiet **Idle** snapshot. Check the endpoint services on their own machines.
3. **Prove the two directions with disposable files.** Use the [forward and reverse practice runs](AegisSync-InstallationGuide.md#test-both-transfer-directions). Save each run ID, terminal report and independent file hash comparison.
4. **Exercise recovery on a disposable run.** Use [the restart rehearsal](#rehearse-a-restart-with-disposable-data). Preserve the reports and check the same run settles. For broader release acceptance, follow the [RC1 operator checks](../.agents/implementation-plans/completed/2026-12-18-whole-solution-remediation.md#final-user-test-instructions).
5. **Record the boundary of what was tested.** Note the accounts, shares, volumes and restart scenario. For a new real folder or reversed direction, check that path and permissions before asking the operator to approve it.

> **Use versioned backups for the data.** A verified mirror keeps selected folders aligned. An approved removal or overwrite can also remove the last reachable copy of an earlier version.

## Know which service owns the work

In RC1 the desktop and command-line interface use a local Windows named pipe on the control machine for managed operations. The Orchestrator exchanges signed requests and results with two endpoint services through private folders called spools.

| Component | What it owns |
| --- | --- |
| Desktop | Job editing, Review, operator decisions, progress and report viewing. Closing it leaves accepted jobs with the services. |
| Orchestrator | Saved definitions, reviewed plans, approval checks, reservations, dispatch, recovery, verified history and reports. |
| FIREBIRD endpoint | Local work on the left. It can supply a file, verify an incoming copy or apply an approved removal. |
| AEGIS endpoint | Local work on the right, with the same responsibilities. Direction determines which worker receives each change. |

### Trace a copy

1. The Orchestrator checks the reviewed revision, safety findings, physical paths and space. It reserves the required resources and sends authorized work to both endpoints.
2. The source stages a file on the destination volume. It uses an approved preparation checksum when available or hashes the file while staging. The source publishes evidence for the completed, closed stage.
3. The receiver checks the staged bytes against that evidence. It rechecks the approved destination before putting the verified file into place. A mismatch prevents that finalization.
4. The Orchestrator reconciles item results and records the outcome. A successful two-way settlement publishes a verified baseline for the next comparison.

> **Check the report as well as the copy.** A 100% transfer can still be awaiting verification or finalization. Previously authorized endpoint work can continue while the control computer is unavailable.

A saved pair can send data in either direction through Review. Plan service access and staging space for both directions, even when the usual job runs one way.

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

### Example of an intentional exception

An operator mirrors from the editing PC to the archive. Review finds a right-only file that they want to keep. They choose **Skip**, confirm the removal is excluded, and approve only the remaining work. Record the skip as an operator decision. The next comparison can propose the removal again. If the file should stay outside the mirror on every run, narrow the folder pair or move the file to the archive-only collection after preserving a backup.

![In this RC1 Review, the right-only file is skipped and excluded. The summary distinguishes skipped work from a failed transfer.](screenshots/1.0-rc1/review-skip.png)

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

### Check the endpoint paths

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

### Set recovery and waits for new work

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

### Rehearse a restart with disposable data

Use a test pair and a file large enough to observe during copy. Confirm the receiving volume has enough space. Choose a maintenance window where no real pair can be affected.

1. Prepare and approve a run that copies only the planned disposable data. Record its ID and both endpoint roles. Keep the source files present on disk.
2. From elevated PowerShell on the test receiver, restart only that role at the intended phase. For a left-to-right run, an example is `Restart-Service -Name 'AegisSync.Endpoint.Aegis'` on AEGIS. Verify **Running** afterward. The original job can keep working on other files while a role or individual item is being recovered.
3. On the control PC, reopen the same run. Check whether the transferred file resumes its recorded phase or starts its transfer again. Previously completed actions stay complete. A verified result already published can settle without another transfer.
4. Check the terminal report, hashes in the destination and absence of unexpected overwrites or removals. Save the original ID, the time of the restart and the logs from both endpoints. Repeat in the other direction or with the source service only if those cases are in your acceptance scope.

Stop the exercise and preserve evidence if the same run remains uncertain, a physical path has changed, original dispatch evidence is missing, or an endpoint reports conflicting results. The [RC1 acceptance checklist](../.agents/implementation-plans/completed/2026-12-18-whole-solution-remediation.md#final-user-test-instructions) covers additional cases.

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

### When two-way history or a root is in doubt

A two-way baseline is the last verified common starting point for the pair. If a folder disappears, first decide whether the registered storage is available and the root is the same one as before. A disconnected disk or failed share does not establish a deletion. When the drive returns, refresh and check the pair before approving. If a file was deleted on one side and edited on the other, preserve both surviving versions and decide explicitly how to proceed.

![In RC1 Review, question marks on notes.txt flag a difference that needs an operator decision.](screenshots/1.0-rc1/review-conflict.png)

A failed or cancelled run can leave changes that already finished. Check the terminal report and the recorded verified generation. Preserve the history while you decide what to reconcile. Creating a fresh profile or clearing Jobs to get past a conflict can lose the history that explains it.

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

### Quiesce and preserve the current deployment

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

### Replace, roll back, or uninstall

| Change | Procedure and verification |
| --- | --- |
| Replace the kit | Install the same verified kit on both PCs. For compatible preserved configurations, re-register with the same accounts and omit `-ConfigurationPath`. Start endpoints first. Check build IDs, operator access, saved pair roots and a disposable copy in each direction. |
| Roll back | Use a matched prior kit and a compatible consistent backup. Preserve the newer state separately and test the restored combination in isolation. Keep pending work under its original authorities until it settles. |
| Remove the application | After unregistering, uninstall **AegisSync Acceptance** through Windows **Installed apps**. Preserve separate role settings, logs, jobs and sync data according to your retention requirements. Review any later deletion as a separate task. |

Before your first real run after an upgrade, check all saved pairs and proposed removals. A pair that an earlier build marked disabled can participate in current Review. A one-way job can propose deleting files that exist only on the receiver. Create a fresh Review after changing binaries, roles, paths or permissions.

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
