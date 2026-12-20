# AegisSync Windows acceptance installation

Use the same Windows x64 acceptance setup executable on FIREBIRD and AEGIS. Compare the
published hash with `Get-FileHash -LiteralPath <setup-executable> -Algorithm SHA256`.
The kit includes its .NET runtime. An administrator installs the binary components and registers
the services. Run the desktop app under the authorized operator's Windows account.

## Install the components

1. Run the setup executable on the machine that will host the Orchestrator. Select **Control machine**
   to install the desktop app, CLI, and Orchestrator files. Use **Custom selection** to add the matching
   endpoint on that machine.
2. On the other machine select **FIREBIRD endpoint** or **AEGIS endpoint**, matching the endpoint it hosts.
3. Setup installs under `C:\Program Files\AegisSync Acceptance` on a default Windows installation.
   Compare `build-info.json` on both hosts. The build identifier should be identical.
4. Open **Start → AegisSync Acceptance**. Check **Installation Guide**, **User Manual**,
   **User Reference** and **Administrator's Guide** on both machines. Every component selection
   includes all four illustrated PDFs, even on an endpoint without the desktop app. A local PDF reader opens them.
   The installed copies are in the `docs` folder next to the existing Markdown references.

To check the installed PDFs against the kit's recorded SHA-256 values, run the following in
PowerShell on each machine. The RC1 guide edition should list four matching files.

```powershell
$root = Join-Path $env:ProgramFiles 'AegisSync Acceptance'
$info = Get-Content -Raw -LiteralPath (Join-Path $root 'build-info.json') | ConvertFrom-Json
$guides = @($info.guideSha256.PSObject.Properties)
if ($info.guideEdition -ne '1.0-RC1' -or $guides.Count -ne 4) {
    throw 'Expected the four RC1 guides in build-info.json.'
}
foreach ($guide in $guides) {
    $actual = Get-FileHash -LiteralPath (Join-Path $root $guide.Name) -Algorithm SHA256 -ErrorAction Stop
    if ($actual.Hash -ne $guide.Value) { throw "Guide mismatch for $($guide.Name)" }
    "Verified $($guide.Name)"
}
```

The desktop app and CLI use the Orchestrator's Windows named pipe on the control machine.
Endpoint work uses the SMB shares, local paths and paired endpoint identities configured below.
The installed [operator guide](AegisSync-Operations.md) covers daily checks, restart and maintenance.

## Configure and register each service

Provision distinct Windows service accounts with **Log on as a service** and access to their test
roots. Use an operator group separate from the service identities. Set permissions on the test
shares and their directories for the accounts that actually access them. Use principals whose IDs
can be resolved consistently by the Orchestrator and verified on the spools. The configuration
checker validates required settings and role identity. Starting the installed services checks the
real permissions and reaches the configured endpoints.

As administrator, copy the required JSON templates from the installed `Roles` folder into a
private working directory. Fill in the following values. Make a separate copy for each role even
when the roles run on the same host.

| Templates | Settings |
| --- | --- |
| All roles | Set the same `OrchestratorId`, `KeyId`, and private random `PairingKey` of at least 32 characters. Enter both `DestinationStagingRoots` from that process's path namespace. Staging and its final destination use the same volume. |
| Orchestrator | Set `OperatorGroup`, the distinct `EndpointWriterPrincipals`, `HttpPort`, and absolute `SubmitFolder`, `JobsRoot`, `ProfilesFolder`, and `ScratchFolder` paths. Add the `EndpointJobRoots` the Orchestrator can reach. Fill in `EndpointPathMappings` where the service processes see different names for the same storage. |
| FIREBIRD and AEGIS | Set `Jobs` to that endpoint's local spool and keep its corresponding `EndpointId`. Set `Allowlist` to the required local roots if testing restricted-path mode. Grant each receiver access to read its peer's source proofs. |

