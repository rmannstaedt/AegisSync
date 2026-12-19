# AegisSync Administrator's Guide

**0.98 beta** | Windows x64 | 15 December 2026

Run the installed services, check a job's outcome, investigate interruptions and preserve the evidence needed for recovery. Use the Installation Guide for the initial Windows accounts, shares and JSON templates. The examples here assume the default installation directory and selector.

## Know which service owns the work

In this beta the desktop and command-line interface use a local Windows named pipe on the control machine for managed operations. The Orchestrator exchanges signed requests and results with two endpoint services through private folders called spools.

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

> **A finished copy is only one part of the operation.** Check the terminal run status and its reports. An unavailable control computer can leave previously authorized endpoint work running.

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

## Manage permissions and settings

Each registered role reads `Config\service.json` beneath its own directory in `%ProgramData%\AegisSync.Acceptance`. The role directory is `Orchestrator`, `Firebird` or `Aegis`. Use the installed protected copy when diagnosing a live deployment.

### When paths or identities change

1. Coordinate a maintenance window, settle current work and preserve the old settings. Stop the affected services before editing protected files. Never change pairing or path mappings while a job still needs the old routing.
2. Verify the three distinct service identities, operator group and endpoint writer assignments. Check share access, directory ownership and inherited write permissions. A shared workstation checks both spool owners and writers.
3. Trace the same test file from its operator-visible network path to its endpoint-local path. Check both staging maps, peer proof access and any restricted roots. A receiver must stage and finalize on the same volume.
4. Start endpoints first. Check activity, prepare a fresh Review and test both directions using disposable files. Do not reuse approvals made under different mappings.

### Check the endpoint paths

In the gear menu choose **Runtime details** and select **Refresh**. Scroll to **Endpoint** and check the root map against the two spools you provisioned. The local practice session below uses folders on H: for both spools. On separate machines the Orchestrator will usually show network paths.

![Each endpoint ID maps to its own work spool. The pairing key ID identifies the key without displaying its value.](screenshots/0.98-beta/endpoint-roots.png)

Treat the displayed paths and launch commands as private. Share only the fields needed to identify the problem.

## Tune the safety review

Open the gear menu and choose **Configuration**. Record existing values before changing them. Use **Save** and reopen the settings to confirm. If someone else saved first, reload and reconcile the settings.

![Reset to default fills in the default values. They take effect only after Save.](screenshots/0.98-beta/configuration.png)

| Setting | Default and interpretation |
| --- | --- |
| Overwrite wave | At least 20 included actions, with 80% or more overwrites. |
| Large overwrite data | 1,024 GB using the application's binary units. |
| New-extension wave | At least 50 new files, with 80% or more using one extension. |
| Same-size overwrite wave | At least 50 overwrites, with 80% or more having unchanged size. |
| Free-space buffer | 1 MB beyond required space. Zero removes the extra cushion. Space checks still run. |

> **Investigate an unexpected warning before adjusting thresholds.** Zero can disable a wave or volume check. The final Run in Review can authorize the displayed findings. Verify the changed files and affected receiver first.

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

![The run ID appears above the status. The counts below the progress bar distinguish finalized, skipped and failed actions.](screenshots/0.98-beta/run-details.png)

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

![The practice preview lists two scratch entries. Close leaves both in place.](screenshots/0.98-beta/cleanup-preview.png)

> **Clearing Jobs removes two-way history.** The next comparison needs a fresh baseline. Clearing Profiles removes saved definitions. Neither operation belongs in normal upgrade or incident recovery.

For a practice check, choose **Close**. For an authorized cleanup, use **Clear selected** only if the list is correct. If the scope changes, preview again. Check the outcome under `SubmitFolder\.aegissync-maintenance\cleanup` before repeating an interrupted cleanup.

## Keep a license and deployment record

This beta is distributed with **AegisSync Community License 1.0** and **AegisSync Professional License 1.0**. Read the supplied `LICENSE` or open **About AegisSync** and **View license**. The following is an operational summary. Use the full terms and the accepted order for decisions about your deployment.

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

> **Capacity and connectivity are separate.** A 0.98 beta Orchestrator supports FIREBIRD and AEGIS. This version has no certificate import screen or automatic capacity tracking. Maintain the register separately. Scheduled submission is also outside this build.

For redistribution, consult Community sections 3 and 4 for source, notices and attribution requirements. Check the full terms before offering services or distributing a derivative.

---

Original project - [AegisSync](https://github.com/rmannstaedt/AegisSync), designed and developed by Franz Ruben Mannstaedt. Copyright (c) 2026 Franz Ruben Mannstaedt.

This guide accompanies AegisSync under the [Community and Professional licenses](../LICENSE). The full terms govern use and distribution.

[User Manual](AegisSync-UserManual.md) | [Installation Guide](AegisSync-InstallationGuide.md)
