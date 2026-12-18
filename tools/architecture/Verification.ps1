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

function Get-UnfilteredCases {
    # Discover from compiled containers, without the MSBuild test selection or project run settings.
    $files = Get-ChildItem -Path 'tests/*/bin/Release/net11.0*/AegisSync.*.Tests.dll' -File |
        Where-Object { $_.BaseName -eq $_.Directory.Parent.Parent.Parent.Name }
    if (!$files) { throw 'No test assemblies found for discovery.' }
    foreach ($file in $files) {
        $cases = & dotnet vstest $file.FullName --ListTests
        if ($LASTEXITCODE -ne 0) { throw "Unfiltered test discovery failed for $($file.Name)." }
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
        [string] $Evidence, [string] $Scope, [string] $HostHash, [string] $Schema)
    $shared = $script:SharedServiceFixture
    $target = $null
    $baseline = $null
    $stage = $null
    if ($Paths -ccontains $shared) {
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
    } else {
        $target = Get-StageSelection $Paths $Lines $Inventory
        if ($target) { $stage = $target.Stage }
    }
    $cases = if ($target) { $target.Cases } else { $Inventory }
    $selection = @{
        Full = (!$target)
        Filter = $(if ($target) { $target.Filter } else { '' })
        Required = @($cases).Count
        Stage = $stage
        SharedHost = $HostHash
        FullHostRun = $baseline
    }
    return [pscustomobject]@{ Selection = $selection; Cases = @($cases) }
}

# CI never passes proposal paths and always requires the complete inventory.
function Invoke-Verification {
    param([string] $Tree, [string] $Evidence, [string[]] $LocalPaths = @(), [string] $Scope = '')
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
        $expected | Set-Content -LiteralPath "$Evidence/discovered.txt"
        $pick = Get-LocalSelection $LocalPaths $planLines $expected $Evidence $Scope $hostHash "$PSScriptRoot/review.schema.json"
        $selection = $pick.Selection
        $expected = $pick.Cases
        $filter = $selection.Filter
        if (!$selection.Full) {
            Write-Host "Focused Service checks for Stage $($selection.Stage). Seven other suites in full."
            if ($selection.FullHostRun) { Write-Host "Unchanged shared test host verified in $($selection.FullHostRun)." }
        }
        $expected | Set-Content -LiteralPath "$Evidence/required.txt"
        $selection | ConvertTo-Json | Set-Content -LiteralPath "$Evidence/selection.json"
        $settings = "-p:VSTestTestCaseFilter=$filter", '-p:VSTestSetting=', '-p:RunSettingsFilePath=', '-p:VSTestCLIRunSettings='
        & dotnet test AegisSync.slnx -c Release --no-build --no-restore -nodeReuse:false -m:1 @settings --logger trx --results-directory $results
        if ($LASTEXITCODE -ne 0) { throw 'Noninteractive verification failed.' }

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
        $discovered = Get-ChildItem -LiteralPath 'tests' -Directory -Filter 'AegisSync.*.Tests' |
            Select-Object -ExpandProperty Name
        Assert-RequiredSuites $suites $discovered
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
