# AegisSync Installation Guide

**0.98 beta** | Windows x64 | 16 December 2026

Install the Windows x64 acceptance kit on a control computer and two endpoint roles. This example puts the control components and the left endpoint on FIREBIRD, with the right endpoint on AEGIS. Use isolated storage until you have tested your installation and recovery.

## Plan the installation

You need administrator access on each host, 64-bit PowerShell, service accounts, an operator group and Windows network shares. Arrange the accounts and storage with your Windows administrator before registering services. The self-contained kit includes its runtime.

| Computer in this example | Install here | Purpose |
| --- | --- | --- |
| FIREBIRD | Desktop app, CLI, Orchestrator, FIREBIRD endpoint | Operators work here. The Orchestrator records decisions. The endpoint handles the left files. |
| AEGIS | AEGIS endpoint | The endpoint handles the right files. Either endpoint can receive a transfer. |

The computer names are examples. Substitute your server names in network paths. Keep the logical IDs `firebird` and `aegis`, the registered service names and the keys in the JSON maps exactly as shown. One Orchestrator uses this fixed pair in 0.98 beta.

### Before you start

- Obtain one complete setup executable and its matching SHA-256 file from the distributor, or use the build procedure on the next page. Use that same kit on both computers.
- Set aside two disposable test folders and space on each receiving volume for staging. Keep the data and the service work folders separate. Use direct paths without junctions or symbolic links.
- Record the hosts, accounts, shares and build ID. Keep passwords and the pairing key out of this record.
- Read `LICENSE`. This beta uses the Community and Professional terms. A Professional base license covers three endpoint instances. This build connects two. Technical pairing is required for either use.

> **Existing installation?** Stop here if any role is already registered. Read the replacement procedure at the end of this guide. A paused or disconnected run may still own work.

## Verify and install the kit

The product name in Windows Setup is **AegisSync Acceptance**. Use only a finished build. The presence of an executable alone does not establish that packaging finished.

### Check the download

In PowerShell, open the folder containing one setup file and its matching `.exe.sha256` file. Compare the digest with a trusted copy supplied by the distributor.

```powershell
$kit = @(Get-ChildItem -File 'AegisSync-Acceptance-*.exe')
if ($kit.Count -ne 1) { throw 'Select exactly one kit.' }
$file = $kit[0].FullName
$expected = (Get-Content -LiteralPath "$file.sha256" -Raw).Trim()
$actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
if ($actual -ne ($expected -split '\s+')[0]) { throw 'Hash mismatch' }
$actual
```

Stop on an error, a missing hash or a mismatch. A matching sidecar checks file consistency. Confirm separately where the files came from.

### Select the components

1. On FIREBIRD, run Setup as administrator. Choose **Custom selection** and select the desktop app, command-line tool, Orchestrator service files and FIREBIRD endpoint service files. **Control machine** alone omits the endpoint.
2. On AEGIS, run the same Setup. Choose **AEGIS endpoint**. Setup installs files. Register and start each service separately.
3. On each host open 64-bit PowerShell and compare the version and build ID. Stop if they differ.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
Get-Content .\build-info.json -Raw | ConvertFrom-Json |
    Select-Object version, buildId, sourceRevision, runtime
