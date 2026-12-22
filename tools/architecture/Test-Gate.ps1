# Exercise the fail-closed reviewer contract offline, without an account or a second model call.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Snapshot.ps1"
. "$PSScriptRoot/Review.ps1"
. "$PSScriptRoot/Verification.ps1"

function Assert-Blocked {
    param([scriptblock] $Action)
    try { & $Action } catch { return }
    throw 'The gate accepted invalid review evidence.'
}

function New-TestGuideSet {
    param([string] $Root)
    $null = New-Item -ItemType Directory -Force -Path "$Root/installer","$Root/output/pdf"
    Set-Content -LiteralPath "$Root/installer/guides.json" -Value '{"edition":"test","guides":["Manual"]}'
    Set-Content -LiteralPath "$Root/output/pdf/AegisSync-test-Manual.pdf" -Value '%PDF-1.7'
    Set-Content -LiteralPath "$Root/installer/AegisSync.iss" -Value @(
        'Source: "{#BuildDir}\docs\{#GuidePrefix}Manual.pdf"'
        'Name: "{group}\Manual"; Filename: "{app}\docs\{#GuidePrefix}Manual.pdf"'
    )
}

function Test-DiscoveryEncoding {
    # Emit the bytes VSTest writes for truncated xUnit arguments, even with no UTF-8 terminal.
    function dotnet {
        if ($args[1] -eq 'failure') { & pwsh -NoProfile -Command 'exit 1'; return }
        & pwsh -NoProfile -Command '[Console]::OpenStandardOutput().Write([Text.Encoding]::UTF8.GetBytes("    Prøve···"))'
    }
    $previous = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = [Text.Encoding]::GetEncoding(437)
        $line = Get-TestList 'example.dll'
        if ($line -cne '    Prøve···' -or [Console]::OutputEncoding.CodePage -ne 437) {
            throw 'Test discovery corrupted a UTF-8 name or changed the caller encoding.'
        }
        Assert-Blocked { Get-TestList 'failure' }
        if ([Console]::OutputEncoding.CodePage -ne 437) { throw 'Discovery failure left a changed encoding.' }
    } finally { [Console]::OutputEncoding = $previous }
}

# Model two successive review corrections. No previous verdict or TRX is counted
# toward the new proposal, only evidence that this exact shared host ran in full.
function Test-HostRetry {
    param([string] $Root, [string] $Schema, [hashtable] $Decision, [string[]] $Paths,
        [string[]] $Plan, [string[]] $Cases)
    $files = $Paths + $script:SharedServiceFixture
    $hash = 'A' * 64
    $first = (New-Item -ItemType Directory -Path "$Root/initial").FullName
    $retry = (New-Item -ItemType Directory -Path "$Root/correction").FullName
    $next = (New-Item -ItemType Directory -Path "$Root/again").FullName
    function Save-TestRunEvidence([string] $Directory, [string] $Id, $Pick) {
        @{ Parent='parent'; Tree=$Id; Scope="parent-$Id"; Files=$files } |
            ConvertTo-Json | Set-Content -LiteralPath "$Directory/proposal.json"
        $rejection = $Decision.Clone()
        $rejection.scope = "parent-$Id"
        $rejection.verdict = 'block'
        $rejection.blockers = @('Fix handling')
        $session = (New-Item -ItemType Directory -Path "$Directory/private").FullName
        $Pick.Selection | ConvertTo-Json | Set-Content -LiteralPath "$Directory/selection.json"
        $null = New-Item -ItemType Directory -Path "$Directory/tests"
        foreach ($file in 'inputs.sha256','required.txt','discovered.txt','suites.json','tests/report.trx','proposal.diff') {
            Set-Content -LiteralPath "$Directory/$file" -Value $Id
        }
        Assert-Blocked {
            Invoke-CheckedVerdict $session "parent-$Id" $Schema $Directory {
                param($destination)
                $rejection | ConvertTo-Json | Set-Content -LiteralPath $destination
            } -HostCoverage (Get-HostEvidenceHash $Directory)
        }
    }
    $initial = Get-LocalSelection $files $Plan $Cases $first 'parent-one' $hash $Schema
    if (!$initial.Selection.Full) { throw 'A new shared host needs full coverage.' }
    Save-TestRunEvidence $first 'one' $initial
    $focused = Get-LocalSelection $files $Plan $Cases $retry 'parent-two' $hash $Schema
    if ($focused.Selection.Full -or $focused.Selection.FullHostRun -cne 'initial') {
        throw 'A verified, unchanged host should permit focused retries.'
    }
    Assert-Discovery $Cases[0..3] $focused.Cases
    Save-TestRunEvidence $retry 'two' $focused
    $third = Get-LocalSelection $files $Plan $Cases $next 'parent-three' $hash $Schema
    if ($third.Selection.FullHostRun -cne 'initial') { throw 'The original full run must remain identifiable.' }
    foreach ($case in 'changed','unknown','parent','stage','closing','unmapped','ci','exact','modified-diff','lost-rejection','modified-rejection','broken','missing') {
        $scope = 'parent-three'
        $actual = $hash
        $lines = $Plan.Clone()
        $changed = $files
        switch ($case) {
            'changed' { $actual = 'B' * 64 }
            'unknown' { $actual = '' }
            'parent' { $scope = 'different-three' }
            'stage' { $lines[0] = '### Stage 6 — Different' }
            'closing' { $lines[0] = '### Stage 14 — Close' }
            'unmapped' { $changed += 'tests/AegisSync.Service.Tests/OtherHost.cs' }
            'ci' { $changed = @() }
            'exact' { $scope = 'parent-two' }
            'modified-diff' { Add-Content -LiteralPath "$first/proposal.diff" -Value 'changed' }
            'lost-rejection' {
                $saved = [IO.File]::ReadAllText("$retry/rejected-review.json")
                [IO.File]::Delete("$retry/rejected-review.json")
            }
            'modified-rejection' {
                $saved = [IO.File]::ReadAllText("$retry/rejected-review.json")
                [IO.File]::WriteAllText("$retry/rejected-review.json", $saved.Replace('Fix handling', 'Changed blocker'))
                if (!(Get-RecordedRejection $retry 'parent-two' $Schema)) { throw 'Expected a well-formed rejection.' }
            }
            'broken' { Add-Content -LiteralPath "$first/tests/report.trx" -Value 'changed' }
            'missing' {
                Set-Content -LiteralPath "$first/tests/report.trx" -Value 'one'
                [IO.File]::Delete("$retry/host-check.sha256")
            }
        }
        $pick = Get-LocalSelection $changed $lines $Cases $next $scope $actual $Schema
        if (!$pick.Selection.Full) { throw "Expected full verification for $case." }
        if ($case -eq 'modified-diff') { Set-Content -LiteralPath "$first/proposal.diff" -Value 'one' }
        if ($case -in 'lost-rejection','modified-rejection') { [IO.File]::WriteAllText("$retry/rejected-review.json", $saved) }
    }
}

