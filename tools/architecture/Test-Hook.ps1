# Verify both entry points with a disposable repository and its own index and parent.
$fixture = [IO.Directory]::CreateTempSubdirectory('AegisHook-')
$previousOptIn = $env:AEGISSYNC_VERIFY_COMMIT
try {
    $repository = $fixture.FullName
    foreach ($key in Invoke-GateGit rev-parse --local-env-vars) {
        if (Test-Path "Env:$key") { Remove-Item -LiteralPath "Env:$key" }
    }
    Invoke-GateGit init --quiet $repository
    Invoke-GateGit -C $repository config --local core.hooksPath .githooks
    $hooks = New-Item -ItemType Directory -Path "$repository/.githooks"
    $tools = New-Item -ItemType Directory -Path "$repository/tools/architecture"
    Copy-Item -LiteralPath "$PSScriptRoot/../../.githooks/pre-commit" -Destination $hooks.FullName
    Copy-Item -LiteralPath "$PSScriptRoot/Invoke-Gate.ps1" -Destination $tools.FullName
    $helper = Join-Path $tools.FullName 'Review.ps1'
    Set-Content -LiteralPath $helper -Value '# Staged implementation'
    Set-Content -LiteralPath "$repository/tools/architecture/Snapshot.ps1","$repository/tools/architecture/Verification.ps1" -Value '# Fixture'
    Invoke-GateGit -C $repository add --chmod=+x -- .githooks/pre-commit
    Invoke-GateGit -C $repository add -- tools/architecture
    # The fixture has no working gate. A normal Git commit must succeed without invoking it.
    Remove-Item Env:AEGISSYNC_VERIFY_COMMIT -ErrorAction SilentlyContinue
    Invoke-GateGit -C $repository -c user.name=Fixture -c user.email=fixture@example.invalid -c commit.gpgSign=false commit -qm 'Checkpoint'
    if (Test-Path "$repository/artifacts/architecture") { throw 'A normal commit ran verification.' }
    $env:AEGISSYNC_VERIFY_COMMIT = '1'
    foreach ($flag in 'normal','assume-unchanged','skip-worktree') {
        Set-Content -LiteralPath $helper -Value '# Staged implementation'
        if ($flag -ne 'normal') { Invoke-GateGit -C $repository update-index "--$flag" -- tools/architecture/Review.ps1 }
        Set-Content -LiteralPath $helper -Value 'throw "Imported the unstaged helper"'
        $output = & git -C $repository hook run pre-commit 2>&1
        if ($LASTEXITCODE -eq 0 -or !($output -match 'Staged gate scripts differ')) {
            throw "Expected Git to block a partially staged gate with $flag before importing it. $output"
        }
        if ($flag -ne 'normal') { Invoke-GateGit -C $repository update-index "--no-$flag" -- tools/architecture/Review.ps1 }
    }

    Push-Location -LiteralPath $repository
    try {
        # A tree object is enough to compare the two revisions. No commit or author identity is needed.
        $null = New-Item -ItemType Directory -Path 'src','tests','build','review'
        Set-Content -LiteralPath 'src/Ændring.cs' -Value 'class Ændring { int previous; }'
        $source = Get-Item -LiteralPath 'src/Ændring.cs'
        $source.LastWriteTimeUtc = [datetime]::UtcNow.AddDays(-1)
        $source.Refresh()
        Set-Content -LiteralPath 'tests/Consumer.cs' -Value 'class Consumer { Ændring dependency; }'
        Invoke-GateGit add -- src tests
        $base = Invoke-GateGit write-tree
        Set-Content -LiteralPath $helper -Value '# Staged implementation'
        $pinned = @{'tools/architecture/Review.ps1' = @{
            Entry = Invoke-GateGit ls-files --stage -- tools/architecture/Review.ps1
            Text = [IO.File]::ReadAllText($helper).Replace("`r`n","`n")
        }}
        $stable = New-Item -ItemType Directory -Path '.git/stable'
        $null = Get-GateSnapshot $stable.FullName -Parent $base -Staged -Export -Bootstrap $pinned
        Set-Content -LiteralPath $helper -Value '# Concurrently staged change'
        $workingRace = New-Item -ItemType Directory -Path '.git/working-race'
        try {
            $null = Get-GateSnapshot $workingRace.FullName -Parent $base -Export -Bootstrap $pinned
            throw 'The working snapshot accepted a changed helper.'
        } catch {
            if ($_.Exception.Message -notlike 'Gate input changed between validation and snapshot*') { throw }
        }
        Invoke-GateGit add -- tools/architecture/Review.ps1
        $race = New-Item -ItemType Directory -Path '.git/race'
        try {
            $null = Get-GateSnapshot $race.FullName -Parent $base -Staged -Export -Bootstrap $pinned
            throw 'A different helper entered the private index.'
        } catch {
            if ($_.Exception.Message -notlike 'Gate input changed between validation and snapshot*') { throw }
        }
        Set-Content -LiteralPath $helper -Value '# Staged implementation'
        Invoke-GateGit add -- tools/architecture/Review.ps1
        $before = (Get-FileHash -LiteralPath '.git/index').Hash
        Set-Content -LiteralPath 'src/Ændring.cs' -Value 'class Ændring { int modified; }'
        [IO.File]::SetLastWriteTimeUtc($source.FullName, $source.LastWriteTimeUtc)
        $sameSize = New-Item -ItemType Directory -Path '.git/same-size'
        $actual = Get-GateSnapshot $sameSize.FullName -Parent $base -Export
        if ($source.Length -ne (Get-Item -LiteralPath $source.FullName).Length -or
            $actual.Files -cnotcontains 'src/Ændring.cs' -or
            !(Get-Content -LiteralPath "$($sameSize.FullName)/work/src/Ændring.cs" -Raw).Contains('modified') -or
            (Get-FileHash -LiteralPath '.git/index').Hash -ne $before) {
            throw 'The private working index must rehash same-size edits with a restored timestamp.'
        }
        Set-Content -LiteralPath 'src/Ændring.cs' -Value 'class Ændring { int previous; }'
        $null = New-Item -ItemType Directory -Path 'docs'
        Set-Content -LiteralPath 'docs/note.md' -Value 'Ordinary narrative document'
        Invoke-GateGit add -- docs
        foreach ($flag in 'assume-unchanged','skip-worktree') {
            Invoke-GateGit update-index "--$flag" -- src/Ændring.cs
            Set-Content -LiteralPath 'src/Ændring.cs' -Value "class Ændring { int hiddenChange; }"
            $expected = (Get-FileHash -LiteralPath '.git/index').Hash
            $trial = New-Item -ItemType Directory -Path ".git/$flag"
            try {
                $null = Get-GateSnapshot $trial.FullName -Parent $base -Export
                throw 'Expected a hidden source change to block working-tree acceptance.'
            } catch {
                if ($_.Exception.Message -notlike 'Cannot verify the complete working tree*') { throw }
            }
            $subset = New-Item -ItemType Directory -Path ".git/$flag-staged"
            $staged = Get-GateSnapshot $subset.FullName -Parent $base -Staged -Export
            if ($staged.Files.Count -ne 1 -or $staged.Files[0] -ne 'docs/note.md' -or
                !(Get-Content -LiteralPath "$($subset.FullName)/work/src/Ændring.cs" -Raw).Contains('previous') -or
                (Get-FileHash -LiteralPath '.git/index').Hash -ne $expected) {
                throw 'The staged proposal must ignore the unstaged edit and preserve the original index.'
            }
            Invoke-GateGit update-index "--no-$flag" -- src/Ændring.cs
        }
        $working = New-Item -ItemType Directory -Path '.git/working'
        $visible = Get-GateSnapshot $working.FullName -Parent $base -Export
        if ($visible.Files -cnotcontains 'src/Ændring.cs' -or
            !(Get-Content -LiteralPath "$($working.FullName)/work/src/Ændring.cs" -Raw).Contains('hiddenChange')) {
            throw 'The working proposal must include the visible unstaged edit.'
        }
        Invoke-GateGit update-index --skip-worktree -- tests/Consumer.cs
        $base = Invoke-GateGit write-tree
        Set-Content -LiteralPath 'AGENTS.md' -Value 'PROPOSAL_INSTRUCTION_FIXTURE'
        Invoke-GateGit add -- AGENTS.md
        Set-Content -LiteralPath 'src/Ændring.cs' -Value 'class Ændring { int stagedValue; }'
        Invoke-GateGit add -- src
        Set-Content -LiteralPath 'src/Ændring.cs' -Value 'class Ændring { int unstagedValue; }'

        # A change in the checkout transformation alone must invalidate review of the same Git tree.
        Set-Content -LiteralPath '.git/info/attributes' -Value '*.cs text eol=lf'
        Export-GateIndex $base "$repository/build"
        $fingerprint = Get-ExportFingerprint "$repository/build/work"
        Set-Content -LiteralPath '.git/info/attributes' -Value '*.cs text eol=crlf'
        $different = New-Item -ItemType Directory -Path '.git/different'
        Export-GateIndex $base $different.FullName
        Assert-Blocked { Assert-SameExport $fingerprint "$($different.FullName)/work" }
        Set-Content -LiteralPath '.git/info/attributes' -Value '*.cs text eol=lf'
        Set-Content -LiteralPath 'build/work/src/Ændring.cs' -Value 'class Ændring { int buildMutation; }'
        $proposal = Get-GateSnapshot "$repository/review" -Staged -Parent $base -Export
        Assert-SameExport $fingerprint "$repository/review/work"
        Set-Content -LiteralPath '.git/info/attributes' -Value '*.cs text eol=crlf'
        $final = New-Item -ItemType Directory -Path '.git/final'
        $last = Get-GateSnapshot $final.FullName -Staged -Parent $base -Export
        if ($last.Tree -ne (Invoke-GateGit write-tree)) { throw 'Unexpected change to the test index.' }
        Assert-Blocked { Assert-SameExport $fingerprint "$($final.FullName)/work" }
        $paths = @(Get-ProposedPaths $base "$repository/review")
        if ($paths.Count -ne 2 -or $paths -cnotcontains 'src/Ændring.cs') { throw 'Git path did not round-trip.' }
        $session = New-ReviewSession "$repository/review/work"
        if ($session -ne "$repository/review/reviewer".Replace('/', [IO.Path]::DirectorySeparatorChar) -or
            (Get-ChildItem -LiteralPath $session -Force) -or
            ![IO.File]::ReadAllText("$repository/review/change.diff").Contains('PROPOSAL_INSTRUCTION_FIXTURE')) {
            throw 'The proposed agent instructions must appear only in the evidence.'
        }
        # A Git hook exports the caller's repository variables. They must not redirect review commands.
        $env:GIT_DIR = "$repository/.git"
        $env:GIT_INDEX_FILE = "$repository/.git/index"
        try {
            $objects = Invoke-GateGit rev-parse --path-format=absolute --git-path objects
            Invoke-OutsideGateCheckout {
                New-ReviewRepository "$repository/review" $objects $proposal
                Push-Location -LiteralPath $session
                try {
                    $ids = @(Invoke-GateGit -C ../repository.git rev-parse refs/review/parent refs/review/proposal)
                    $diff = Invoke-GateGit -C ../repository.git diff --no-ext-diff --no-textconv refs/review/parent refs/review/proposal -- |
                        Out-String
                    $sourceText = [IO.File]::ReadAllText("$session/../work/src/Ændring.cs")
                    $reference = [IO.File]::ReadAllText("$session/../work/tests/Consumer.cs")
                    if (($ids -join '-') -cne $proposal.Scope -or !$diff.Contains('stagedValue') -or
                        !$diff.Contains('PROPOSAL_INSTRUCTION_FIXTURE') -or !$sourceText.Contains('stagedValue') -or
                        !$reference.Contains('Ændring dependency') -or "$diff$sourceText" -match 'buildMutation|unstagedValue') {
                        throw 'Direct review must see the exact staged Unicode source, diff and unchanged callers.'
                    }
                } finally { Pop-Location }
            }
            if ($env:GIT_INDEX_FILE -ne "$repository/.git/index") { throw 'Hook index was not restored.' }
        } finally { Remove-Item Env:GIT_INDEX_FILE,Env:GIT_DIR -ErrorAction SilentlyContinue }

        # Git's ident attribute expands a marker only at checkout, leaving the new-file patch unchanged.
        Set-Content -LiteralPath '.git/info/attributes' -Value 'src/New.cs ident'
        Set-Content -LiteralPath 'src/New.cs' -Value 'class New { string revision = "$Id$"; }'
        Invoke-GateGit add -- src/New.cs
        $transformed = New-Item -ItemType Directory -Path '.git/ident'
        $new = Get-GateSnapshot $transformed.FullName -Parent $base -Staged -Export
        $added = [IO.File]::ReadAllText("$($transformed.FullName)/work/src/New.cs")
        $patch = [IO.File]::ReadAllText("$($transformed.FullName)/change.diff")
        New-ReviewRepository $transformed.FullName $objects $new
        $blob = Invoke-GateGit -C "$($transformed.FullName)/repository.git" show refs/review/proposal:src/New.cs
        if (!$added.Contains('$Id: ') -or !$patch.Contains('$Id$') -or !$blob.Contains('$Id$')) {
            throw 'The reviewer did not receive the materialized version of a new source file.'
        }
        New-ReviewRepository $working.FullName $objects $visible
        $private = Invoke-GateGit -C "$($working.FullName)/repository.git" show refs/review/proposal:src/Ændring.cs
        if (!$private.Contains('hiddenChange')) { throw 'Working review lost private, uncommitted Git objects.' }

        # A nested targets file can cut a project off from the shared compiler rules without failing its own build.
        $null = New-Item -ItemType Directory -Path 'src/Shadow','analyzers'
        Copy-Item -LiteralPath "$PSScriptRoot/../../src/Directory.Build.targets" -Destination 'src'
        Set-Content -LiteralPath 'src/Shadow/Directory.Build.targets' -Value '<Project />'
        Set-Content -LiteralPath 'src/Shadow/Shadow.csproj' -Value '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>'
        & dotnet build src/Shadow/Shadow.csproj -nodeReuse:false "-p:AegisAnalysisDirectory=$repository/analyzers" -v:q
        if ($LASTEXITCODE -ne 0) { throw 'The shadowed fixture must build in isolation.' }
        Assert-Blocked { Assert-AnalysisReceipts $repository "$repository/analyzers" }

        # A harmless docs change exercises the whole bootstrap without invoking a nested reviewer.
        Invoke-GateGit update-index --no-skip-worktree -- tests/Consumer.cs
        Copy-Item -LiteralPath "$PSScriptRoot/Snapshot.ps1" -Destination $tools.FullName
        Copy-Item -LiteralPath "$PSScriptRoot/Verification.ps1" -Destination $tools.FullName
        Set-Content -LiteralPath $helper -Value '# Working helper'
        New-TestGuideSet $repository
        Invoke-GateGit add -- tools/architecture installer output/pdf
        $tree = Invoke-GateGit write-tree
        $initial = Invoke-GateGit -c user.name=Fixture -c user.email=fixture@example.invalid commit-tree $tree -m 'Fixture parent'
        Invoke-GateGit update-ref HEAD $initial
        Set-Content -LiteralPath 'docs/note.md' -Value 'Changed narrative'
        Invoke-GateGit add -- docs/note.md
        $positive = & git hook run pre-commit 2>&1
        if ($LASTEXITCODE -ne 0 -or !($positive -match 'No code or enforcement changes')) {
            throw "A complete staged bootstrap should pass. $positive"
        }
        # Change a helper at the first call after imports, before the real snapshot captures the working files.
        $fixtureScript = [IO.File]::ReadAllText("$PSScriptRoot/Snapshot.ps1")
        $marker = '$objects = Invoke-GateGit rev-parse'
        $inject = 'Set-Content -LiteralPath tools/architecture/Review.ps1 -Value "# Changed after import"'
        [IO.File]::WriteAllText("$($tools.FullName)/Snapshot.ps1", $fixtureScript.Replace($marker, "$inject`n    $marker"))
        $changed = & pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode Accept 2>&1
        if ($LASTEXITCODE -eq 0 -or !($changed -match 'Gate input changed between validation and snapshot') -or
            (Get-ChildItem artifacts/architecture/runs -Filter accepted.txt -Recurse)) {
            throw "Working-tree verification ran with a replaced helper. $changed"
        }
    } finally { Pop-Location }
} finally {
    [Environment]::SetEnvironmentVariable('AEGISSYNC_VERIFY_COMMIT', $previousOptIn)
    $root = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ($fixture.Parent.FullName.TrimEnd('\','/') -eq $root -and $fixture.Name.StartsWith('AegisHook-')) {
        Get-ChildItem -LiteralPath $fixture.FullName -Recurse -File -Force -Attributes ReadOnly |
            ForEach-Object { $_.IsReadOnly = $false }
        [IO.Directory]::Delete($fixture.FullName, $true)
    }
}
