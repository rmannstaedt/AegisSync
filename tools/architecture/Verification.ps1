# A removed project must remain a missing obligation even when absent from the proposed solution and disk.
function Assert-RequiredSuites {
    param([hashtable] $Suites, [string[]] $Discovered)
    $required = 'Application','Architecture','Cli','Domain','Infrastructure','Presentation','Presentation.Wpf','Service' |
        ForEach-Object { "AegisSync.$_.Tests" }
    foreach ($name in @($required) + @($Discovered)) {
        if (!$Suites.ContainsKey($name) -or $Suites[$name] -lt 1) { throw "Missing test evidence for $name." }
    }
}

function Assert-TestOutcomes {
    param([string] $Name, [xml] $Test)
    $counts = $Test.TestRun.ResultSummary.Counters
    $rows = @($Test.TestRun.Results.UnitTestResult)
    $unpassed = @($rows | Where-Object outcome -ne 'Passed')
    if ([int] $counts.passed -lt 1 -or [int] $counts.failed -ne 0 -or
        $rows.Count -ne [int] $counts.total -or $rows.Count - $unpassed.Count -ne [int] $counts.passed) {
        throw "Incomplete or inconsistent results for $Name."
    }
    foreach ($row in $unpassed) {
        if ($Name -ne 'AegisSync.Presentation.Wpf.Tests' -or $row.outcome -ne 'NotExecuted' -or
            $row.Output.ErrorInfo.Message -cne 'Set AEGISSYNC_RUN_UI_TESTS=1 to run WPF UI automation tests.') {
            throw "Required case did not pass in $Name. $($row.testName)"
        }
    }
}

function Assert-AnalysisReceipts {
    param([string] $Tree, [string] $Directory)
    $production = Get-ChildItem -LiteralPath "$Tree/src" -Recurse -File -Filter '*.csproj' |
        Where-Object { $_.Name -notlike '*_wpftmp.csproj' }
    if (!$production) { throw 'No production projects found.' }
    foreach ($project in $production) {
        $receipt = Join-Path $Directory "$($project.BaseName).txt"
        if (!(Test-Path -LiteralPath $receipt -PathType Leaf)) {
            throw "Missing architecture analyzer evidence for $($project.Name). Check imported targets."
        }
        $inputPath = [IO.File]::ReadAllText($receipt).Trim()
        $expected = Join-Path $Tree 'tools/AegisSync.Architecture/bin/Release/netstandard2.0/AegisSync.Architecture.dll'
        if ([IO.Path]::GetFullPath($inputPath) -ne [IO.Path]::GetFullPath($expected) -or
            !(Test-Path -LiteralPath $inputPath -PathType Leaf)) { throw "Invalid analyzer input for $($project.Name)." }
    }
}

function Get-CaseIdentity {
    param([string] $Assembly, [string] $Name)
    if (!$Assembly -or !$Name) { throw 'A test case is missing its assembly or display name.' }
    return $Assembly.ToLowerInvariant() + '|' + $Name
}

function Get-ReportedCases {
    param([string] $Assembly, [xml] $Test)
    $definitions = @{}
    foreach ($testDefinition in $Test.TestRun.TestDefinitions.UnitTest) {
        $source = [IO.Path]::GetFileNameWithoutExtension($testDefinition.storage)
        if ($source -ne $Assembly) { throw "Mixed test assemblies in the results for $Assembly." }
        $definitions.Add($testDefinition.id, $source)
    }
    foreach ($case in $Test.TestRun.Results.UnitTestResult) {
        Get-CaseIdentity $definitions[$case.testId] $case.testName
    }
}

function Get-TestList {
    param([string] $AssemblyPath)
    # VSTest writes UTF-8. A background Git process can start PowerShell on an OEM code page.
    $previous = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $cases = & dotnet vstest $AssemblyPath --ListTests
        if ($LASTEXITCODE -ne 0) { throw "Unfiltered test discovery failed for $AssemblyPath." }
        return $cases
    } finally {
        [Console]::OutputEncoding = $previous
    }
}