function Test-ExclusiveReview {
    param([string] $Root, [string] $Schema, [hashtable] $Passed)
    $first = (New-Item -ItemType Directory -Path "$Root/first").FullName
    $second = (New-Item -ItemType Directory -Path "$Root/second").FullName
    $stale = (New-Item -ItemType Directory -Path "$Root/stale").FullName
    $session = (New-Item -ItemType Directory -Path "$Root/invalid").FullName
    $paths = @('src/File.cs')
    $proposal = @{ Parent='parent'; Tree='first'; Scope='parent-first'; Files=$paths }
    $proposal | ConvertTo-Json | Set-Content -LiteralPath "$first/proposal.json","$second/proposal.json"
    $denied = $Passed.Clone()
    $denied.scope = $proposal.Scope
    $denied.verdict = 'block'
    $denied.blockers = @('Unresolved responsibility')
    Assert-Blocked {
        Invoke-CheckedVerdict $session 'parent-stale' $Schema $stale {
            param($destination)
            $denied | ConvertTo-Json | Set-Content -LiteralPath $destination
        }
    }
    if (!(Test-Path "$stale/invalid-review.json") -or (Test-Path "$stale/rejected-review.json")) {
        throw 'A verdict for another scope must remain diagnostic only.'
    }
    # Older runs may have retained invalid responses as rejections.
    Copy-Item -LiteralPath "$stale/invalid-review.json" -Destination "$stale/rejected-review.json"
    foreach ($key in 'Scope','Parent','Tree') {
        $wrong = $proposal.Clone()
        $wrong[$key] = 'unrelated'
        $wrong | ConvertTo-Json | Set-Content -LiteralPath "$stale/proposal.json"
        if (Get-ReviewFocus $second $proposal.Scope $paths $Schema) { throw 'Misattributed decision.' }
    }
    $private = (New-Item -ItemType Directory -Path "$Root/reviewer").FullName
    try {
        Invoke-ExclusiveReview $first $proposal.Scope $paths $Schema {
            # Start the second process only once the first owns the decision and before it records rejection.
            $other = Start-Job -ArgumentList "$PSScriptRoot/Review.ps1",$second,$Schema,$Passed -ScriptBlock {
                param($helper,$folder,$schemaPath,$pass)
                $ErrorActionPreference = 'Stop'
                . $helper
                try {
                    Invoke-ExclusiveReview $folder 'parent-first' @('src/File.cs') $schemaPath {
                        $pass.scope = 'parent-first'
                        $pass | ConvertTo-Json | Set-Content -LiteralPath "$folder/review.json"
                    }
                    'unexpected approval'
                } catch {
                    if ($_.Exception.Message -notlike 'Cannot acquire exclusive review*') { throw }
                    'busy'
                }
            }
            try {
                if (!(Wait-Job -Job $other -Timeout 45) -or (Receive-Job -Job $other -ErrorAction Stop) -ne 'busy') {
                    throw 'A competing process entered the review.'
                }
            } finally { Remove-Job -Job $other -Force }
            Invoke-CheckedVerdict $private $proposal.Scope $Schema $first {
                param($destination)
                $denied | ConvertTo-Json | Set-Content -LiteralPath $destination
            }
        }
        throw 'The first review must fail.'
    } catch {
        if ($_.Exception.Message -notlike 'Independent review blocked acceptance.*') { throw }
    }
    try {
        Invoke-ExclusiveReview $second $proposal.Scope $paths $Schema { throw 'Unexpected repeat review.' }
        throw 'The second review did not see the recorded rejection.'
    } catch {
        if ($_.Exception.Message -notlike 'Unchanged rejected proposal.*') { throw }
    }
    if ((Test-Path "$first/accepted.txt") -or (Test-Path "$second/accepted.txt")) { throw 'Unexpected receipt.' }

    # Verify a successful receipt, release after success, and no receipt if the final export fails.
    $valid = $Passed.Clone()
    $valid.scope = 'parent-fixed'
    foreach ($attempt in 'success','changed','after-change') {
        $folder = (New-Item -ItemType Directory -Path "$Root/$attempt").FullName
        $result = "$folder/accepted.txt"
        try {
            Invoke-ExclusiveReview $folder $valid.scope $paths $Schema {
                $valid | ConvertTo-Json | Set-Content -LiteralPath "$folder/review.json"
                if (Test-Path $result) { throw 'Premature acceptance.' }
                if ($attempt -eq 'changed') { throw 'Final export differs.' }
            }
            if ($attempt -eq 'changed' -or [IO.File]::ReadAllText($result) -cne $valid.scope) {
                throw 'Expected a receipt only after final verification.'
            }
        } catch {
            if ($attempt -ne 'changed' -or $_.Exception.Message -ne 'Final export differs.' -or
                (Test-Path $result)) { throw }
        }
    }
}

