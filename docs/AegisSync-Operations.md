# AegisSync operator guide

Use this guide on the control machine after [installing and pairing the services](AegisSync-AcceptanceInstallation.md).
Use disposable folders on FIREBIRD and AEGIS. Run the CLI as an authorized operator. Service
control and access to protected configuration and logs may require an administrator on each host.

## Repeating a previous run

Select **Run again** in Jobs to prepare a new Review using the current saved job. Use **Review plan**
for the original snapshot. If you change a pair's direction or roots before submission, prepare a new Review.
An accepted job retains its original instructions. Free space refers to the receiving volumes.

## Before a run

1. Compare the `buildId` in the installed `build-info.json` on both hosts. Use one matching kit.
2. On each host check its registered roles. Start the endpoints first, then the Orchestrator.
   The acceptance services use manual startup. Check them again after a reboot.

   ```powershell
   Get-Service -Name 'AegisSync.*' | Select-Object Name, Status, StartType
   ```

3. On the control machine run the following in PowerShell. Substitute the configured selector
   for 51428 if it changed.

   ```powershell
   Set-Location "$env:ProgramFiles\AegisSync Acceptance"
   $selector = 'aegissync://localhost:51428'
   .\Cli\aegissync.exe maintenance check --orchestrator-url $selector
   ```

   Expect completed startup recovery, both spools reachable and recent polls. On a quiet system
   expect **Idle** after the first polls. A reachable spool means the Orchestrator can see the
   exchange folder. A stopped service can leave that folder reachable. Verify each worker in
   Windows Services and look for the startup recovery and waiting messages in its log.
4. Open AegisSync. Prepare the saved job, check directions, destinations and every proposed
   removal in Review, resolve conflicts and approve the intended work. A safety warning needs
   a decision about the actual changes. Do not retry blindly after losing the connection.

## While a run is active

Check Review for file state. Use the same PowerShell window to see what the Orchestrator is doing.

```powershell
.\Cli\aegissync.exe maintenance check --orchestrator-url $selector --format json
$LASTEXITCODE
```

| Result | Meaning and action |
| --- | --- |
| **Idle** · 0 | No work was observed. This is a snapshot. Other operators can still submit. Verify final reports separately. |
| **Busy** · 2 | Inspect the listed job, task and accepted run IDs. An accepted run can appear in both the queue and Jobs while a claim is being handed over. A poll can lag completion briefly. |
| **Attention** · 2 | Check startup recovery, storage observations, scheduler timestamps, staged files and readability of work records. Repeat after startup or repair. |
| Request failed · 1 | Verify the Orchestrator service, local selector, account entitlement and build. The check did not establish inactivity. |

Submission slots handle queue files. Observation slots revisit runs awaiting endpoint evidence.
Each pool has four slots. A held request without a committed group receipt may be checked again
while other work proceeds. The slot counts do not measure simultaneous payload copies.
The [CLI reference](AegisSync-CliReference.md#maintenance-check) explains timing and fields.

| Observation | What to check |
| --- | --- |
| Spool checking, unavailable or stale | Check the named host, share, account permissions and path mappings. The monitor retries independently. Never infer a deletion from a connection failure. |
| Repeated queue scan failures | Check availability and permissions on the Orchestrator's Submit folder. The worker backs off and retries. Check the recovery message in the role log. |
| Staged files awaiting a receipt | Confirm whether the original submission was interrupted. Retry through the original workflow with the same request ID and reviewed content when available. Preserve the staged evidence. |
| Persistent claim or unreadable records | Inspect the Orchestrator's queue, group receipts, job metadata and scratch task records. Preserve the originals and resolve access or integrity problems before attempting cleanup. |
| A job stays active | Check the affected endpoint logs, source proof, receiver progress, free space and any pause or cancellation request. Age alone is insufficient to declare failure. |

## Restart and collect evidence

For planned maintenance, coordinate a pause in new submissions with other operators. Let current
work settle. A paused job still owns its work. The following command waits while the check is
**Busy** and returns the last observation when the deadline expires.

```powershell
.\Cli\aegissync.exe maintenance check --orchestrator-url $selector --wait-seconds 120
$LASTEXITCODE
```

For the deliberate recovery test use a disposable active job and record its run ID first.
Restart just the role under test on its own machine, for example
`Restart-Service -Name AegisSync.Endpoint.Aegis` in elevated PowerShell on AEGIS.
Reopen Review for the same run and repeat the check. A transfer can restart. Verify that completed
actions stay complete, the destination checksum agrees and the terminal report matches the run.
An idle Orchestrator alone cannot establish successful sync.

If recovery reports missing or inconsistent dispatch evidence for a running job, keep the job
and both endpoint spools intact. Reservations remain held because an endpoint may still be writing.
Do not resubmit, clear setup or replace the roles. Save the original job metadata and service logs
for recovery. Only matching original evidence can be used to resume reconciliation.

Record the build ID, installer hash, host, UTC time, service states, command output, run IDs and
terminal outcome. Keep the following evidence private and preserve it before cleanup.

| Location | Evidence |
| --- | --- |
| `%ProgramData%\AegisSync.Acceptance\<Role>\Logs` | Role logs rotate at about 10 MiB. Older logs can expire after 24 hours. Save the relevant time range promptly. |
| `<JobsRoot>\<runId>\` | `job.json`, reviewed plan, action journal, `current-state.json` and `reports\report.json` and `report.md`. Record the verified baseline generation for two-way jobs. |
| `<SubmitFolder>\failed-submissions\<runId>\` | Failure record and retained claim when a submission could not safely become a job. |
| `<JobsRoot>\_groups\.failed-submissions\` | Jobs keeps the failure reason for a run or group child here even after queue cleanup. |
| Each endpoint spool | `incoming`, `working`, `completed` and `failed` hold requests, progress, proofs, results and any retained failure evidence. |

Avoid sharing private paths, role configurations, credentials or pairing keys. Do not manually
move, rename or delete active claims, partial payloads, proofs, baselines or recovery records.

## Preview and clear setup

For a routine upgrade or removal, preserve data and follow the
[replacement procedure](AegisSync-AcceptanceInstallation.md#replace-or-remove-the-installation).
Clear setup is a separate destructive operation.

1. With work settled, preview just the intended areas. This example lists scratch artifacts.

   ```powershell
   .\Cli\aegissync.exe maintenance preview --orchestrator-url $selector --target WizardScratch
   ```

2. Inspect the entries. Stop here for the non-destructive acceptance check. The CLI has no
   cleanup confirmation command.
3. Only for deliberate cleanup, open **Settings → Clear setup**. Select the intended areas,
   choose **Refresh preview**, inspect each path and use **Clear selected** if correct.
   **Jobs includes the two-way baseline store and retained submission failures.** Clearing it
   forces a fresh comparison. Windows checks the volume and file identity of each previewed
   entry at removal. A same-name replacement or unavailable identity stops removal.
   A changed selection or stale preview requires a new review. Active work or unverifiable
   records block cleanup.
4. Inspect the cleanup record under `<SubmitFolder>\.aegissync-maintenance\cleanup`.
   If interrupted, compare the recorded scope and completed results with a fresh preview.
   Retain the record. Check that the source and destination trees are intact.