function Get-UnfilteredCases {
    # Discover from compiled containers, without the MSBuild test selection or project run settings.
    $files = Get-ChildItem -Path 'tests/*/bin/Release/net11.0*/AegisSync.*.Tests.dll' -File |
        Where-Object { $_.BaseName -eq $_.Directory.Parent.Parent.Parent.Name }
    if (!$files) { throw 'No test assemblies found for discovery.' }
    foreach ($file in $files) {
        $cases = Get-TestList $file.FullName
        $names = @($cases | Where-Object { $_ -match '^    \S' })
        if (!$names.Count) { throw "Empty test discovery for $($file.Name)." }
        foreach ($name in $names) { Get-CaseIdentity $file.BaseName $name.Trim() }
    }
}

function Assert-Discovery {
    param([string[]] $Expected, [string[]] $Observed)
    if (!$Expected -or !$Observed -or $Expected.Count -ne $Observed.Count -or
        (Compare-Object $Expected $Observed -CaseSensitive)) {
        throw 'TRX cases differ from unfiltered discovery. Check filters, test settings and skipped coverage.'
    }
}

# A local stage may select Service classes or individual methods. All other assemblies
# run in full. Resolve names against unfiltered discovery, never against reported results.
function Get-StageSelection {
    param([string[]] $Paths, [string[]] $Lines, [string[]] $Inventory)
    $plan = '.agents/implementation-plans/active/2026-12-18-whole-solution-remediation.md'
    if ($Paths -cnotcontains $plan -or !$Lines -or !$Inventory) { return }
    $stage = $null
    $active = $null
    $names = $null
    foreach ($line in $Lines) {
        if ($line -cmatch '^### Stage (\d+) ') { $stage = [int]$Matches[1] }
        elseif ($line -cmatch '^## ') { $stage = $null }
        elseif ($line -cmatch '^\*\*In progress ·') {
            if ($active -or $stage -notin (2..13)) { return }
            $active = $stage
        } elseif ($line -cmatch '^Service regressions:') {
            if ($names -or !$active -or $active -ne $stage -or
                $line -cnotmatch '^Service regressions: ([A-Za-z_]\w*(?:\.\w+)?(?: [A-Za-z_]\w*(?:\.\w+)?)*)$') { return }
            $names = $Matches[1].Split(' ')
        }
    }
    if (!$names) { return }
    $classes = @($names | ForEach-Object { $_.Split('.')[0] })
    $tests = $false
    foreach ($path in $Paths) {
        if ($path -ceq $plan -or $path -cmatch '^(docs/[^/]+|\.agents/context/(progress|HANDOFF|decisions))\.md$') { continue }
        if ($path -cmatch '^src/AegisSync\.(Application|Cli|Domain|Infrastructure|Presentation(\.Wpf)?|Service(\.Endpoint(\.Aegis)?)?)/.+\.(cs|xaml)$') { continue }
        if ($path -cmatch '^tests/AegisSync\.Service\.Tests/(\w+)\.cs$') {
            if ($classes -cnotcontains $Matches[1]) { return }
        } elseif ($path -cnotmatch '^tests/AegisSync\.(Application|Cli|Domain|Infrastructure|Presentation(\.Wpf)?)\.Tests/.+\.cs$') { return }
        $tests = $true
    }
    if (!$tests) { return }

    $found = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $cases = [Collections.Generic.List[string]]::new()
    foreach ($case in $Inventory) {
        if (!$case.StartsWith('aegissync.service.tests|', [StringComparison]::Ordinal)) { $cases.Add($case); continue }
        if ($case -cnotmatch '^aegissync\.service\.tests\|AegisSync\.Service\.Tests\.(\w+)\.(\w+)(?:\(|$)') { return }
        $class = $Matches[1]
        $method = "$class.$($Matches[2])"
        if ($names -ccontains $class) { $null = $found.Add($class); $cases.Add($case) }
        elseif ($names -ccontains $method) { $null = $found.Add($method); $cases.Add($case) }
    }
    if ($found.Count -ne $names.Count) { return }
    $clauses = foreach ($name in $names) {
        if ($name.Contains('.')) { "FullyQualifiedName=AegisSync.Service.Tests.$name" }
        else { "FullyQualifiedName~AegisSync.Service.Tests.$name." }
    }
    return [pscustomobject]@{
        Stage = $active
        Filter = 'FullyQualifiedName!~AegisSync.Service.Tests.|' + ($clauses -join '|')
        Cases = $cases.ToArray()
    }
}