function Test-ReviewerProcess {
    param([string] $Root)
    $exe = (Get-Process -Id $PID).Path
    $read = '[Console]::Error.Write([Console]::In.ReadToEnd())'
    Invoke-ReviewerProcess $exe @('-NoProfile','-Command',$read) 'Ændring' "$Root/success.log"
    if ([IO.File]::ReadAllText("$Root/success.log") -cne 'Ændring') { throw 'Prompt or log was corrupted.' }
    Assert-Blocked { Invoke-ReviewerProcess $exe @('-NoProfile','-Command',"$read; exit 1") 'failure' "$Root/failure.log" }
    if ([IO.File]::ReadAllText("$Root/failure.log") -cne 'failure') { throw 'Missing failure diagnostics.' }
    # Leave the prompt unread so a synchronous pipe write would hang the test.
    $stall = '[Console]::Error.WriteLine($PID); Start-Sleep -Seconds 60'
    try {
        Invoke-ReviewerProcess $exe @('-NoProfile','-Command',$stall) ('x' * 1048576) "$Root/stall.log" ([TimeSpan]::FromSeconds(3))
        throw 'A stalled reviewer was accepted.'
    } catch {
        if ($_.Exception.Message -notlike 'Reviewer timed out*') { throw }
    }
    $childId = [int][IO.File]::ReadAllText("$Root/stall.log").Trim()
    if (!$childId -or !(Test-Path "$Root/stall.log.timeout.txt") -or
        (Get-Process -Id $childId -ErrorAction SilentlyContinue)) { throw 'Reviewer timeout did not stop the child and retain diagnostics.' }
}

$baseline = 'namespace A; public sealed class RetryTests { [Fact] public void Existing() { Assert.True(Ok()); } }'
$extra = '[Fact] public void Another() { Assert.False(Invalid()); }'
$insert = $baseline.Insert($baseline.Length - 1, $extra)
foreach ($prefix in 'global /*comment*/ using FactAttribute = Other;', 'using Fact = Other;', 'global using X;') {
    if (Test-OnlyNewMethods '' "$prefix $baseline" 'RetryTests') { throw 'A using can alter test discovery.' }
}
foreach ($attr in '[Fact(Skip="slow")]', '[Other]', '[Fact][ModuleInitializerAttribute]', '[Theory][Custom]') {
    if (Test-OnlyNewMethods '' $baseline.Replace('[Fact]', $attr) 'RetryTests') { throw "Unsupported attribute $attr" }
}
if (!(Test-OnlyNewMethods '' $baseline.Replace('[Fact]', '[Theory][InlineData(1)]').Replace('Existing()', 'Existing(int value)') 'RetryTests')) {
    throw 'An ordinary new theory should require deterministic verification only.'
}
foreach ($arg in 'Skip = "Set AEGISSYNC_RUN_UI_TESTS=1 to run WPF UI automation tests."',
         'Explicit = true','S\u006bip = "escaped"','SkipUnless = "SomeCondition"','custom: 2') {
    $theory = '[Theory][InlineData(1, ' + $arg + ')] public void Added(int value) { Assert.Equal(1, value); }'
    if ((Test-OnlyNewMethods '' "namespace A; public class RetryTests { $theory }" 'RetryTests') -or
        (Test-OnlyNewMethods $baseline $insert.Replace($extra, $theory) 'RetryTests')) {
        throw "Named arguments on a theory row require independent coverage review. $arg"
    }
}
if (!(Test-OnlyNewMethods '' $baseline 'RetryTests') -or !(Test-OnlyNewMethods $baseline $insert 'RetryTests')) {
    throw 'A standalone new test or method should only need deterministic verification.'
}
foreach ($unsafe in $insert.Replace('True(Ok())','True(true)'), $insert.Replace('Assert.True','return; Assert.True'),
    $insert.Replace('Another','Existing'), $insert.Replace('[Fact]', '[Fact(Skip="slow")]'),
    $insert.Replace('public sealed', '[Collection("x")] public sealed'), $insert.Replace('Another','Dispose')) {
    if (Test-OnlyNewMethods $baseline $unsafe 'RetryTests') { throw 'Existing coverage may have changed.' }
}
if ((Get-TestReviewScope @('tests/AegisSync.Architecture.Tests/GateTests.cs') 'p' 's') -ne 'Fix' -or
    (Get-TestReviewScope @('tests/AegisSync.Service.Tests/Fixture.cs') 'p' 's') -ne 'Fix' -or
    (Get-TestReviewScope @('tests/AegisSync.Service.Tests/JobTests.cs','src/App.cs') 'p' 's') -ne 'Fix') {
    throw 'Production or enforcement changes always require independent review.'
}