```

### Find the guides after installation

Every selection includes the **Installation Guide**, **User Manual** and **Administrator's Guide**. Open them from **Start → AegisSync Acceptance** or the installation's `docs` folder. Use a PDF reader to view them offline, including on an endpoint without the desktop app.

### Building from source instead

On a Windows build machine with Git, the .NET 11 SDK and Inno Setup 6, run `.\installer\build-installer.ps1` from the repository root. After successful completion, find the executable, sidecar and build metadata in the new build directory under `artifacts\acceptance-installer`. The installed machines do not need the SDK.

## Prepare accounts and storage

Use three distinct service accounts that the hosts can resolve consistently. This example uses a Windows domain called `LAB`. Create or select your own equivalents. Give each service account **Log on as a service** on its host. Put desktop users in a separate operator group.

| Principal | Responsibility |
| --- | --- |
| `LAB\svcSyncControl` | Orchestrator on FIREBIRD. Owns the job records and dispatches work to both spools. |
| `LAB\svcSyncLeft` | FIREBIRD endpoint. Reads and changes the left tree and stages transfers to the right. |
| `LAB\svcSyncRight` | AEGIS endpoint. Reads and changes the right tree and stages transfers to the left. |
| `LAB\SyncOperators` | Authorized users of the desktop and local control commands. Members can control shared jobs. |

### Create the example directories

On FIREBIRD create `C:\SyncControl` with four children named `Submit`, `Jobs`, `Profiles` and `Scratch`. Reserve these for the Orchestrator. Use the following layout on the two data volumes. Publish each **SyncData** folder as `SyncData` and each **SyncWork** folder as `SyncWork` on its own host.

| Purpose | FIREBIRD | AEGIS |
| --- | --- | --- |
| Practice folder | `D:\SyncData\Left` | `E:\SyncData\Right` |
| Staging | `D:\SyncData\Stage` | `E:\SyncData\Stage` |
| Endpoint spool | `D:\SyncWork\Spool` | `E:\SyncWork\Spool` |

In both spools create `incoming`, `working`, `completed`, `failed` and `control`. A spool is a private exchange folder where services pass work requests, progress and results. The two spools must be distinct.

> **Check the folder boundaries.** Choose Left and Right as the synchronized folders. Selecting their parents would include Stage. Keep staging on the same volume as its destination, outside the synchronized tree. Keep spools, configuration, logs and backups outside both trees.

## Set permissions and pair the roles

Check network share permissions and Windows folder permissions under the actual identities. Access from your own administrator account cannot establish what a service can do. Review inherited permissions on every work folder.

| Area | Access to arrange |
| --- | --- |
| Four control folders | The Orchestrator writes here. Exclude ordinary users and endpoint accounts from writing. |
| Spool and its work folders | Allow the Orchestrator and that spool's endpoint the access needed to exchange requests and results. No other service may write. |
| Spool control folder | Only the Orchestrator writes control instructions. Its endpoint reads them. Check inheritance separately. |
| Peer proofs | Each receiving endpoint needs read access to the other endpoint's source proofs in its working folder. |
| Data and staging | The local endpoint must scan, verify and apply changes. The sending endpoint needs to write to the receiving Stage share. The Orchestrator must be able to inspect paths and capacity on both volumes. |

The Orchestrator checks owners and allowed writers on the private folders. Local System and built-in Administrators are recognized. An unexpected owner or inherited write grant can block a root. Avoid giving operators direct write access to internal records.

### Create the pairing secret once

1. In a private, administrator-only directory on each host, copy the required templates from the installed `Roles` folder. The examples use `C:\PrivateSync` for the private copies.
2. In a private PowerShell session on the control machine, from the installation directory, run the following command. Its output is a secret.

```powershell
.\Cli\aegissync.exe pairing generate-key
```

3. Put the complete generated value, including `base64:`, in all three `PairingKey` fields. Transfer it using your approved secret-handling method. Use matching `OrchestratorId` and `KeyId` values throughout. Retain the secret securely for recovery.

Never put a real secret in a public example, ticket, screenshot or shared command history. The examples deliberately use a short placeholder that fails registration.

## Configure the Orchestrator

Edit the private `Orchestrator.json` on FIREBIRD. Replace `LAB`, the machine names, paths, account names and `REPLACE_ME` for your site. JSON requires doubled backslashes. In the desktop app, enter normal Windows paths.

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

### Check one path end to end

The operator selects `\\AEGIS\SyncData\Right`. The Orchestrator sees this network address. The AEGIS worker sees `E:\SyncData\Right`. Both must identify the same folder. The most specific mapping wins. The example uses shared network names for the peer's proof spool.

The `HttpPort` value selects a local Windows named pipe. Keep 51428 to match the Start shortcut. Endpoint work travels through the shares.

## Configure both endpoints

Each endpoint owns one local spool and needs the paths to both staging locations. For its own volume it uses a local path. For the other volume it uses the network share. Both views must reach the same physical Stage directories specified by the Orchestrator.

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

These examples enable restricted paths. Review permitted roots before adding pairs. A blank list disables this optional restriction. Signed work and Windows permissions still apply. Replace the placeholder in each private file before registration.

## Register and start the services

Use elevated 64-bit PowerShell on each computer. Run the installed script from its installed directory. Supply the dedicated account for the requested role at each credential prompt. Registration checks the configuration and creates a manual-start Windows service.

### On FIREBIRD

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
.\Configure-Service.ps1 -Role Firebird `
    -ConfigurationPath 'C:\PrivateSync\Firebird.json'
.\Configure-Service.ps1 -Role Orchestrator `
    -ConfigurationPath 'C:\PrivateSync\Orchestrator.json'
Start-Service AegisSync.Endpoint.Firebird
```

### On AEGIS

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
.\Configure-Service.ps1 -Role Aegis `
    -ConfigurationPath 'C:\PrivateSync\Aegis.json'
Start-Service AegisSync.Endpoint.Aegis
```

### Back on FIREBIRD

Wait until both endpoint services are running. Start the Orchestrator. Check each machine's own services with the second command.

```powershell
Start-Service AegisSync.Orchestrator
Get-Service -Name 'AegisSync.*' | Select-Object Name, Status, StartType
```

Installed settings are under `%ProgramData%\AegisSync.Acceptance\<Role>\Config\service.json`. Each role has a sibling `Logs` folder. Protect the original copies as secrets. After registration the service reads its protected copy.

> **If registration stops**, correct the named role, path or pairing problem first. When a protected configuration already exists, inspect it with the service stopped and retry registration without `-ConfigurationPath`. Passing a new template will not overwrite the existing configuration.

A successful registration establishes that the settings passed the initial checks. Startup and a test transfer are still needed to exercise actual accounts and shares.

## Prove the installation works

