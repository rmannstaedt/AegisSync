#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$InnoCompiler = (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6\ISCC.exe')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (!(Test-Path -LiteralPath $InnoCompiler -PathType Leaf)) { throw "Inno Setup compiler not found at '$InnoCompiler'." }
[xml]$props = Get-Content -Raw -LiteralPath (Join-Path $repo 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?$') { throw 'Directory.Build.props must specify a package version.' }
$revision = git -C $repo rev-parse --verify HEAD
if ($LASTEXITCODE) { throw 'Could not identify the source revision.' }
$workingChanges = @(git -C $repo status --porcelain --untracked-files=normal)
if ($LASTEXITCODE) { throw 'Could not identify whether the source checkout has changes.' }
$now = [DateTimeOffset]::UtcNow
$buildId = $now.ToString('yyyyMMddTHHmmssZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$name = "AegisSync-Acceptance-$version-win-x64-$buildId"
$build = Join-Path $repo "artifacts\acceptance-installer\$buildId"
New-Item -ItemType Directory -Path $build | Out-Null

# Pin the reviewed set. Stable installed paths let upgrades replace each guide in place.
$guideEdition = '0.98-beta'
$guideHashes = [ordered]@{}
New-Item -ItemType Directory -Path (Join-Path $build 'docs') | Out-Null
foreach ($guide in 'Installation-Guide', 'User-Manual', 'Administrators-Guide') {
    $source = Join-Path $repo "output\pdf\AegisSync-$guideEdition-$guide.pdf"
    $relative = "docs\AegisSync-$guide.pdf"
    $staged = Join-Path $build $relative
    Copy-Item -LiteralPath $source -Destination $staged
    $stream = [IO.File]::OpenRead($staged)
    try {
        $header = New-Object byte[] 5
        if ($stream.Read($header, 0, $header.Length) -ne 5 -or [Text.Encoding]::ASCII.GetString($header) -cne '%PDF-') {
            throw "Expected a PDF guide at '$source'."
        }
    } finally {
        $stream.Dispose()
    }
    $guideHashes[$relative] = (Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash
}

$projects = [ordered]@{
    desktop = 'AegisSync.Presentation.Wpf'
    cli = 'AegisSync.Cli'
    service = 'AegisSync.Service'
}
foreach ($entry in $projects.GetEnumerator()) {
    $project = Join-Path $repo "src\$($entry.Value)\$($entry.Value).csproj"
    $output = Join-Path $build $entry.Key
    & dotnet publish $project -c Release -r win-x64 --self-contained -o $output -m:1 -nodeReuse:false -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE) { throw "Publish failed for '$($entry.Key)'." }
    $unexpectedConfig = Get-ChildItem -LiteralPath $output -File -Recurse |
        Where-Object { $_.Name -match '^(appsettings.*|service|runtime-configuration|.*\.profile)\.json$' }
    if ($unexpectedConfig) { throw "Review unexpected configuration in '$output' before packaging." }
}

$payload = @('desktop\AegisSync.Presentation.Wpf.exe', 'cli\aegissync.exe', 'service\AegisSync.Service.exe')
$binaryHashes = [ordered]@{}
foreach ($file in $payload) {
    $binaryHashes[$file] = (Get-FileHash -LiteralPath (Join-Path $build $file) -Algorithm SHA256).Hash
}
[ordered]@{
    version = $version
    buildId = $buildId
    builtUtc = $now.ToString('o')
    sourceRevision = $revision
    includesWorkingTreeChanges = $workingChanges.Count -gt 0
    runtime = 'win-x64'
    executableSha256 = $binaryHashes
    guideEdition = $guideEdition
    guideSha256 = $guideHashes
} | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $build 'build-info.json') -Encoding UTF8

& $InnoCompiler /Q "/DBuildVersion=$version" "/DRepoDir=$repo" "/DBuildDir=$build" "/DSetupName=$name" (Join-Path $PSScriptRoot 'AegisSync.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup could not compile the acceptance installer.' }
$setup = Join-Path $build "$name.exe"
$hash = Get-FileHash -LiteralPath $setup -Algorithm SHA256
"$($hash.Hash)  $name.exe" | Set-Content -LiteralPath "$setup.sha256" -Encoding ASCII
Write-Output "Installer $setup"
Write-Output "SHA-256 $($hash.Hash)"