Use disposable storage. The [path and staging example](PROJECT-GUIDE.md#separate-machine-paths-and-staging)
and [shared-workstation permissions](PROJECT-GUIDE.md#shared-workstation-control) show the expected layout.
Create the required artifact directories and permissions before service start. Restrict the edited
template copies, which contain the key. Service passwords are entered at the PowerShell credential
prompt and passed to Windows service registration.

In elevated 64-bit PowerShell, enter the installation directory and register the roles on this
machine. Replace the example paths with your private working copies. For a host with one role,
run only the line for that role.

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
.\Configure-Service.ps1 -Role Orchestrator -ConfigurationPath 'C:\PrivateAcceptance\Orchestrator.json'
.\Configure-Service.ps1 -Role Firebird -ConfigurationPath 'C:\PrivateAcceptance\Firebird.json'
.\Configure-Service.ps1 -Role Aegis -ConfigurationPath 'C:\PrivateAcceptance\Aegis.json'
```

Services are registered for manual startup. The script copies the validated settings into the
role's protected `%ProgramData%\AegisSync.Acceptance\<Role>\Config\service.json` and creates a
separate `Logs` directory. The Orchestrator can update its configuration when an operator saves
runtime settings. When retrying registration with a preserved configuration, omit
`-ConfigurationPath`. Edit the protected copy as administrator while its service is stopped.

## Start and verify the installed stack

1. Start `AegisSync.Endpoint.Firebird` on FIREBIRD and `AegisSync.Endpoint.Aegis` on AEGIS using
   Windows Services or `Start-Service -Name <service-name>`. Start `AegisSync.Orchestrator` last.
2. Open **AegisSync** from Start on the control machine as the operator. The shortcut uses the template's
   selector, 51428. For a different `HttpPort`, run the installed desktop executable with
   `--orchestrator-url aegissync://localhost:<selector>`.
3. Check that the app connects and the Orchestrator can reach both endpoint spools. Confirm that
   each role starts and logs under its own account. A bad configuration should block registration
   or startup. If startup fails, check the role's `Logs` directory and the Windows Service Control
   Manager events. Keep keys out of any shared diagnostics.
4. From the installation directory run `.\Cli\aegissync.exe maintenance check` as the operator.
   Wait for initial polling and confirm both spools are reachable. Use the
   [operator guide](AegisSync-Operations.md#before-a-run) if the check reports **Attention**.
5. Run the [two-way acceptance checklist](../.agents/implementation-plans/completed/2026-12-14-two-way-sync.md#final-user-test-instructions).
   In the restart scenarios, use `Restart-Service -Name <service-name>` on the host that owns the
   role. For the wrong-key check, change one test endpoint's protected configuration while stopped,
   verify that it cannot honor the Orchestrator's request, and restore the matching setting. Record
   build and run IDs, role logs, final reports and the verified baseline generation.

6. Complete the [Phase 15 safety checks](../.agents/implementation-plans/completed/2026-12-14-architecture-and-safety-hardening.md#final-user-test-instructions)
   from the source checkout. Record receiver free space, refused work and the previous generation
   after a failed settlement. Retain the candidate build identifier with those results.
7. If using the source checkout, follow the [Phase 15B recovery checks](../.agents/implementation-plans/completed/2026-12-14-phase-15b-code-review-remediation.md#final-user-test-instructions).
   On both installed hosts use the same kit. Confirm that replacing a present root blocks Review, controls stay with the
   selected run and a restart after proof publication does not repeat the transfer. Preserve
   service logs and failed payload evidence before considering any cleanup.

## Replace or remove the installation

Let acceptance jobs settle and close the desktop app. On each host, stop its registered services,
then unregister their roles from elevated PowerShell. For example, on the host that runs Orchestrator
and FIREBIRD:

```powershell
Set-Location "$env:ProgramFiles\AegisSync Acceptance"
Stop-Service -Name AegisSync.Orchestrator
Stop-Service -Name AegisSync.Endpoint.Firebird
.\Configure-Service.ps1 -Role Orchestrator -Remove
.\Configure-Service.ps1 -Role Firebird -Remove
```

Use `AegisSync.Endpoint.Aegis` and `-Role Aegis` on an AEGIS-only host. Then run the newer setup
or remove **AegisSync Acceptance** in Windows Installed apps. Both operations preserve the
separate role configuration, logs, sync data, and job artifacts. On reinstall, register the
appropriate roles again with the same accounts and preserved settings. Check the build identifier on
both hosts before submitting further jobs.

## Build from the repository

From the repository root on Windows with .NET 11 SDK and Inno Setup 6 installed:

```powershell
.\installer\build-installer.ps1
```

Each build creates a new directory under `artifacts\acceptance-installer` with the setup executable,
its SHA-256 sidecar, build metadata, staged PDFs and the published payloads for inspection.
The build takes the four reviewed PDFs listed in [the guide manifest](../installer/guides.json)
from `output\pdf` and records their edition and SHA-256
hashes in `build-info.json`. Setup keeps their versioned filenames together in `docs` so links between
the PDFs resolve offline. The four Start menu shortcuts use the guide titles. On upgrade from the prior
bundle Setup removes the three older, unversioned guide files from its `docs` folder.
