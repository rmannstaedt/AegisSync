# AegisSync Installation Guide

**1.0 RC1** | Windows x64 | 19 December 2026

You have an editing PC and an archive PC. Before you trust them with your photo library, set up AegisSync with two empty practice folders and move one harmless file in each direction. You’ll know which computer does each job, which Windows accounts need access, and what success looks like before you use your own files.

- [Plan the installation](#plan-the-installation)
- [Replace or remove an existing installation](#replace-or-remove-the-installation)
- [Verify and install the kit](#verify-and-install-the-kit)
- [Prepare accounts and storage](#prepare-accounts-and-storage)
- [Set permissions and pair the roles](#set-permissions-and-pair-the-roles)
- [Configure all three roles](#configure-all-three-roles)
- [Register and start the services](#register-and-start-the-services)
- [Prove the installation works](#prove-the-installation-works)
- [Test both transfer directions](#test-both-transfer-directions)

## Plan the installation

In this example, you open AegisSync on **FIREBIRD**, the editing PC. That is also where Windows runs the **Orchestrator**, which coordinates the work you approve. A Windows **endpoint service** on each PC reads and updates files on that PC. **AEGIS**, the archive PC, needs only its endpoint. The services continue to own accepted work when the desktop closes.

| Where | What runs there | Practice folder |
| --- | --- | --- |
| **FIREBIRD**, the left PC | Desktop app, command-line tool, Orchestrator and FIREBIRD endpoint | `D:\SyncData\Left` |
| **AEGIS**, the right PC | AEGIS endpoint | `E:\SyncData\Right` |

Replace FIREBIRD and AEGIS in network paths with your actual Windows computer names. Keep the configuration IDs `firebird` and `aegis` and the service names shown in this guide. RC1 uses that fixed pair of roles. Substitute your actual drive letters throughout. If both PCs have only a C: drive, both may use C: locally. Each staging folder must be on its **own PC’s receiving volume**.

You need two networked Windows x64 PCs, administrator access on both, the same RC1 acceptance kit, and accounts the hosts can resolve consistently. The worked example uses a Windows domain called `LAB`. If your PCs are in a workgroup, arrange identities and cross-machine access with the Windows administrator before following the rest of the example. Practice with empty folders and disposable files.

### Replace or remove the installation

If AegisSync is already installed, let existing work settle, save the settings and reports, and account for any paused jobs before stopping services. Setup requires registered roles to be removed before binary replacement. Use [Upgrade or remove an installed deployment](AegisSync-AdministratorsGuide.md#upgrade-or-remove-an-installed-deployment) for the stop and unregister commands, what to retain, and how to verify the replacement.

## Verify and install the kit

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

The **AegisSync Acceptance** Start menu group and the installed `docs` folder contain the guides bundled with the kit. The original RC1 kit bundles the 0.98 beta PDFs. Use this guide and the [Administrator’s Guide](AegisSync-AdministratorsGuide.md) for the RC1 walkthrough.

### Building from source instead

If you are producing a kit, use a Windows checkout for the release you intend to deploy, with the .NET 11 SDK, Inno Setup 6 and the guide files expected by that release’s packaging script. See [Build from the repository](AegisSync-AcceptanceInstallation.md#build-from-the-repository). The installed PCs use the finished kit.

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

## Set permissions and pair the roles

Grant access at both the network share and the Windows folder. Use the actual service identities. Keep broad write grants out of these roots so another process cannot change work that AegisSync relies on.

| Location | Access to arrange and why |
| --- | --- |
| The four control folders | The Orchestrator writes its queue, jobs, definitions and scratch. Operators use the app to change jobs and can open published reports through it. |
| Each spool and its work folders | The Orchestrator and that spool’s endpoint write requests and results as needed. The peer endpoint reads source proofs under `working` when it receives a copy. |
| Each spool’s `control` folder | Only the Orchestrator writes job controls. The endpoint reads them. Check inheritance separately so other spool permissions do not grant writes here. |
| Left and Right | Each local endpoint must scan its own tree and apply approved changes there. The Orchestrator needs to inspect roots and volume capacity. |
| Each Stage folder | The peer sender needs to write staged copies over the share. The local receiver needs to verify and move them. The Orchestrator needs to inspect the location and capacity. |

If a test fails, check the owning account and inherited permissions before adding access. AegisSync checks owners and allowed writers in its private work roots. Windows Local System and built-in Administrators are recognized by those checks. See [Permissions in detail](AegisSync-AdministratorsGuide.md#manage-permissions-and-settings).

### Create the pairing secret once

The endpoints use pairing to recognize work approved by this Orchestrator. All three role files use the same `OrchestratorId`, `KeyId` and `PairingKey`. The value in `PairingKey` is private. The key ID is a label you can compare when diagnosing an installation.

1. Make protected working copies of the templates from the installed `Roles` folder. Put `Firebird.json` and `Orchestrator.json` on FIREBIRD and `Aegis.json` on AEGIS. This guide uses `C:\PrivateSync` on each PC.
2. In a private PowerShell session on FIREBIRD, from the installation directory, run the command below. Place the full generated value, including `base64:`, in each private `PairingKey` field. Transfer it securely and keep a protected recovery copy. Keep the value out of tickets and screenshots.

```powershell
.\Cli\aegissync.exe pairing generate-key
```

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

## Prove the installation works

A service can show **Running** while its account cannot reach a share. A reachable share also says little about whether its worker is running. Check the Windows service on each PC, the Orchestrator as your usual operator, and a real disposable transfer.

1. On FIREBIRD, sign in as a member of `LAB\SyncOperators` and open ordinary PowerShell. This checks access under the same identity the desktop will use.
2. Run the health check below. On a quiet setup after initial recovery and polling, expect **Idle** and exit `0`. **Busy** and **Attention** return `2`. For persistent **Attention**, inspect the named root, recovery message or work record. Exit `1` means the check failed.
3. Open **Start → AegisSync Acceptance → AegisSync**. In the gear menu, use **Runtime details → Refresh**. Look for an **ok** Orchestrator, the expected local selector, and two distinct spools. **About AegisSync** identifies the desktop version. Use `build-info.json` on both PCs for the build ID.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
$selector = 'aegissync://localhost:51428'
.\Cli\aegissync.exe maintenance check --orchestrator-url $selector
$LASTEXITCODE
```

If you configured a different selector, pass it with `--orchestrator-url` to the CLI and to `.\Desktop\AegisSync.Presentation.Wpf.exe`. For a stalled check or startup error, use the [Administrator’s Guide](AegisSync-AdministratorsGuide.md#troubleshoot-installation-and-startup).

## Test both transfer directions

Use the practice shares first. Pick a plain text file you can discard. The left-to-right run proves that FIREBIRD can stage a file on AEGIS and that AEGIS can verify and put it in place. The reverse run proves the same thing for the other path, including the peer-proof access needed in that direction.

### Make a forward copy

1. Put `hello.txt` in the left practice folder and leave the right folder empty. In **Jobs → Add job**, name the job `Practice copy`. Enter `\\FIREBIRD\SyncData\Left` and `\\AEGIS\SyncData\Right` with your own host names. Choose **Mirror left to right** under **Sync** and select **OK**.
2. Select the practice job and choose **Run** to prepare Review. Expect one copy to the right, no overwrite and no removal. Select **Run** in Review only if those are the actions you see.
3. Wait for **Run succeeded**. Open the received file. In **Jobs**, select the run and use **More → Open report**. Expect one finalized file, zero failures and zero verification failures. Save the run ID.

![In the practice job, the paths point to the two test folders. Neither includes Stage.](screenshots/1.0-rc1/job-editor.png)

![This first Review proposes exactly one copy to the right. The right side displays a missing counterpart.](screenshots/1.0-rc1/review-first-copy.png)

![RC1 Run details shows Succeeded, one finalized file and zero verification failures. The More menu opens the report.](screenshots/1.0-rc1/run-details.png)

### Make a reverse copy

Add `extra.txt` only to the right folder. Prepare the practice job again. The usual mirror direction proposes removing this right-only file. Open the row’s action picker and choose **Mirror right to left**. Make sure the row is included and the plan shows one copy to the left and zero removals. Approve only that plan. Save this run’s report separately.

![The arrow now points to the left. This copies extra.txt from AEGIS back to FIREBIRD.](screenshots/1.0-rc1/review-copy-back.png)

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

| Record | What a working two-PC setup shows |
| --- | --- |
| Build and services | Same build ID, both endpoints running, Orchestrator running, operator health check succeeds |
| Forward and reverse run IDs | Each report shows one finalized file and zero verification failures |
| Independent file check | Both hashes match for each practice file |
| Another unchanged Review | **No changes found** means the next plan proposes no further action |

These checks establish ordinary bidirectional transfers for the accounts and folders you tested. Before using important data, keep versioned backups and [rehearse a restart on disposable data](AegisSync-AdministratorsGuide.md#rehearse-a-restart-with-disposable-data). Use the [User Manual](AegisSync-UserManual.md#start-using-your-own-folders) when you choose the first real folder pair.

---

Original project - [AegisSync](https://github.com/rmannstaedt/AegisSync), designed and developed by Franz Ruben Mannstaedt. Copyright (c) 2026 Franz Ruben Mannstaedt.

This guide accompanies AegisSync under the [Community and Professional licenses](../LICENSE). The full terms govern use and distribution.
