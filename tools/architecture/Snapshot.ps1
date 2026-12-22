# No changes to the caller's index, staged files, working files or object store.
function Invoke-GateGit {
    & git @args
    if ($LASTEXITCODE -ne 0) { throw "Git could not $($args[0]) the proposed change." }
}

function Get-ProposedPaths {
    param([string] $Parent, [string] $Scratch)
    # Git's ordinary display format quotes Unicode and control characters. Read names without display escaping.
    $list = Join-Path $Scratch 'paths.bin'
    Invoke-GateGit diff --cached --name-only -z --no-renames "--output=$list" $Parent --
    [IO.File]::ReadAllText($list, [Text.UTF8Encoding]::new($false,$true)).Split([char]0,
        [StringSplitOptions]::RemoveEmptyEntries)
}

function Export-GateIndex {
    param([string] $Parent, [string] $Scratch)
    $path = (New-Item -ItemType Directory -Path (Join-Path $Scratch 'work')).FullName
    Invoke-GateGit checkout-index --all --ignore-skip-worktree-bits "--prefix=$($path.Replace('\','/'))/"
    $diff = Join-Path $Scratch 'change.diff'
    Invoke-GateGit -c core.quotepath=false diff --cached --no-color --no-ext-diff --no-textconv --no-renames --unified=20 "--output=$diff" $Parent --
}

function Invoke-OutsideGateCheckout {
    param([scriptblock] $Action)
    # Hooks inherit paths to the real checkout. Neither build children nor the reviewer may inherit them.
    $savedGit = @{}
    try {
        foreach ($key in Invoke-GateGit rev-parse --local-env-vars) {
            $value = [Environment]::GetEnvironmentVariable($key)
            if ($null -ne $value) {
                $savedGit[$key] = $value
                Remove-Item -LiteralPath "Env:$key"
            }
        }
        & $Action
    } finally {
        foreach ($key in $savedGit.Keys) { [Environment]::SetEnvironmentVariable($key, $savedGit[$key]) }
    }
}