$script:SharedServiceFixture = 'tests/AegisSync.Service.Tests/OrchestratorHttpHostFixture.cs'

# Only the shared host can inherit full coverage. Every proposal still builds,
# discovers cases, verifies fresh results and receives a new independent verdict.
function Get-HostEvidenceHash {
    param([string] $Run)
    $hashes = foreach ($name in 'proposal.json','proposal.diff','inputs.sha256','selection.json','suites.json','required.txt','discovered.txt') {
        (Get-FileHash -LiteralPath "$Run/$name" -Algorithm SHA256 -ErrorAction Stop).Hash
    }
    $reports = Get-ExportFingerprint "$Run/tests"
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::ASCII.GetBytes(($hashes -join '') + $reports)))
}

function Test-HostEvidence {
    param([string] $Run)
    $stamp = [IO.File]::ReadAllText("$Run/host-check.sha256").Trim()
    $verdict = (Get-FileHash -LiteralPath "$Run/rejected-review.json" -Algorithm SHA256 -ErrorAction Stop).Hash
    return $stamp -ceq "$(Get-HostEvidenceHash $Run)/$verdict"
}

function Find-HostCoverage {
    param([string] $Evidence, [string] $Scope, [int] $Stage, [string] $HostHash, [string] $Schema)
    try {
        # Walk only consecutive, verified review rejections, never a stale success
        # or a different stage. A focused retry cannot itself supply full coverage.
        foreach ($entry in Get-ReviewHistory $Evidence -IncludeAttempts) {
            $run = $entry.FullName
            if ((Test-Path -LiteralPath "$run/accepted.txt") -or
                !(Test-Path -LiteralPath "$run/proposal.diff" -PathType Leaf)) { return }
            $previous = Get-Content -Raw -LiteralPath "$run/proposal.json" | ConvertFrom-Json
            if ($previous.Parent -cne $Scope.Split('-')[0] -or $previous.Scope -ceq $Scope -or
                !(Get-RecordedRejection $run $previous.Scope $Schema)) { return }
            if (!(Test-HostEvidence $run)) { return }
            $selection = Get-Content -Raw -LiteralPath "$run/selection.json" | ConvertFrom-Json
            if ($selection.SharedHost -cne $HostHash -or $selection.Stage -ne $Stage) { return }
            if ($selection.Full -eq $true -and $selection.Filter -ceq '') {
                return $entry.Name
            }
        }
    } catch { return } # Unreadable or incomplete history requires a full run.
}

function Get-LocalSelection {
    param([string[]] $Paths, [string[]] $Lines, [string[]] $Inventory,
        [string] $Evidence, [string] $Scope, [string] $HostHash, [string] $Schema,
        [bool] $VersionOnly, [bool] $FullSuite, [bool] $GuideItemsOnly)
    $shared = $script:SharedServiceFixture
    $target = $null
    $baseline = $null
    $stage = $null
    if (!$FullSuite -and $Paths -ccontains $shared) {
        # Validate all other paths and selectors exactly as for any focused stage.
        # Without a mapped test file or a present host, fail back to full.
        if ($HostHash -cmatch '^[A-F0-9]{64}$' -and $Scope) {
            $other = @($Paths | Where-Object { $_ -cne $shared })
            $candidate = Get-StageSelection $other $Lines $Inventory
            if ($candidate) {
                $stage = $candidate.Stage
                $baseline = Find-HostCoverage $Evidence $Scope $stage $HostHash $Schema
                if ($baseline) { $target = $candidate }
            }
        }
    } elseif (!$FullSuite) {
        $target = Get-StageSelection $Paths $Lines $Inventory
        if ($target) { $stage = $target.Stage }
    }
    $suites = if (!$FullSuite -and !$target -and !$Lines) { Get-AffectedSuites $Paths $VersionOnly $GuideItemsOnly }
    $cases = if ($target) { $target.Cases } elseif ($suites) {
        $Inventory | Where-Object { $suites -contains $_.Split('|')[0] }
    } else { $Inventory }
    $selection = @{
        Full = (!$target -and !$suites)
        Filter = $(if ($target) { $target.Filter } else { '' })
        Suites = @($suites | Where-Object { $_ })
        CheckVersion = $VersionOnly
        Required = @($cases).Count
        Stage = $stage
        SharedHost = $HostHash
        FullHostRun = $baseline
    }
    return [pscustomobject]@{ Selection = $selection; Cases = @($cases) }
}

