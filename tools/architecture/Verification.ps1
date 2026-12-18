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

# Run the same deterministic checks locally and on the Windows CI runner.
function Invoke-Verification {
    param([string] $Tree, [string] $Evidence)
    Push-Location -LiteralPath $Tree
    try {
        $env:AEGISSYNC_RUN_UI_TESTS = '0'
        $env:AEGISSYNC_RUN_PERF_TESTS = '1'
        $results = Join-Path $Evidence 'tests'
        $analysis = New-Item -ItemType Directory -Path "$Evidence/analyzers"
        & dotnet build AegisSync.slnx -c Release -nodeReuse:false -p:RunAnalyzers=true "-p:AegisAnalysisDirectory=$($analysis.FullName)" -v:q
        if ($LASTEXITCODE -ne 0) { throw 'Solution build or architecture analyzer failed.' }
        Assert-AnalysisReceipts $Tree $analysis.FullName
        $expected = @(Get-UnfilteredCases)
        $expected | Set-Content -LiteralPath "$Evidence/discovered.txt"
        $unfiltered = '-p:VSTestTestCaseFilter=', '-p:VSTestSetting=', '-p:RunSettingsFilePath=', '-p:VSTestCLIRunSettings='
        & dotnet test AegisSync.slnx -c Release --no-build --no-restore -nodeReuse:false -m:1 @unfiltered --logger trx --results-directory $results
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