# Keep Git metadata outside the materialized sources. Only this disposable repository has
# refs for the two reviewed objects. Reading objects by hash also covers new working files.
function New-ReviewRepository {
    param([string] $Directory, [string] $Objects, $Proposal)
    $repo = Join-Path $Directory 'repository.git'
    if (Test-Path -LiteralPath $repo) { throw 'Review repository already exists.' }
    $format = if ($Proposal.Tree.Length -eq 64) { 'sha256' } else { 'sha1' }
    Invoke-GateGit init --bare --quiet --template= "--object-format=$format" $repo
    $stores = @((Join-Path $Directory 'objects'), $Objects)
    # Git parses a carriage return as a literal part of the object path on Windows.
    [IO.File]::WriteAllText("$repo/objects/info/alternates", ($stores.Replace('\','/') -join "`n") + "`n")
    foreach ($ref in 'parent','proposal') {
        $id = if ($ref -eq 'parent') { $Proposal.Parent } else { $Proposal.Tree }
        Invoke-GateGit -C $repo -c core.hooksPath=hooks update-ref "refs/review/$ref" $id
    }
    $ids = @(Invoke-GateGit -C $repo rev-parse --verify 'refs/review/parent')
    $ids += Invoke-GateGit -C $repo rev-parse --verify 'refs/review/proposal^{tree}'
    if (($ids -join '-') -cne $Proposal.Scope) { throw 'Review repository has the wrong scope.' }
}

function Get-ExportFingerprint {
    param([string] $Tree)
    # Tree IDs identify Git blobs. Check the actual paths and bytes after any checkout transformation.
    $digest = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    try {
        $paths = [IO.Directory]::GetFiles($Tree, '*', [IO.SearchOption]::AllDirectories)
        [Array]::Sort($paths, [StringComparer]::Ordinal)
        foreach ($path in $paths) {
            $relative = [IO.Path]::GetRelativePath($Tree, $path).Replace('\','/')
            $digest.AppendData([Text.Encoding]::UTF8.GetBytes($relative + [char]0))
            $inputFile = [IO.File]::OpenRead($path)
            try { $digest.AppendData([Security.Cryptography.SHA256]::HashData($inputFile)) }
            finally { $inputFile.Dispose() }
        }
        return [Convert]::ToHexString($digest.GetHashAndReset())
    } finally { $digest.Dispose() }
}

function Assert-SameExport {
    param([string] $Expected, [string] $Tree)
    if ((Get-ExportFingerprint $Tree) -cne $Expected) {
        throw 'Checkout transformations changed the exported inputs between verification and review.'
    }
}

function Get-GateSnapshot {
    param([string] $Scratch, [switch] $Staged, [switch] $Export,
        [string] $Parent = (Invoke-GateGit rev-parse --verify HEAD), [hashtable] $Bootstrap = @{})
    $objects = Invoke-GateGit rev-parse --path-format=absolute --git-path objects
    $index = Invoke-GateGit rev-parse --path-format=absolute --git-path index
    $restore = @{}
    foreach ($name in 'GIT_INDEX_FILE','GIT_OBJECT_DIRECTORY','GIT_ALTERNATE_OBJECT_DIRECTORIES') {
        $restore[$name] = [Environment]::GetEnvironmentVariable($name)
    }
    try {
        $env:GIT_INDEX_FILE = Join-Path $Scratch 'proposal.index'
        $env:GIT_OBJECT_DIRECTORY = (New-Item -ItemType Directory -Path (Join-Path $Scratch 'objects')).FullName
        $env:GIT_ALTERNATE_OBJECT_DIRECTORIES = $objects
        if ($restore.GIT_ALTERNATE_OBJECT_DIRECTORIES) {
            $env:GIT_ALTERNATE_OBJECT_DIRECTORIES += [IO.Path]::PathSeparator + $restore.GIT_ALTERNATE_OBJECT_DIRECTORIES
        }
        Copy-Item -LiteralPath $index -Destination $env:GIT_INDEX_FILE
        if (!$Staged) {
            # A working proposal must include every tracked edit. Preserve the developer's index flags.
            $hidden = @(Invoke-GateGit ls-files -v | Where-Object { $_ -cmatch '^(S|[a-z]) ' })
            if ($hidden.Count -ne 0) {
                throw "Cannot verify the complete working tree with skip-worktree or assume-unchanged. Check $($hidden[0])."
            }
            # Reconstruct the private index without the caller's stat cache. Same-size edits with
            # restored timestamps must be hashed again, even when Git's ordinary status looks clean.
            $initial = Invoke-GateGit write-tree
            $env:GIT_INDEX_FILE = Join-Path $Scratch 'working.index'
            Invoke-GateGit -c core.sparseCheckout=false read-tree $initial
            Invoke-GateGit -c core.safecrlf=false -c core.sparseCheckout=false add --all -- .
        }
        $tree = Invoke-GateGit write-tree
        $files = @(Get-ProposedPaths $parent $Scratch)
        if ($Export) { Export-GateIndex $parent $Scratch }
        foreach ($file in $Bootstrap.Keys) {
            $entry = Invoke-GateGit ls-files --stage -- $file
            if (($Staged -and $Bootstrap[$file].Entry -cne $entry) -or
                ![string]::Equals($Bootstrap[$file].Text, [IO.File]::ReadAllText("$Scratch/work/$file").Replace("`r`n","`n"),
                    [StringComparison]::Ordinal)) {
                throw "Gate input changed between validation and snapshot. $file"
            }
        }
        return [pscustomobject]@{ Parent = $parent; Tree = $tree; Files = $files; Scope = "$parent-$tree" }
    } finally {
        foreach ($name in $restore.Keys) {
            if ($null -eq $restore[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
            else { [Environment]::SetEnvironmentVariable($name, $restore[$name]) }
        }
    }
}

function Test-DocumentationPath {
    param([string] $Path)
    # Keep executable guidance and build inputs out of the documentation shortcut.
    if ($Path -match '(^|/)(AGENTS|SKILL)\.md\z') { return $false }
    return $Path -cmatch '^README\.md\z' -or
        $Path -cmatch '^docs/(?:[^/]+/)*[^/]+\.md\z' -or
        $Path -cmatch '^\.agents/context/(architecture|decisions|progress|HANDOFF)\.md\z' -or
        $Path -cmatch '^\.agents/implementation-plans/(README|(active|completed|superseded)/[^/]+)\.md\z' -or
        $Path -cmatch '^\.agents/archive/phase-notes/[^/]+\.md\z' -or
        $Path -cmatch '^(?:output/pdf|docs)/[^/]+\.pdf\z' -or
        $Path -cmatch '^docs/screenshots/(?:[^/]+/)*[^/]+\.(?:png|jpe?g)\z'
}

function Test-ReviewRequired {
    param([string[]] $Paths, [bool] $GuideItemsOnly)
    foreach ($file in $Paths) {
        if ($GuideItemsOnly -and $file -ceq 'AegisSync.slnx') { continue }
        if (!(Test-DocumentationPath $file)) { return $true }
    }
    return $false
}