function Get-AffectedSuites {
    param([string[]] $Paths, [bool] $VersionOnly, [bool] $GuideItemsOnly)
    if (!$Paths) { return }
    # Keep downstream consumers in scope. Core sync and domain changes reach the
    # entire workflow. Unknown paths or changes to its build and test setup run all suites.
    $consumers = @{
        'Cli' = @('Cli')
        'Infrastructure' = @('Infrastructure', 'Cli', 'Service', 'Presentation.Wpf')
        'Presentation' = @('Presentation', 'Presentation.Wpf')
        'Presentation.Wpf' = @('Presentation.Wpf')
        'Service' = @('Service', 'Presentation.Wpf')
        'Service.Endpoint' = @('Service', 'Presentation.Wpf')
        'Service.Endpoint.Aegis' = @('Service', 'Presentation.Wpf')
    }
    $affected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $null = $affected.Add('Architecture')
    foreach ($path in $Paths) {
        if (!(Test-ReviewRequired @($path) $GuideItemsOnly)) { continue }
        if (($path -ceq 'Directory.Build.props' -and $VersionOnly) -or
            $path -cmatch '^installer/(?:AegisSync\.iss|guides\.json|(?:build-installer|Configure-Service)\.ps1|roles/(?:Aegis|Firebird|Orchestrator)\.json)\z') {
            $affected.UnionWith([string[]] @('Cli', 'Presentation.Wpf'))
        } elseif ($path -cmatch '^src/AegisSync\.([^/]+)/.+\.(cs|xaml)$' -and $consumers.ContainsKey($Matches[1])) {
            $affected.UnionWith([string[]] $consumers[$Matches[1]])
        } elseif ($path -cmatch '^tests/AegisSync\.(Application|Cli|Domain|Infrastructure|Presentation(\.Wpf)?|Service)\.Tests/.+\.cs$' -and
                  $path -cne $script:SharedServiceFixture) {
            $null = $affected.Add($Matches[1])
        } else { return }
    }
    $affected | Sort-Object | ForEach-Object { "AegisSync.$_.Tests" }
}

function Assert-PackagedGuides {
    param([string] $Tree)
    # Read the same data as build-installer.ps1 without executing the proposed build script.
    $set = Get-Content -LiteralPath "$Tree/installer/guides.json" -Raw | ConvertFrom-Json
    if ($set.edition -isnot [string] -or $set.edition -notmatch '^[a-z0-9][a-z0-9.-]*\z' -or
        $set.guides -isnot [array] -or !$set.guides.Count) { throw 'Invalid installer guide edition or list.' }
    foreach ($guide in $set.guides) {
        if ($guide -isnot [string] -or $guide -notmatch '^[a-z0-9-]+\z') { throw 'Invalid installer guide name.' }
        $file = "$Tree/output/pdf/AegisSync-$($set.edition)-$guide.pdf"
        $stream = [IO.File]::OpenRead($file)
        try {
            $header = [byte[]]::new(5)
            if ($stream.Read($header, 0, 5) -ne 5 -or [Text.Encoding]::ASCII.GetString($header) -cne '%PDF-') {
                throw "Expected a PDF guide at '$file'."
            }
        } finally { $stream.Dispose() }
    }
    $setup = Get-Content -LiteralPath "$Tree/installer/AegisSync.iss" | Where-Object { $_ -cnotmatch '^\s*;' }
    foreach ($prefix in 'Source: "{#BuildDir}\docs\{#GuidePrefix}', 'Filename: "{app}\docs\{#GuidePrefix}') {
        $pattern = [regex]::Escape($prefix) + '([a-zA-Z0-9-]+)\.pdf"'
        $names = @(foreach ($line in $setup) { if ($line -cmatch $pattern) { $Matches[1] } })
        if (!$names.Count -or (Compare-Object $set.guides $names -CaseSensitive)) {
            throw "Setup PDF files and shortcuts must match installer/guides.json. Check $prefix."
        }
    }
}

