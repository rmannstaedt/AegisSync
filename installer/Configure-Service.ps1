#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Orchestrator', 'Firebird', 'Aegis')]
    [string]$Role,
    [string]$ConfigurationPath,
    [PSCredential]$Credential,
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'
$Role = switch ($Role) {
    'Orchestrator' { 'Orchestrator' }
    'Firebird' { 'Firebird' }
    'Aegis' { 'Aegis' }
}
$serviceName = if ($Role -eq 'Orchestrator') { 'AegisSync.Orchestrator' } else { "AegisSync.Endpoint.$Role" }
$installRoot = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'AegisSync Acceptance'
$exe = Join-Path $installRoot 'Service\AegisSync.Service.exe'
$dataRoot = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'AegisSync.Acceptance'
$roleRoot = Join-Path $dataRoot $Role
$configRoot = Join-Path $roleRoot 'Config'
$config = Join-Path $configRoot 'service.json'
$logs = Join-Path $roleRoot 'Logs'
$imagePath = '"' + $exe + '" --service-name ' + $serviceName + ' --config "' + $config + '" --log-directory "' + $logs + '"'
$adminSid = [System.Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
$systemSid = [System.Security.Principal.SecurityIdentifier]::new('S-1-5-18')

function Assert-PlainPath([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "AegisSync setup requires a direct path. Check '$($item.FullName)'."
    }
    $directory = if ($item -is [IO.FileInfo]) { $item.Directory } else { $item }
    for (; $null -ne $directory; $directory = $directory.Parent) {
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "AegisSync setup requires a direct path. Check '$($directory.FullName)'."
        }
    }
}

function Assert-RestrictedAccess([string]$Path, [string[]]$AllowedSids, [string]$AllowedOwner) {
    Assert-PlainPath $Path
    $acl = Get-Acl -LiteralPath $Path
    $owner = $acl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value
    if ($owner -notin @($adminSid.Value, $systemSid.Value, $AllowedOwner)) {
        throw "Unexpected owner for '$Path'."
    }
    $unexpected = $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) |
        Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference.Value -notin $AllowedSids }
    if ($unexpected) { throw "Restrict '$Path' to the configured identities before continuing." }
}

function Initialize-PrivateDirectory {
    param([string]$Path, [System.Security.Principal.SecurityIdentifier]$Account,
          [System.Security.AccessControl.FileSystemRights]$Rights = 'ReadAndExecute')
    $acl = [System.Security.AccessControl.DirectorySecurity]::new()
    $acl.SetOwner($adminSid)
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($sid in @($adminSid, $systemSid)) {
        $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
            $sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    }
    $allowed = @($adminSid.Value, $systemSid.Value)
    if ($Account) {
        $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
            $Account, $Rights, 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
        $allowed += $Account.Value
    }

    if (!(Test-Path -LiteralPath $Path)) {
        if ($PSVersionTable.PSEdition -eq 'Core') {
            [System.IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($Path), $acl)
        } else {
            [IO.Directory]::CreateDirectory($Path, $acl) | Out-Null
        }
    }
    if (!(Test-Path -LiteralPath $Path -PathType Container)) { throw "Expected a directory at '$Path'." }
    Assert-RestrictedAccess $Path $allowed
    if ($Account) {
        $roleAccess = (Get-Acl -LiteralPath $Path).GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.IdentityReference.Value -eq $Account.Value -and $_.AccessControlType -eq 'Allow' -and
                ($_.FileSystemRights -band $Rights) -eq $Rights -and
                $_.InheritanceFlags -eq 'ContainerInherit,ObjectInherit' }
        if (!$roleAccess) { throw "The role account needs '$Rights' on '$Path' and its contents." }
    }
}

if (!(Test-Path -LiteralPath $exe -PathType Leaf) -or $PSScriptRoot -ne $installRoot) {
    throw "Run Configure-Service.ps1 from the installed AegisSync Acceptance directory using 64-bit PowerShell."
}
Assert-PlainPath $exe

$registered = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($registered) {
    $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$serviceName"
    if ((Get-ItemPropertyValue -LiteralPath $key -Name ImagePath) -cne $imagePath) {
        throw "Service name '$serviceName' belongs to another configuration. Its registration was left alone."
    }
    if (!$Remove) {
        Write-Output "'$serviceName' is already registered. Use Windows Services to start or stop it."
        return
    }
    if ($registered.Status -ne 'Stopped') { throw "Stop '$serviceName' and let it settle before unregistering it." }
    $registered.Dispose()
    if ($PSCmdlet.ShouldProcess($serviceName, 'Unregister Windows service')) {
        & (Join-Path ([Environment]::SystemDirectory) 'sc.exe') delete $serviceName
        if ($LASTEXITCODE -ne 0) { throw "Windows could not unregister '$serviceName'." }
    }
    return
}
if ($Remove) { Write-Output "'$serviceName' is already absent."; return }

$template = Join-Path $installRoot "Roles\$Role.json"
if (!(Test-Path -LiteralPath $template -PathType Leaf)) { throw "Install the '$Role' component first." }
if ((Test-Path -LiteralPath $config) -and $ConfigurationPath) {
    throw "A configuration already exists at '$config'. Edit it as administrator while the service is stopped, then rerun without -ConfigurationPath."
}
$source = if ($ConfigurationPath) { (Resolve-Path -LiteralPath $ConfigurationPath).ProviderPath } else { $config }
if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Supply a configured copy of '$template' with -ConfigurationPath." }
Assert-PlainPath $source
& $exe --check-config --service-name $serviceName --config $source --log-directory $logs
if ($LASTEXITCODE -ne 0) { throw "Correct the '$Role' configuration before registering its service." }
if (!$PSCmdlet.ShouldProcess($serviceName, 'Register Windows service with manual startup')) { return }

if (!$Credential) { $Credential = Get-Credential -Message "Enter the dedicated Windows service account for $Role." }
if (!$Credential -or $Credential.Password.Length -eq 0) { throw 'A named service account credential is required.' }
$account = $Credential.UserName -replace '^\.\\', "$env:COMPUTERNAME\"
$accountSid = [System.Security.Principal.NTAccount]::new($account).Translate([System.Security.Principal.SecurityIdentifier])
if (!$accountSid.IsAccountSid()) { throw 'Select the dedicated Windows account configured for this role.' }

Assert-PlainPath (Split-Path -Parent $dataRoot)
Initialize-PrivateDirectory -Path $dataRoot
Initialize-PrivateDirectory -Path $roleRoot
$configRights = if ($Role -eq 'Orchestrator') { 'Modify' } else { 'ReadAndExecute' }
Initialize-PrivateDirectory -Path $configRoot -Account $accountSid -Rights $configRights
Initialize-PrivateDirectory -Path $logs -Account $accountSid -Rights Modify
if ($ConfigurationPath) {
    [IO.File]::Copy($source, $config, $false)
    $fileAcl = Get-Acl -LiteralPath $config
    $fileAcl.SetOwner($adminSid)
    Set-Acl -LiteralPath $config -AclObject $fileAcl
}
# Orchestrator replaces this file when an operator saves runtime settings.
Assert-RestrictedAccess $config @($adminSid.Value, $systemSid.Value, $accountSid.Value) $accountSid.Value

$registration = @{
    Name = $serviceName
    DisplayName = "AegisSync Acceptance $Role"
    BinaryPathName = $imagePath
    Credential = $Credential
    StartupType = 'Manual'
}
New-Service @registration | Out-Null
Write-Output "Registered '$serviceName' with manual startup. Configuration is at '$config'."