$suites = @{}
foreach ($suite in 'Application','Architecture','Cli','Domain','Infrastructure','Presentation','Presentation.Wpf','Service') {
    $suites["AegisSync.$suite.Tests"] = 1
}
Assert-RequiredSuites $suites @($suites.Keys)
$passing = @($suites.Keys | ForEach-Object { "$_.Passing" })
$allCases = $passing + 'AegisSync.Service.Tests.RequiredRegression'
Assert-Discovery $allCases $allCases
Assert-Blocked { Assert-Discovery $allCases $passing }
Assert-Blocked { Assert-Discovery $allCases ($passing + $passing[0]) }
$assemblyCases = @((Get-CaseIdentity 'First' 'Shared'), (Get-CaseIdentity 'Second' 'Shared'))
[xml] $sample = '<TestRun><TestDefinitions><UnitTest id="a" storage="first.dll"/></TestDefinitions><Results><UnitTestResult testId="a" testName="Shared"/></Results></TestRun>'
$firstCase = Get-ReportedCases 'First' $sample
Assert-Discovery $assemblyCases @($firstCase, (Get-CaseIdentity 'SECOND' 'Shared'))
Assert-Blocked { Assert-Discovery $assemblyCases @($firstCase, $firstCase) }
Assert-Blocked { Get-ReportedCases 'Second' $sample }
$sample.TestRun.Results.UnitTestResult.testId = 'unknown'
Assert-Blocked { Get-ReportedCases 'First' $sample }
foreach ($name in $suites.Keys) {
    $missing = $suites.Clone()
    $missing.Remove($name)
    Assert-Blocked { Assert-RequiredSuites $missing @($missing.Keys) }
}
Assert-Blocked { Assert-RequiredSuites $suites @('AegisSync.Future.Tests') }

# The closed remediation plan's explicit scope remains recognizable on historical branches.
$planFile = '.agents/implementation-plans/active/2026-12-18-whole-solution-remediation.md'
$planText = @('### Stage 3 — Recovery', '**In progress · Recovery**', 'Service regressions: RetryTests.Intact QueueTests')
$inputs = @($planFile, 'src/AegisSync.Application/Services/Retry.cs', 'tests/AegisSync.Service.Tests/RetryTests.cs')
$inventory = @(
    'aegissync.architecture.tests|Architecture.Layering'
    'aegissync.service.tests|AegisSync.Service.Tests.RetryTests.Intact(index: 1)'
    'aegissync.service.tests|AegisSync.Service.Tests.RetryTests.Intact(index: 2)'
    'aegissync.service.tests|AegisSync.Service.Tests.QueueTests.New'
    'aegissync.service.tests|AegisSync.Service.Tests.RetryTests.IntactButUnrelated'
)
$pick = Get-StageSelection $inputs $planText $inventory
Assert-Discovery $inventory[0..3] $pick.Cases
Assert-Blocked { Assert-Discovery $pick.Cases $inventory[0..2] }
foreach ($path in 'tools/architecture/Review.ps1','Directory.Build.props','tests/AegisSync.Service.Tests/Another.cs',
        'tests/AegisSync.Architecture.Tests/Policy.cs','src/New/Other.cs','.agents/standards/automated-review.md') {
    if (Get-StageSelection ($inputs + $path) $planText $inventory) { throw "Narrowed an uncertain change to $path." }
}
foreach ($bad in '14','4','duplicate','typo','unmatched','empty','multi') {
    $modified = $planText.Clone()
    switch ($bad) {
        '14' { $modified[0] = '### Stage 14 — Close' }
        '4' { $modified[1] = '**Accepted**' }
        'duplicate' { $modified += $planText }
        'typo' { $modified[2] += ' MissingTests' }
        'unmatched' { $modified[2] = 'Service regressions: QueueTests' }
        'empty' { $modified[2] = '' }
        'multi' { $modified += 'Service regressions: QueueTests' }
    }
    if (Get-StageSelection $inputs $modified $inventory) { throw "Unsafe stage selection for $bad." }
}
if ((Get-StageSelection @() $planText $inventory) -or
    (Get-StageSelection $inputs $planText ($inventory + 'aegissync.service.tests|Other.Suite'))) {
    throw 'Only known local proposals with conventional Service names can narrow coverage.'
}

