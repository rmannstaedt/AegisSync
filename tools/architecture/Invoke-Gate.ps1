#requires -Version 7.4
[CmdletBinding()]
param([ValidateSet('Preflight','Accept','Commit','CI')] [string] $Mode = 'Accept', [switch] $FullSuite)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$FullSuite = $FullSuite -or $env:AEGISSYNC_GATE_FULL_SUITE -eq '1'
$root = (Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
Set-Location -LiteralPath $root
$bootstrap = @{}
$handles = [Collections.Generic.List[IO.FileStream]]::new()
try {
    if ($Mode -eq 'Commit') {
        $extra = & git ls-files --others -- .githooks/pre-commit tools/architecture
        if ($LASTEXITCODE -ne 0 -or $extra) { throw 'Untracked gate inputs. Stage the complete gate before committing.' }
    }
    if ($Mode -in 'Accept','Commit') {
        # Both verdict paths bind the running source to the first export. Only Commit requires staged blobs.
        foreach ($file in '.githooks/pre-commit','tools/architecture/Invoke-Gate.ps1','tools/architecture/Review.ps1',
                'tools/architecture/Snapshot.ps1','tools/architecture/Verification.ps1') {
            $path = Join-Path $root $file
            $handles.Add([IO.File]::OpenRead($path))
            $entry = $null
            if ($Mode -eq 'Commit') {
                $entry = & git ls-files --stage -- $file
                if ($LASTEXITCODE -ne 0 -or !$entry -or $entry -is [array]) { throw "Missing or unmerged gate input. $file" }
                if ($file -eq '.githooks/pre-commit' -and $entry -notmatch '^100755 ') { throw 'The staged pre-commit hook must be executable.' }
                $actualId = & git -c core.safecrlf=false hash-object "--path=$file" -- $file
                if ($LASTEXITCODE -ne 0 -or $actualId -cne $entry.Split(' ')[1]) { throw "Staged gate scripts differ. Check $file." }
            }
            $bootstrap[$file] = @{ Entry=$entry; Text=[IO.File]::ReadAllText($path).Replace("`r`n","`n") }
        }
        $running = $MyInvocation.MyCommand.ScriptBlock.Ast.Extent.Text.Replace("`r`n","`n")
        if (![string]::Equals($running, $bootstrap['tools/architecture/Invoke-Gate.ps1'].Text, [StringComparison]::Ordinal)) {
            throw 'The running gate entry point changed before validation.'
        }
    }
    . "$PSScriptRoot/Snapshot.ps1"
    . "$PSScriptRoot/Review.ps1"
    . "$PSScriptRoot/Verification.ps1"
} finally {
    foreach ($handle in $handles) { $handle.Dispose() }
}

$evidence = (New-Item -ItemType Directory -Path "artifacts/architecture/runs/$([guid]::NewGuid().ToString('N'))").FullName
Write-Host "Architecture evidence at $evidence"
if ($Mode -eq 'CI') {
    Assert-GuideFiles $root
    Assert-InstallerInputs $root
    Invoke-Verification $root $evidence
    Write-Host 'Deterministic checks passed. CI does not issue local independent review acceptance.'
    exit 0
}

$staged = $Mode -eq 'Commit'
$scratch = [IO.Directory]::CreateTempSubdirectory('AegisGate-')
try {
    $change = Get-GateSnapshot $scratch.FullName -Staged:$staged -Export:($Mode -ne 'Preflight') -Bootstrap $bootstrap
    $change | ConvertTo-Json | Set-Content -LiteralPath "$evidence/proposal.json"
    Write-Host "Parent $($change.Parent) / proposed tree $($change.Tree)"
    $change.Files | ForEach-Object { Write-Host "  $_" }
    if ($Mode -eq 'Preflight') {
        Get-Content -LiteralPath .agents/standards/automated-review.md | Select-Object -First 16
        exit 0
    }

    $closingPlan = $change.Files -cmatch '^\.agents/implementation-plans/completed/2026-12-18-whole-solution-remediation\.md$'
    $work = Join-Path $scratch.FullName 'work'
    if ($change.Files -cmatch '^(README\.md|docs/|output/pdf/|AegisSync\.slnx|installer/)') {
        Assert-GuideFiles $work
    }
    if ($change.Files -cmatch '^installer/') { Assert-InstallerInputs $work }
    if (!$FullSuite -and !$closingPlan -and !(Test-ReviewRequired $change.Files)) {
        Write-Host 'No code or enforcement changes in this proposal.'
        exit 0
    }
    $fingerprint = Get-ExportFingerprint $work
    $fingerprint | Set-Content -LiteralPath "$evidence/inputs.sha256"
    $parentProps = if ($change.Files -ccontains 'Directory.Build.props') {
        $propsAtParent = & git show "$($change.Parent):Directory.Build.props" 2>$null
        if ($LASTEXITCODE -eq 0) { $propsAtParent -join "`n" }
    }
    $guideItemsOnly = $false
    if ($change.Files -ccontains 'AegisSync.slnx' -and (Test-Path -LiteralPath "$work/AegisSync.slnx")) {
        $parentSolution = & git show "$($change.Parent):AegisSync.slnx" 2>$null
        if ($LASTEXITCODE -eq 0) {
            $guideItemsOnly = Test-GuideItemsOnly ($parentSolution -join "`n") ([IO.File]::ReadAllText("$work/AegisSync.slnx"))
        }
    }
    Invoke-OutsideGateCheckout {
        Invoke-Verification $work $evidence $change.Files $change.Scope -ParentProps $parentProps `
            -FullSuite:($FullSuite -or $closingPlan) -GuideItemsOnly $guideItemsOnly
    }

    # Never read sources or the response schema from a directory in which the build ran.
    $review = New-Item -ItemType Directory -Path "$($scratch.FullName)/review"
    $fresh = Get-GateSnapshot $review.FullName -Staged:$staged -Export
    if ($change.Scope -cne $fresh.Scope) { throw 'Proposal changed before independent review.' }
    $source = Join-Path $review.FullName 'work'
    Assert-SameExport $fingerprint $source
    $objects = Invoke-GateGit rev-parse --path-format=absolute --git-path objects
    Copy-Item -LiteralPath "$evidence/signals.json" -Destination $review.FullName
    Copy-Item -LiteralPath "$evidence/selection.json","$evidence/suites.json" -Destination $review.FullName
    Copy-Item -LiteralPath "$($review.FullName)/change.diff" -Destination "$evidence/proposal.diff"
    $selection = Get-Content -Raw -LiteralPath "$evidence/selection.json" | ConvertFrom-Json
    if ($selection.CheckVersion) {
        Copy-Item -LiteralPath "$evidence/version-check.json" -Destination $review.FullName
    }
    $hostCoverage = if ($selection.SharedHost -and $selection.Stage) { Get-HostEvidenceHash $evidence }
    $scopeKind = Get-TestReviewScope $change.Files $change.Parent $source
    Invoke-ExclusiveReview $evidence $change.Scope $change.Files "$source/tools/architecture/review.schema.json" {
        param($focus)
        if ($scopeKind -eq 'Tests') {
            $focus = "$focus`nReview only changes to tests and their impact on coverage. Check for weakened assertions, missing cases, altered fakes and hidden failures."
        }
        if ($closingPlan) {
            $focus = "$focus`nFinal whole-solution review. Examine all layers and the full remediation ledger, including unchanged areas, cross-stage interactions, safety, architecture and test coverage. Verify all 26 findings and both regressions against the implementation."
        }
        if ($scopeKind -ne 'Additions') {
            Invoke-OutsideGateCheckout {
                New-ReviewRepository $review.FullName $objects $fresh
                Invoke-IndependentReview $source $change.Scope $evidence $focus -HostCoverage $hostCoverage
            }
        }
        Assert-SameExport $fingerprint $source
        $check = New-Item -ItemType Directory -Path "$($scratch.FullName)/after"
        $after = Get-GateSnapshot $check.FullName -Staged:$staged -Export
        if ($change.Scope -cne $after.Scope) { throw 'Proposal changed during verification. Run the gate again.' }
        Assert-SameExport $fingerprint "$($check.FullName)/work"
    } -TestAdditions:($scopeKind -eq 'Additions')
} finally {
    # Only the disposable export and private Git index created by this invocation.
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ($scratch.Parent.FullName.TrimEnd('\','/') -eq $tempRoot -and $scratch.Name.StartsWith('AegisGate-')) {
        # Git marks loose objects read-only on Windows, even in a disposable object database.
        foreach ($database in 'objects','review/objects','after/objects') {
            $objectPath = Join-Path $scratch.FullName $database
            if (Test-Path -LiteralPath $objectPath) {
                Get-ChildItem -LiteralPath $objectPath -File -Recurse -Force -Attributes ReadOnly |
                    ForEach-Object { $_.IsReadOnly = $false }
            }
        }
        [IO.Directory]::Delete($scratch.FullName, $true)
    }
}
Write-Host "Required checks passed for the unchanged proposal ($scopeKind)."