function Get-DocumentAnchors {
    param([string] $Page)
    # Simple Markdown headings, including the numbered suffix for repeated headings.
    $anchors = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($line in [IO.File]::ReadLines($Page)) {
        if ($line -notmatch '^#{1,6}\s+(.+)') { continue }
        $slug = ($Matches[1].Trim().ToLowerInvariant() -replace '[^\p{L}\p{M}\p{N}\- _]','') -replace ' ','-'
        $id = $slug
        $suffix = 0
        while (!$anchors.Add($id)) { $id = "$slug-$(++$suffix)" }
    }
    return ,$anchors
}

function Assert-GuideFiles {
    param([string] $Tree)
    Assert-PackagedGuides $Tree
    # Include unchanged pages to catch inbound links after a document, heading or image is removed.
    $pages = @("$Tree/README.md")
    foreach ($dir in 'docs','.agents/context','.agents/implementation-plans','.agents/archive/phase-notes') {
        if (Test-Path -LiteralPath "$Tree/$dir") {
            $pages += Get-ChildItem -LiteralPath "$Tree/$dir" -File -Filter '*.md' -Recurse |
                Where-Object { Test-DocumentationPath ([IO.Path]::GetRelativePath($Tree, $_.FullName).Replace('\','/')) } |
                ForEach-Object FullName
        }
    }
    $anchors = @{}
    foreach ($page in $pages) {
        if (!(Test-Path -LiteralPath $page -PathType Leaf)) { continue }
        $parent = Split-Path -Parent $page
        Get-Content -LiteralPath $page | ForEach-Object {
            foreach ($link in [regex]::Matches($_, '\]\((?<file>[\w./%-]*)(?:#(?<anchor>[^)\s]*))?\)')) {
                $relative = [Uri]::UnescapeDataString($link.Groups['file'].Value)
                $target = if ($relative) { [IO.Path]::GetFullPath($relative, $parent) } else { $page }
                if ([IO.Path]::IsPathRooted($relative) -or
                    [IO.Path]::GetRelativePath($Tree, $target) -match '^\.\.([\\/]|$)' -or
                    !(Test-Path -LiteralPath $target) -or
                    ($target -match '\.(md|pdf|png|jpe?g)\z' -and ![IO.File]::Exists($target))) {
                    throw "Missing local guide link '$relative' in $page."
                }
                $anchor = [Uri]::UnescapeDataString($link.Groups['anchor'].Value)
                if ($anchor -and $target -match '\.md\z') {
                    if (!$anchors.ContainsKey($target)) { $anchors[$target] = Get-DocumentAnchors $target }
                    if (!$anchors[$target].Contains($anchor)) { throw "Missing heading '$relative#$anchor' in link from $page." }
                }
            }
        }
    }
    if (Test-Path -LiteralPath "$Tree/AegisSync.slnx") {
        $solution = [Xml.Linq.XDocument]::Load("$Tree/AegisSync.slnx")
        foreach ($entry in $solution.Descendants('File')) {
            $path = $entry.Attribute('Path').Value
            if ($path -match '\.(md|pdf)\z' -and !(Test-Path -LiteralPath "$Tree/$path" -PathType Leaf)) {
                throw "Missing solution document $path."
            }
        }
    }
    Write-Host 'Local documentation links, headings, solution references and packaged guides checked.'
}

function Assert-InstallerInputs {
    param([string] $Tree)
    # Parse the scripts and templates without publishing, registering services or running setup.
    foreach ($script in 'build-installer.ps1','Configure-Service.ps1') {
        $errors = $null
        $null = [Management.Automation.Language.Parser]::ParseFile("$Tree/installer/$script", [ref]$null, [ref]$errors)
        if ($errors) { throw "Cannot parse $script. $($errors[0].Message)" }
    }
    foreach ($role in 'Orchestrator','Firebird','Aegis') {
        $template = Get-Content -Raw -LiteralPath "$Tree/installer/roles/$role.json" | ConvertFrom-Json
        $expected = if ($role -eq 'Orchestrator') { 'orchestrator' } else { 'endpoint' }
        if ($template.Role -cne $expected -or $template.PairingKey -cne '' -or
            ($expected -eq 'endpoint' -and $template.EndpointId -cne $role.ToLowerInvariant())) {
            throw "Check the role, endpoint identity and blank pairing key in $role.json."
        }
    }
    foreach ($line in Get-Content -LiteralPath "$Tree/installer/AegisSync.iss") {
        if ($line -match '^Source: "\{#RepoDir\}\\([^"]+)"' -and
            !(Test-Path -LiteralPath "$Tree/$($Matches[1])" -PathType Leaf)) {
            throw "Missing setup source. $line"
        }
    }
    Write-Host 'Installer scripts, service templates and repository sources checked.'
}

function Test-GuideItemsOnly {
    param([string] $Before, [string] $After)
    # Ignore only plain document entries directly under solution folders. All projects,
    # configurations, attributes and other nodes must still match the parent.
    try {
        $documents = foreach ($text in $Before, $After) {
            $doc = [Xml.Linq.XDocument]::Parse($text)
            if ($doc.DocumentType -or $doc.Root.Name.ToString() -cne 'Solution') { return $false }
            foreach ($folder in $doc.Root.Elements('Folder')) {
                foreach ($item in @($folder.Elements('File'))) {
                    $path = $item.Attribute('Path')
                    if ($path -and !$item.FirstNode -and @($item.Attributes()).Count -eq 1 -and
                        $path.Value -cmatch '^(?:[\w.-]+/)*[\w.-]+\.(md|pdf)\z' -and
                        $path.Value -notmatch '(^|/)\.\.?/' -and (Test-DocumentationPath $path.Value)) {
                        $item.Remove()
                    }
                }
            }
            $doc
        }
        return [Xml.Linq.XNode]::DeepEquals($documents[0], $documents[1])
    } catch { return $false }
}

function Test-GuideSolutionChange {
    param([string[]] $Paths, [string] $Parent, [string] $Tree)
    if ($Paths -cnotcontains 'AegisSync.slnx' -or !(Test-Path -LiteralPath "$Tree/AegisSync.slnx" -PathType Leaf)) {
        return $false
    }
    $before = & git show "${Parent}:AegisSync.slnx" 2>$null
    if ($LASTEXITCODE -ne 0) { return $false }
    return Test-GuideItemsOnly ($before -join "`n") ([IO.File]::ReadAllText("$Tree/AegisSync.slnx"))
}

function Test-CiDocumentationOnly {
    param([string] $Base, [string] $Tree, [string] $Evidence)
    # CI checks out the push tip or the synthetic PR merge. Only narrow a known, clean comparison.
    if ($Base -cnotmatch '^[0-9a-f]{40}\z' -or $Base -match '^0+$') { return $false }
    $null = & git rev-parse --verify --quiet "$Base^{commit}"
    if ($LASTEXITCODE -ne 0 -or (Invoke-GateGit status --porcelain)) { return $false }
    $paths = @(Get-ProposedPaths $Base $Evidence)
    if (!$paths) { return $false }
    $guideItemsOnly = Test-GuideSolutionChange $paths $Base $Tree
    return !(Test-ReviewRequired $paths $guideItemsOnly)
}

function Get-VersionFields {
    param([string] $Text)
    if (!$Text) { return }
    try { $props = [Xml.Linq.XDocument]::Parse($Text.Trim(), [Xml.Linq.LoadOptions]::PreserveWhitespace) }
    catch { return }
    if ($props.DocumentType -or $props.Root.Name.ToString() -cne 'Project') { return }
    $fields = @{}
    foreach ($name in 'Version','AssemblyVersion','FileVersion','InformationalVersion') {
        $nodes = @($props.Descendants() | Where-Object { $_.Name.LocalName -eq $name })
        if ($nodes.Count -ne 1) { return }
        $node = $nodes[0]
        if ($node.Name.ToString() -cne $name -or $node.Parent.Name.ToString() -cne 'PropertyGroup' -or
            $node.Parent.Parent -ne $props.Root -or $node.HasAttributes -or $node.Parent.HasAttributes -or
            @($node.Nodes()).Count -ne 1 -or $node.FirstNode.NodeType -ne 'Text' -or !$node.Value.Trim()) { return }
        $fields[$name] = $node.Value
        $node.Value = '#version#'
    }
    return @{ Fields = $fields; Template = $props.ToString([Xml.Linq.SaveOptions]::DisableFormatting) }
}

function Test-VersionOnlyProps {
    param([string] $Before, [string] $After)
    $old = Get-VersionFields $Before
    $new = Get-VersionFields $After
    return ($null -ne $old -and $null -ne $new -and $old.Template -ceq $new.Template)
}

function Assert-ExecutableVersions {
    param([hashtable] $Version)
    $hosts = [ordered]@{
        'AegisSync.Cli' = 'aegissync'
        'AegisSync.Presentation.Wpf' = 'AegisSync.Presentation.Wpf'
        'AegisSync.Service' = 'AegisSync.Service'
        'AegisSync.Service.Endpoint' = 'AegisSync.Service.Endpoint'
        'AegisSync.Service.Endpoint.Aegis' = 'AegisSync.Service.Endpoint.Aegis'
    }
    foreach ($project in $hosts.Keys) {
        $dll = @(Get-ChildItem -Path "src/$project/bin/Release/net11.0*/$($hosts[$project]).dll" -File)
        if ($dll.Count -ne 1) { throw "Expected one compiled assembly for $project." }
        $assembly = [Reflection.AssemblyName]::GetAssemblyName($dll[0].FullName).Version.ToString()
        $info = $dll[0].VersionInfo
        $assets = Get-Content -Raw -LiteralPath "src/$project/obj/project.assets.json" | ConvertFrom-Json
        if ($assembly -cne $Version.AssemblyVersion -or $info.FileVersion -cne $Version.FileVersion -or
            $info.ProductVersion -cne $Version.InformationalVersion -or $assets.project.version -cne $Version.Version) {
            throw "Compiled version or package metadata differs from Directory.Build.props for $project."
        }
        [pscustomobject]@{ Project = $project; Assembly = $assembly; File = $info.FileVersion
            Display = $info.ProductVersion; Package = $assets.project.version }
    }
}

# CI never passes proposal paths and always requires the complete inventory.
function Invoke-Verification {
    param([string] $Tree, [string] $Evidence, [string[]] $LocalPaths = @(), [string] $Scope = '',
        [string] $ParentProps, [switch] $FullSuite, [bool] $GuideItemsOnly)
    Push-Location -LiteralPath $Tree
    try {
        $planPath = '.agents/implementation-plans/active/2026-12-18-whole-solution-remediation.md'
        $planLines = if ($LocalPaths -ccontains $planPath -and (Test-Path -LiteralPath $planPath)) {
            Get-Content -LiteralPath $planPath
        }
        $shared = $script:SharedServiceFixture
        $hostHash = if ($LocalPaths -ccontains $shared -and (Test-Path -LiteralPath $shared -PathType Leaf)) {
            (Get-FileHash -LiteralPath $shared -Algorithm SHA256).Hash
        }
        $env:AEGISSYNC_RUN_UI_TESTS = '0'
        $env:AEGISSYNC_RUN_PERF_TESTS = '1'
        $results = Join-Path $Evidence 'tests'
        $analysis = New-Item -ItemType Directory -Path "$Evidence/analyzers"
        & dotnet build AegisSync.slnx -c Release -nodeReuse:false -p:RunAnalyzers=true "-p:AegisAnalysisDirectory=$($analysis.FullName)" -v:q
        if ($LASTEXITCODE -ne 0) { throw 'Solution build or architecture analyzer failed.' }
        Assert-AnalysisReceipts $Tree $analysis.FullName
        $expected = @(Get-UnfilteredCases)
        $projects = @(Get-ChildItem -LiteralPath 'tests' -Directory -Filter 'AegisSync.*.Tests')
        $inventory = @{}
        foreach ($case in $expected) { $inventory[$case.Split('|')[0]] = 1 }
        Assert-RequiredSuites $inventory $projects.Name
        $expected | Set-Content -LiteralPath "$Evidence/discovered.txt"
        $versionOnly = $false
        if ($LocalPaths -ccontains 'Directory.Build.props' -and $ParentProps -and (Test-Path -LiteralPath 'Directory.Build.props')) {
            $props = Get-Content -Raw -LiteralPath 'Directory.Build.props'
            $versionOnly = Test-VersionOnlyProps $ParentProps $props
            if ($versionOnly) {
                @(Assert-ExecutableVersions (Get-VersionFields $props).Fields) |
                    ConvertTo-Json | Set-Content -LiteralPath "$Evidence/version-check.json"
            }
        }
        $pick = Get-LocalSelection $LocalPaths $planLines $expected $Evidence $Scope $hostHash `
            "$PSScriptRoot/review.schema.json" $versionOnly $FullSuite $GuideItemsOnly
        $selection = $pick.Selection
        $expected = $pick.Cases
        $filter = $selection.Filter
        if ($selection.Suites.Count) {
            Write-Host "Focused suites: $($selection.Suites -join ', ')."
        } elseif (!$selection.Full) {
            Write-Host "Focused Service checks for Stage $($selection.Stage). Seven other suites in full."
            if ($selection.FullHostRun) { Write-Host "Unchanged shared test host verified in $($selection.FullHostRun)." }
        }
        $expected | Set-Content -LiteralPath "$Evidence/required.txt"
        $selection | ConvertTo-Json | Set-Content -LiteralPath "$Evidence/selection.json"
        $settings = "-p:VSTestTestCaseFilter=$filter", '-p:VSTestSetting=', '-p:RunSettingsFilePath=', '-p:VSTestCLIRunSettings='
        $testInputs = if ($selection.Suites.Count) {
            foreach ($suite in $selection.Suites) {
                $project = "tests/$suite/$suite.csproj"
                if (!(Test-Path -LiteralPath $project) -or !$inventory[$suite]) { throw "Missing selected suite $suite." }
                $project
            }
        } else { 'AegisSync.slnx' }
        foreach ($testInput in $testInputs) {
            $logger = if ($selection.Suites.Count) { "trx;LogFilePrefix=$([IO.Path]::GetFileNameWithoutExtension($testInput))" } else { 'trx' }
            & dotnet test $testInput -c Release --no-build --no-restore -nodeReuse:false -m:1 @settings --logger $logger --results-directory $results
            if ($LASTEXITCODE -ne 0) { throw "Noninteractive verification failed for $testInput." }
        }

        $suites = @{}
        $observed = [Collections.Generic.List[string]]::new()
        foreach ($report in Get-ChildItem -LiteralPath $results -Filter '*.trx' -File) {
            [xml] $test = Get-Content -LiteralPath $report.FullName -Raw
            $counts = $test.TestRun.ResultSummary.Counters
            $name = [IO.Path]::GetFileNameWithoutExtension(@($test.TestRun.TestDefinitions.UnitTest)[0].storage)
            Assert-TestOutcomes $name $test
            foreach ($case in Get-ReportedCases $name $test) { $observed.Add($case) }
            if ($suites.ContainsKey($name)) { throw "Duplicate suite results for $name." }
            $suites[$name] = [int] $counts.passed
        }
        if (!$selection.Suites.Count) { Assert-RequiredSuites $suites $projects.Name }
        Assert-Discovery $expected $observed.ToArray()
        $suites | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Evidence 'suites.json')
        $signals = Join-Path $Tree 'artifacts/architecture/signals.json'
        Copy-Item -LiteralPath $signals -Destination $Evidence
        $data = Get-Content -LiteralPath $signals -Raw | ConvertFrom-Json
        foreach ($signal in $data.Increases) {
            Write-Warning "$($signal.Metric) increased from $($signal.Before) to $($signal.Current). Review required."
        }
        & pwsh -NoProfile -File ./tools/architecture/Test-Gate.ps1
        if ($LASTEXITCODE -ne 0) { throw 'Architecture gate self-checks failed.' }

    } finally { Pop-Location }
}