$localCases = @($suites.Keys | ForEach-Object { Get-CaseIdentity $_ "$_.Passing" })
Test-DiscoveryEncoding
$oldSolution = '<Solution><Folder Name="/Guides/"><File Path="output/pdf/old.pdf"/></Folder><Project Path="App.csproj"/></Solution>'
$newSolution = $oldSolution.Replace('old.pdf','new.pdf')
$guides = Test-GuideItemsOnly $oldSolution $newSolution
if (!$guides) { throw 'Updating guide entries should keep the check focused.' }
foreach ($other in $newSolution.Replace('App.csproj','Other.csproj'), $newSolution.Replace('new.pdf','new.targets'),
        $newSolution.Replace('<File ', '<File Extra="true" '), '<broken>') {
    if (Test-GuideItemsOnly $oldSolution $other) { throw 'A solution change was mistaken for a guide update.' }
}
$docs = @('README.md', 'docs/Manual.md', 'docs/guides/setup.md', 'docs/screenshots/1.0-rc1/about.png',
    'output/pdf/old.pdf', 'output/pdf/new.pdf', '.agents/context/decisions.md', '.agents/context/architecture.md',
    '.agents/context/HANDOFF.md', '.agents/context/progress.md', $planFile, $planFile.Replace('/active/', '/completed/'))
foreach ($page in $docs) {
    if (Test-ReviewRequired @($page)) { throw "$page needs documentation checks only." }
}
if ((Test-ReviewRequired $docs) -or (Test-ReviewRequired ($docs + 'AegisSync.slnx') $guides)) {
    throw 'Documentation and its solution entries should stop after consistency checks.'
}
$cliWithDocs = $docs + 'src/AegisSync.Cli/Commands/Submit.cs'
if (!(Test-ReviewRequired $cliWithDocs)) { throw 'Documentation suppressed code verification.' }
Assert-Discovery @('AegisSync.Architecture.Tests','AegisSync.Cli.Tests') (Get-AffectedSuites $cliWithDocs)
$package = $docs + @('installer/build-installer.ps1','installer/AegisSync.iss','installer/guides.json','installer/Configure-Service.ps1',
    'installer/roles/Firebird.json','installer/roles/Aegis.json','installer/roles/Orchestrator.json','AegisSync.slnx')
if (!(Test-ReviewRequired $package)) { throw 'Installer edits still require review.' }
$packScope = Get-LocalSelection $package @() $localCases -GuideItemsOnly $guides
Assert-Discovery @('AegisSync.Architecture.Tests','AegisSync.Cli.Tests','AegisSync.Presentation.Wpf.Tests') $packScope.Selection.Suites
if (!(Get-LocalSelection $package @() $localCases).Selection.Full) { throw 'An unclassified solution edit requires all suites.' }
foreach ($extraPath in 'installer/new.ps1','src/AegisSync.Domain/Job.cs','tools/architecture/Verification.ps1','docs/AGENTS.md') {
    $mixed = Get-LocalSelection ($package + $extraPath) @() $localCases -GuideItemsOnly $true
    if (!$mixed.Selection.Full) { throw "Packaging changes narrowed $extraPath." }
}
$localScope = Get-LocalSelection @('src/AegisSync.Presentation/ViewModels/Jobs.cs', 'README.md') @() $localCases
Assert-Discovery @('AegisSync.Architecture.Tests','AegisSync.Presentation.Tests','AegisSync.Presentation.Wpf.Tests') $localScope.Selection.Suites
Assert-Discovery @($localCases | Where-Object { $_ -match '^aegissync\.(architecture|presentation(\.wpf)?)\.tests\|' }) $localScope.Cases
$infraScope = Get-LocalSelection @('src/AegisSync.Infrastructure/Control/Client.cs') @() $localCases
Assert-Discovery @('AegisSync.Architecture.Tests','AegisSync.Cli.Tests','AegisSync.Infrastructure.Tests','AegisSync.Presentation.Wpf.Tests','AegisSync.Service.Tests') $infraScope.Selection.Suites
$testScope = Get-LocalSelection @('tests/AegisSync.Service.Tests/Case.cs') @() $localCases
Assert-Discovery @('AegisSync.Architecture.Tests','AegisSync.Service.Tests') $testScope.Selection.Suites
foreach ($path in @('src/AegisSync.Application/Services/Retry.cs', 'src/AegisSync.Domain/Job.cs',
        $script:SharedServiceFixture, 'Directory.Build.props','Directory.Packages.props','tests/Shared.cs',
        'src/AegisSync.Cli/AegisSync.Cli.csproj','tools/architecture/Review.ps1','tests/AegisSync.Architecture.Tests/Rules.cs')) {
    $full = Get-LocalSelection @($path, 'src/AegisSync.Cli/Commands/Submit.cs') @() $localCases
    if (!$full.Selection.Full) { throw "Narrowed verification for $path." }
    Assert-Discovery $localCases $full.Cases
}
foreach ($full in @(
        (Get-LocalSelection @('src/AegisSync.Cli/Commands/Submit.cs') @() $localCases -FullSuite $true),
        (Get-LocalSelection @() @() $localCases),
        (Get-LocalSelection @($planFile.Replace('/active/', '/completed/'), 'src/AegisSync.Cli/Commands/Submit.cs') @() $localCases -FullSuite $true))) {
    if (!$full.Selection.Full) { throw 'CI or explicitly full verification was narrowed.' }
    Assert-Discovery $localCases $full.Cases
}