Sign in on the control machine as a member of the operator group. Open an ordinary PowerShell window and run the health check.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
$selector = 'aegissync://localhost:51428'
.\Cli\aegissync.exe maintenance check --orchestrator-url $selector
$LASTEXITCODE
```

### Inspect the result

- **Idle** and exit 0 are expected after startup recovery and initial polling on a quiet system. Check both spools are reachable and both worker services are running.
- **Busy** or **Attention** returns 2. Wait for startup to settle, inspect active work, and check role logs and storage permissions. **Request failed** returns 1. Check operator membership, the selector and Orchestrator service.
- Launch **AegisSync** from Start. If you changed `HttpPort`, set `$selector` to the matching value and start the desktop from the same directory with the following command.

```powershell
.\Desktop\AegisSync.Presentation.Wpf.exe --orchestrator-url $selector
```

### Check the desktop connection

Open the gear menu, choose **Runtime details** and select **Refresh**. Under **Orchestrator service**, check the status, version and selector. The example uses a temporary selector for a local test. Expect 51428 if you used the settings in this guide.

![The Orchestrator reports ok and version 0.98 beta. The HTTP URL field shows the local selector used for this test.](screenshots/0.98-beta/runtime-status.png)

Open **About AegisSync** from the gear menu to check the desktop version. Compare the installed build IDs as well. A matching version alone cannot identify a particular build.

## Test both transfer directions

Use the disposable folders from the installation example. In the desktop app choose **Jobs**, then **Add job**. Check both paths. Hover over the **Sync** arrow and choose **Mirror left to right**. Select **OK**.

![The practice pair uses the two SyncData shares. The staging directories stay outside the pair.](screenshots/0.98-beta/job-editor.png)

### Prove the forward copy

Put `hello.txt` on the left. Leave the right folder empty. Select **Run** in Jobs. If Review shows just one new copy to the right, choose **Run** in Review. Check for **Done** and inspect the report. From an account with read access to both files, compare the SHA-256 hashes.

```powershell
Get-FileHash '\\FIREBIRD\SyncData\Left\hello.txt' -Algorithm SHA256
Get-FileHash '\\AEGIS\SyncData\Right\hello.txt' -Algorithm SHA256
```

### Prove the reverse copy

Put `extra.txt` on the right only. In a fresh Review the default is to remove it. Hover over its red cross and choose **Mirror right to left**. Expect one copy to the left and zero removals before approving.

![The left arrow on extra.txt sends the file back to FIREBIRD. The original on AEGIS stays in place.](screenshots/0.98-beta/review-copy-back.png)

Compare hashes again with `extra.txt` in place of `hello.txt`. Record each run ID, build ID and report. Repeat after a controlled restart with the administrator.

> **Stop on any unexpected action or mismatch.** These checks are a starting point. Validate recovery, disposal and real account permissions on disposable data before relying on this beta.

## Replace or remove the installation

Coordinate with all operators. Stop new submissions and let active work finish. Check maintenance status, run history and both endpoint logs. Save the build ID, role settings and recovery evidence. Back up the data and service state separately. Close the desktop app.

> **Do not proceed during recovery.** If the system reports missing evidence, unreachable workers or a paused job, preserve the current installation until the administrator has accounted for the outstanding work.

### Unregister only the roles on each host

Use elevated 64-bit PowerShell. Stop the Orchestrator before the endpoints. Wait for each service to stop before removing its registration. These examples follow the placement in this guide.

```powershell
# FIREBIRD
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
Stop-Service AegisSync.Orchestrator
Stop-Service AegisSync.Endpoint.Firebird
.\Configure-Service.ps1 -Role Orchestrator -Remove
.\Configure-Service.ps1 -Role Firebird -Remove
```

```powershell
# AEGIS
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
Stop-Service AegisSync.Endpoint.Aegis
.\Configure-Service.ps1 -Role Aegis -Remove
```

### Choose the next action

- **Replace.** Verify the new kit, install the same build on both machines and compare build IDs. Check the release's compatibility guidance first. For compatible preserved settings, run the registration commands with the same accounts and omit `-ConfigurationPath`. Start both endpoints, then the Orchestrator. Repeat the test copy and inspect saved jobs before real work.
- **Remove.** In Windows Installed apps, uninstall **AegisSync Acceptance** on each host after unregistering its roles. Keep the separate role settings, logs, jobs and data protected. Uninstallation does not erase those records.

For a beta upgrade, inspect every saved pair and proposed removal. Older profiles may carry settings the current editor handles differently. Never use **Clear setup** as a step in replacing binaries.

---

Original project - [AegisSync](https://github.com/rmannstaedt/AegisSync), designed and developed by Franz Ruben Mannstaedt. Copyright (c) 2026 Franz Ruben Mannstaedt.

This guide accompanies AegisSync under the [Community and Professional licenses](../LICENSE). The full terms govern use and distribution.

[User Manual](AegisSync-UserManual.md) | [Administrator's Guide](AegisSync-AdministratorsGuide.md)