$baseProps = @'
<Project><PropertyGroup>
  <Version>0.98.0-beta</Version><AssemblyVersion>0.98.0.0</AssemblyVersion>
  <FileVersion>0.98.0.0</FileVersion><InformationalVersion>0.98 beta</InformationalVersion>
  <Nullable>enable</Nullable>
</PropertyGroup></Project>
'@
$candidateProps = $baseProps.Replace('0.98.0-beta','1.0.0-rc.1').Replace('0.98.0.0','1.0.0.0').Replace('0.98 beta','1.0 RC1')
if (!(Test-VersionOnlyProps $baseProps $candidateProps)) { throw 'Version-only properties were not recognized.' }
if (!(Test-VersionOnlyProps $baseProps ($candidateProps + "`r`n"))) { throw 'Expected to ignore a trailing newline from disk.' }
foreach ($invalid in @(
        $candidateProps.Replace('<Nullable>enable</Nullable>', '<Nullable>disable</Nullable>'),
        $candidateProps.Replace('<Version>', '<Version Condition="true">'),
        $candidateProps.Replace('<Version>', '<Version>1.0.0</Version><Version>'),
        $candidateProps.Replace('<Version>', '<Version><!-- comment -->'),
        $candidateProps.Replace('<Version>1.0.0-rc.1</Version>', ''),
        $candidateProps.Replace('<Project>', '<Project><Import Project="other.props"/>'),
        $candidateProps.Replace('<Project>', '<Project bogus="true">'), '<broken>')) {
    if (Test-VersionOnlyProps $baseProps $invalid) { throw 'Accepted a non-version build setting as a version-only update.' }
}
$versionScope = Get-LocalSelection @('Directory.Build.props','README.md') @() $localCases -VersionOnly $true
if (!$versionScope.Selection.CheckVersion -or $versionScope.Selection.Full) { throw 'Version bump needs compiled metadata checks and focused suites.' }
Assert-Discovery @('AegisSync.Architecture.Tests','AegisSync.Cli.Tests','AegisSync.Presentation.Wpf.Tests') $versionScope.Selection.Suites
$mixedVersion = Get-LocalSelection @('Directory.Build.props','src/AegisSync.Domain/Job.cs') @() $localCases -VersionOnly $true
if (!$mixedVersion.Selection.Full -or !$mixedVersion.Selection.CheckVersion) { throw 'Version edits cannot narrow core changes.' }

$fixture = @'
<TestRun>
  <ResultSummary><Counters total="2" passed="1" failed="0" /></ResultSummary>
  <Results>
    <UnitTestResult testName="good" outcome="Passed" />
    <UnitTestResult testName="other" outcome="NotExecuted"><Output><ErrorInfo>
      <Message>Set AEGISSYNC_RUN_UI_TESTS=1 to run WPF UI automation tests.</Message>
    </ErrorInfo></Output></UnitTestResult>
  </Results>
</TestRun>
'@
Assert-TestOutcomes 'AegisSync.Presentation.Wpf.Tests' $fixture
Assert-Blocked { Assert-TestOutcomes 'AegisSync.Service.Tests' $fixture }
Assert-Blocked { Assert-TestOutcomes 'AegisSync.Presentation.Wpf.Tests' ($fixture.Replace('Set AEGISSYNC','Other')) }

$schema = Join-Path $PSScriptRoot 'review.schema.json'
$path = [IO.Path]::GetTempFileName()
try {
    $ok = @{ scope='expected'; verdict='pass'; ownership='evidence'; singleResponsibility='evidence'
        openClosed='evidence'; substitution='evidence'; segregation='evidence'; dependencyDirection='evidence'
        safetyAndTests='evidence'; signals='evidence'; blockers=@(); advice=@() }
    $ok | ConvertTo-Json | Set-Content -LiteralPath $path
    Assert-ReviewResult $path 'expected' $schema
    $output = [IO.Directory]::CreateTempSubdirectory('AegisOutput-')
    try {
        $guidesRoot = (New-Item -ItemType Directory -Path "$($output.FullName)/guides").FullName
        Copy-Item -LiteralPath "$PSScriptRoot/../../installer" -Destination $guidesRoot -Recurse
        New-TestGuideSet $guidesRoot
        Set-Content -LiteralPath "$guidesRoot/README.md" -Value '[Guide](missing.pdf)'
        Assert-Blocked { Assert-GuideFiles $guidesRoot }
        Set-Content -LiteralPath "$guidesRoot/README.md" -Value '# Overview','[Guide](README.md#overview)'
        $context = New-Item -ItemType Directory -Path "$guidesRoot/.agents/context" -Force
        $record = Join-Path $context.FullName 'decisions.md'
        Set-Content -LiteralPath $record -Value '[Guide](../../missing.md)'
        Assert-Blocked { Assert-GuideFiles $guidesRoot }
        Set-Content -LiteralPath $record -Value '[Guide](../../README.md#missing)'
        Assert-Blocked { Assert-GuideFiles $guidesRoot }
        Set-Content -LiteralPath $record -Value '## ADR-001 - Decision','[Guide](../../README.md#overview)'
        Add-Content -LiteralPath "$guidesRoot/README.md" -Value '[Decision](.agents/context/decisions.md#adr-001---decision)'
        Assert-GuideFiles $guidesRoot
        Set-Content -LiteralPath "$guidesRoot/installer/guides.json" -Value '{"edition":"missing","guides":["Manual"]}'
        Assert-Blocked { Assert-GuideFiles $guidesRoot }
        New-TestGuideSet $guidesRoot
        Set-Content -LiteralPath "$guidesRoot/output/pdf/AegisSync-test-Manual.pdf" -Value 'damaged'
        Assert-Blocked { Assert-GuideFiles $guidesRoot }
        New-TestGuideSet $guidesRoot
        Add-Content -LiteralPath "$guidesRoot/installer/AegisSync.iss" -Value 'Filename: "{app}\docs\{#GuidePrefix}Unknown.pdf"'
        Assert-Blocked { Assert-GuideFiles $guidesRoot }
        New-TestGuideSet $guidesRoot
        Set-Content -LiteralPath "$guidesRoot/AegisSync.slnx" -Value $oldSolution
        Assert-Blocked { Assert-GuideFiles $guidesRoot }
        Add-Content -LiteralPath "$guidesRoot/installer/AegisSync.iss" -Value 'Source: "{#RepoDir}\README.md"'
        Assert-InstallerInputs $guidesRoot
        Add-Content -LiteralPath "$guidesRoot/installer/AegisSync.iss" -Value 'Source: "{#RepoDir}\missing.md"'
        Assert-Blocked { Assert-InstallerInputs $guidesRoot }
        New-TestGuideSet $guidesRoot
        Set-Content -LiteralPath "$guidesRoot/installer/roles/Firebird.json" -Value '{"Role":"endpoint","EndpointId":"firebird","PairingKey":"example"}'
        Assert-Blocked { Assert-InstallerInputs $guidesRoot }
        Test-HostRetry "$($output.FullName)/host" $schema $ok $inputs $planText $inventory
        Test-ReviewerProcess $output.FullName
        # Even a multi-megabyte correction must stay on disk and outside the CLI message.
        $prompt = Get-ReviewPrompt
        if ($prompt.Length -gt 8192 -or $prompt -notmatch 'git -C' -or $prompt -notmatch 'work/' -or
            $prompt -match 'BEGIN EVIDENCE|FINAL FILE|Do not call tools') {
            throw 'Expected bounded instructions for direct review of the repository and Git diff.'
        }
        Test-ExclusiveReview "$($output.FullName)/parallel" $schema $ok
        $session = New-Item -ItemType Directory -Path "$($output.FullName)/private"
        $publicResult = Join-Path $output.FullName 'review.json'
        Copy-Item -LiteralPath $path -Destination $publicResult
        Assert-Blocked { Invoke-CheckedVerdict $session.FullName 'expected' $schema $output.FullName { } }
        Remove-Item -LiteralPath $publicResult
        Invoke-CheckedVerdict $session.FullName 'expected' $schema $output.FullName {
            param($destination)
            Copy-Item -LiteralPath $path -Destination $destination
        }
        Assert-ReviewResult $publicResult 'expected' $schema
        Assert-Blocked { Invoke-CheckedVerdict $session.FullName 'expected' $schema $output.FullName { } }
        $prior = New-Item -ItemType Directory -Path "$($output.FullName)/first"
        $current = New-Item -ItemType Directory -Path "$($output.FullName)/next"
        $paths = @('src/File.cs')
        if (Get-ReviewFocus $current.FullName 'parent-new' $paths $schema) { throw 'First review must be full.' }
        @{ Parent='parent'; Tree='old'; Scope='parent-old'; Files=$paths } |
            ConvertTo-Json | Set-Content -LiteralPath "$($prior.FullName)/proposal.json"
        $previous = $ok.Clone()
        $previous.scope = 'parent-old'
        $previous.verdict = 'block'
        $previous.blockers = @('Missing contract')
        $previous | ConvertTo-Json | Set-Content -LiteralPath "$($prior.FullName)/rejected-review.json"
        Set-Content -LiteralPath "$($prior.FullName)/proposal.diff" -Value 'Old behavior'
        Set-Content -LiteralPath "$($current.FullName)/proposal.diff" -Value 'Corrected behavior'
        $focus = Get-ReviewFocus $current.FullName 'parent-new' $paths $schema
        if (!$focus.Contains('Missing contract') -or !$focus.Contains('corrections.diff') -or
            ![IO.File]::ReadAllText("$($current.FullName)/corrections.diff").Contains('Corrected behavior')) {
            throw 'Re-review must include the prior blockers and actual corrections.'
        }
        Assert-Blocked { Get-ReviewFocus $current.FullName 'parent-old' $paths $schema }
        if ((Get-ReviewFocus $current.FullName 'parent-new' ($paths + 'src/New.cs') $schema) -notlike 'Focused independent*') {
            throw 'A file added to resolve a blocker must be covered by the correction review.'
        }
        if ((Get-ReviewFocus $current.FullName 'different-new' $paths $schema) -or
            (Get-ReviewFocus $current.FullName 'parent-new' @('other.cs') $schema)) {
            throw 'A different proposal must review the new fix from the start.'
        }
        # A later review of B must never allow unchanged A to be resubmitted.
        $between = New-Item -ItemType Directory -Path "$($output.FullName)/between"
        $prior.CreationTimeUtc = $between.CreationTimeUtc.AddMinutes(-1)
        $previous.scope = 'parent-between'
        $previous | ConvertTo-Json | Set-Content -LiteralPath "$($between.FullName)/rejected-review.json"
        Set-Content -LiteralPath "$($between.FullName)/proposal.diff" -Value 'Intervening change'
        foreach ($file in 'src/File.cs','other.cs') {
            @{ Parent='parent'; Tree='between'; Scope='parent-between'; Files=@($file) } |
                ConvertTo-Json | Set-Content -LiteralPath "$($between.FullName)/proposal.json"
            try {
                $null = Get-ReviewFocus $current.FullName 'parent-old' $paths $schema
                throw 'An intervening review cleared an earlier rejection.'
            } catch {
                if ($_.Exception.Message -notlike 'Unchanged rejected proposal.*') { throw }
            }
        }
        $accepted = New-Item -ItemType Directory -Path "$($output.FullName)/accepted"
        $accepted.CreationTimeUtc = $between.CreationTimeUtc.AddMinutes(1)
        $approved = $ok.Clone()
        $approved.scope = 'parent-new'
        @{ Parent='parent'; Tree='new'; Scope='parent-new'; Files=$paths } |
            ConvertTo-Json | Set-Content -LiteralPath "$($accepted.FullName)/proposal.json"
        $approved | ConvertTo-Json | Set-Content -LiteralPath "$($accepted.FullName)/review.json"
        Set-Content -LiteralPath "$($accepted.FullName)/accepted.txt" -Value 'parent-new'
        Set-Content -LiteralPath "$($accepted.FullName)/inputs.sha256","$($current.FullName)/inputs.sha256" -Value 'same'
        if ((Get-ReviewFocus $current.FullName 'parent-new' $paths $schema) -notlike 'Independent confirmation*') {
            throw 'The same accepted export should receive fresh independent confirmation.'
        }
        Assert-Blocked { Get-ReviewFocus $current.FullName 'parent-old' $paths $schema }
        Set-Content -LiteralPath "$($current.FullName)/inputs.sha256" -Value 'different'
        if (Get-ReviewFocus $current.FullName 'parent-new' $paths $schema) { throw 'Changed bytes require full review.' }
        Set-Content -LiteralPath "$($current.FullName)/inputs.sha256" -Value 'same'
        Set-Content -LiteralPath "$($accepted.FullName)/review.json" -Value '{}'
        if (Get-ReviewFocus $current.FullName 'parent-new' $paths $schema) { throw 'Invalid evidence requires full review.' }
    } finally {
        $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
        if ($output.Parent.FullName.TrimEnd('\','/') -eq $tempRoot -and $output.Name.StartsWith('AegisOutput-')) {
            [IO.Directory]::Delete($output.FullName, $true)
        }
    }
    Assert-Blocked { Assert-ReviewResult $path 'different' $schema }
    foreach ($invalid in @(@{verdict='block'}, @{blockers=@('broken')}, @{signals=' '}, @{scope=$null})) {
        $copy = $ok.Clone()
        foreach ($key in $invalid.Keys) { $copy[$key] = $invalid[$key] }
        $copy | ConvertTo-Json | Set-Content -LiteralPath $path
        Assert-Blocked { Assert-ReviewResult $path 'expected' $schema }
    }
    foreach ($text in '{}', 'broken') {
        $text | Set-Content -LiteralPath $path
        Assert-Blocked { Assert-ReviewResult $path 'expected' $schema }
    }
    Assert-Blocked { Assert-ReviewResult "$path.missing" 'expected' $schema }
    foreach ($file in 'src/A.cs','src/A.xaml','tools/test.ps1','AGENTS.md','.agents/skills/code-review/SKILL.md',
        '.github/workflows/architecture.yml','tests/sample.cs','.githooks/pre-commit','Directory.Build.props',
        '.agents/implementation-plans/template.md','.agents/standards/automated-review.md','tools/architecture/Snapshot.ps1',
        'docs/AGENTS.md','docs/guides/SKILL.md','.agents/implementation-plans/completed/AGENTS.md','AegisSync.slnx') {
        if (!(Test-ReviewRequired @('docs/note.md',$file))) { throw "Missing gate for $file" }
        if (!(Test-ReviewRequired @($file))) { throw "Missing standalone gate for $file" }
    }
    if (Test-ReviewRequired @('docs/note.md')) { throw 'Ordinary narrative document incorrectly classified.' }
    & "$PSScriptRoot/Test-Hook.ps1"
    Write-Host 'Review failure, scope, suite inventory and hook checks passed.'
} finally { Remove-Item -LiteralPath $path }
