# AegisSync CLI Reference

This is the user-facing reference for `aegissync` and the console-runnable `AegisSync.Service` host
as they exist today (post-Phase 9 deep verification, with trusted endpoint pairing and
optional restricted-path policy).
Every command, every option, every exit code, every artifact it produces — with examples.

Implementation note: all staged orchestrator/endpoint paths require a shared pairing key.
`--allowlist` is optional restricted-path mode; it is not the primary trust boundary. The CLI still
accepts the older `master` namespace and service role as compatibility aliases; new examples use
`orchestrator`.

The CLI binary is `aegissync.exe` (Windows apphost) or `aegissync.dll` (run via `dotnet aegissync.dll`).
Both are built into `src\AegisSync.Cli\bin\Debug\net10.0\` and behave identically.

---

## Table of contents

1. [Conventions](#1-conventions)
2. [The workflow](#2-the-workflow)
3. [Command reference](#3-command-reference)
   - 3.1 [`scan`](#31-scan)
   - 3.2 [`inspect-file`](#32-inspect-file)
   - 3.3 [`compare`](#33-compare)
   - 3.4 [`plan`](#34-plan)
   - 3.5 [`profile new` / `show` / `validate`](#35-profile)
   - 3.6 [`preflight`](#36-preflight)
   - 3.7 [`verify`](#37-verify)
   - 3.8 [`execute`](#38-execute)
   - 3.9 [`report`](#39-report)
   - 3.10 [`orchestrator stage-file`](#310-orchestrator-stage-file)
   - 3.11 [`orchestrator read-result`](#311-orchestrator-read-result)
   - 3.12 [`endpoint process-once`](#312-endpoint-process-once)
   - 3.13 [`endpoint run`](#313-endpoint-run)
   - 3.14 [`submit`](#314-submit)
   - 3.15 [`status`](#315-status)
   - 3.16 [`pairing generate-key`](#316-pairing)
   - 3.17 [`abandoned list` / `abandoned show`](#317-abandoned)
4. [Service host](#4-service-host)
5. [Artifact locations](#5-artifact-locations)
6. [File formats](#6-file-formats)
7. [Recipes](#7-recipes)

---

## 1. Conventions

### Invocation

```powershell
aegissync <command> [args...] [options...]
aegissync <command> --help
aegissync --help            # lists all commands
```

`--help` is available at every level.

### Exit codes

All commands follow the same convention:

| Code | Meaning                                                                      |
|------|------------------------------------------------------------------------------|
| 0    | Success. Whatever the command intended to do, it did.                        |
| 1    | Usage error (bad arguments, missing required option, unrecognised mode).     |
| 2    | Action ran but produced failures / verification mismatches / actions failed. |
| 3    | Endpoint policy rejection.                                                  |
|------|------------------------------------------------------------------------------|

PowerShell exposes the exit code as `$LASTEXITCODE` after the command returns.

### Argument styles

- Long options only: `--out`, `--mode`, `--hash`. No short-form aliases.
- Switches with a value: `--out path\to\file.jsonl`. Equals is also accepted (`--out=path\to\file.jsonl`).
- Switches without a value: `--hash`, `--overwrite`. Presence = true.
- Multi-value: `--allowlist <root1> <root2> ...`. Order does not matter. When supplied, it enables optional restricted-path mode for the endpoint.
- File and directory arguments are passed as strings; quoting is required when they contain spaces.

### Paths

- Relative paths are resolved against the current working directory.
- UNC paths are supported throughout (`\\AEGIS\share\photos`).
- Inside artifacts (manifests, plans, markers, reports), file paths within a sync root are stored
  with forward slashes (e.g. `sub/file.txt`) for portability. External file arguments use native
  Windows syntax.
- **Bare drive letters** like `D:` resolve to the drive root (`D:\`). The Windows convention
  where `D:` means "the current directory on drive D:" is rejected as ambiguous.
- **Drive-relative paths** like `D:foo` (a drive letter followed by content with no separator)
  are rejected with an error. Use the rooted form `D:\foo` instead.
- This normalisation applies to every directory argument: `scan <folder>`,
  `profile new --left/--right`, `execute --endpoint-jobs`, `orchestrator stage-file --endpoint-jobs`
  / `--source-root`, `orchestrator read-result --jobs`, `endpoint process-once|run --jobs`,
  `submit --submit-folder/--master-folder`, `submit --endpoint-jobs`, `status --jobs-root`,
  `AegisSync.Service --submit-folder/--endpoint-jobs/--jobs-root/--jobs`, and every entry in
  `--allowlist`.
- Deep verification writes reports under `%ProgramData%\AegisSync\DeepVerification\<runId>\` when
  `--out` is omitted.

---

## 2. The workflow

AegisSync follows a staged, plan-before-execution model:

```
scan → compare → plan → preflight → execute → report
```

Each stage produces a durable JSON/JSONL/Markdown artifact that the next stage reads.
You can stop and inspect between any two stages.

Deep verification is an explicit audit path that can run independently of sync execution:

```
verify → deep-verification.md/.json
```

```
              ┌──────────┐
   scan ──────► manifest │
              │  .jsonl  │
              └────┬─────┘
                   │
              ┌────▼────────┐                   ┌──────────┐
   compare ──► diff (json) │      profile new ─►│ profile  │
              └─────────────┘                   │  .json   │
                                                └──────────┘
              ┌────▼────────┐                         │
   plan ─────► plan         │     preflight ──────────┘
              │  .json      │     │
              └────┬────────┘     │
                   │              ▼
                   │         (gating)
                   │              │
              ┌────▼──────────────▼────────────────────────────┐
   execute ──►│ job folder under %ProgramData%\AegisSync\Jobs\ │
              | contains:                                      |
              │   job.json | plan.json | action-events.jsonl   │
              │   current-state.json | reports\report.md/.json │
              └────────────────────────────┬───────────────────┘
                                           │
                              report ──────┘
```

For the staged-transfer mode (`execute --mode staged`), the orchestrator/master compatibility executor also writes to the endpoint
jobs folder and the destination-volume staging area; the endpoint reads from those.

---

## 3. Command reference

Each subsection follows the same layout:
**synopsis**, **options**, **behaviour**, **exit codes**, **examples**, **output**.

---

### 3.1 `scan`

Scan a folder and write a JSON Lines manifest of every file in it.

#### Synopsis

```
aegissync scan <folder> --out <manifest.jsonl> [--hash]
```

#### Options

| Option     | Required | Type      | Description                                                                          |
|------------|----------|-----------|--------------------------------------------------------------------------------------|
| `<folder>` | yes      | directory | Positional. Root folder to scan recursively.                                         |
| `--out`    | yes      | file path | Output manifest file (`.jsonl`). Overwritten if it exists.                           |
| `--hash`   | no       | flag      | Compute SHA-256 for each file. Without this flag, only path/size/mtime are recorded. |
|------------|----------|-----------|--------------------------------------------------------------------------------------|

#### Behaviour

1. Recursively enumerate files under `<folder>` using streaming directory traversal; scan does not
   materialize every directory level before yielding entries.
2. For each file, record `relativePath` (forward-slash, NTFS case-insensitive), `sizeBytes`, `lastModifiedUtc`, and optional `sha256`.
3. Stream-hash with 1 MiB buffers; never load a file fully into memory.
4. Capture size+mtime before and after each hash; if they differ, mark `status: "Unstable"` and emit no trusted checksum.
5. Symbolic links and junctions are skipped (`AttributesToSkip = ReparsePoint`).
6. Errors during enumeration produce per-file error entries; the run continues.

#### Exit codes

| Code | Meaning           |
|------|-------------------|
| 0    | Manifest written. |
| 1    | Usage error.      |
|------|-------------------|

#### Examples

```powershell
aegissync scan "C:\Photos" --out "C:\tmp\photos.manifest.jsonl"
aegissync scan "C:\Photos" --hash --out "C:\tmp\photos.manifest.jsonl"
aegissync scan "\\AEGIS\Backup\Photos" --hash --out "C:\tmp\aegis-photos.manifest.jsonl"
```

#### Output

A `.jsonl` file with one record per line:

```jsonl
{"type":"header","schemaVersion":"1","runId":"…","folderPairId":"","rootPath":"C:\\Photos","scannedAt":"2026-05-18T…"}
{"type":"file","relativePath":"2025/img001.jpg","sizeBytes":2048,"lastModifiedUtc":"2026-05-18T…","checksum":"…","checksumAlgorithm":"SHA-256","status":"Ok"}
{"type":"file","relativePath":"2025/img002.jpg","sizeBytes":3145728,"lastModifiedUtc":"2026-05-18T…","checksum":"…","checksumAlgorithm":"SHA-256","status":"Ok"}
{"type":"error","relativePath":"locked/file.db","error":"Access denied."}
{"type":"footer","totalFiles":2,"totalErrors":1,"completedAt":"2026-05-18T…"}
```

---

### 3.2 `inspect-file`

Show metadata and SHA-256 for a single file.

#### Synopsis

```
aegissync inspect-file <path>
```

#### Options

| Option   | Required | Type | Description                      |
|----------|----------|------|----------------------------------|
| `<path>` | yes      | file | Positional. The file to inspect. |
|----------|----------|------|----------------------------------|

#### Behaviour

1. Stream-hash the file with SHA-256.
2. Detect drift: capture size+mtime before and after; report `Status: Unstable` and no trusted hash if either changed.
3. Print to stdout: absolute path, size in bytes, modified UTC, algorithm, status, hex digest.

#### Exit codes

| Code | Meaning                                |
|------|----------------------------------------|
| 0    | Inspection completed (OK or Unstable). |
| 1    | File not found.                        |
|------|----------------------------------------|

#### Examples

```powershell
aegissync inspect-file "C:\Photos\2025\img001.jpg"
aegissync inspect-file "\\AEGIS\Backup\Photos\img001.jpg"
```

#### Output

```
Path:        C:\Photos\2025\img001.jpg
Size:        2048 bytes
ModifiedUtc: 2026-05-18T10:30:00.0000000Z
Algorithm:   SHA-256
Status:      Ok
SHA-256:     2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824
```

---

### 3.3 `compare`

Diff two manifests. Print a structured summary; optionally write the diff as JSON.

#### Synopsis

```
aegissync compare --left <a.jsonl> --right <b.jsonl> --mode <fast|checksum> [--out <diff.json>]
```

#### Options

| Option    | Required | Type | Description                                                              |
|-----------|----------|------|--------------------------------------------------------------------------|
| `--left`  | yes      | file | Left-side manifest.                                                      |
| `--right` | yes      | file | Right-side manifest.                                                     |
| `--mode`  | yes      | enum | `fast` (path + size + mtime) or `checksum` (path + size + content hash). |
| `--out`   | no       | file | If supplied, write a structured diff JSON to this path.                  |
|-----------|----------|------|--------------------------------------------------------------------------|

`fast` and `checksum` are the only modes. There is no filesize-only mode (BR-COMPARE-002).

`--mode checksum` requires that **both** manifests were produced with `scan --hash`.
If a matched-pair entry on either side lacks a checksum, the command fails with exit code 2 and asks for
a re-scan; nothing is re-hashed by `compare`.

Note: a single-document JSON is written by `compare --out`. Not JSONL: the diff is bounded by its input
manifests, carries document-level metadata (`schemaVersion`, `compareMode`), and is not consumed by any
other AegisSync command (`plan` reads manifests directly).

#### Behaviour

1. Read both manifests. Schema version must be `"1"`.
2. Pair entries by relative path (case-insensitive).
3. Classify each pair:
   - `Same` — paired and identical by the chosen comparator.
   - `OnlyInLeft` — present on left, missing on right.
   - `OnlyInRight` — present on right, missing on left.
   - `Different` — paired but unequal.
   - `Unstable` — either side's manifest entry has `status: "Unstable"`.
4. In `checksum` mode, missing checksums on either side cause a hard error (exit 2). Identical
   checksum with different size is treated as a safety error and aborts the compare.
5. Print counts plus each non-`Same` entry to stdout.

#### Exit codes

| Code | Meaning                                            |
|------|----------------------------------------------------|
| 0    | Diff completed.                                    |
| 1    | Usage error.                                       |
| 2    | Compare failed (missing checksum or safety error). |
|------|----------------------------------------------------|

#### Examples

```powershell
aegissync compare --left .\left.jsonl --right .\right.jsonl --mode fast
aegissync compare --left .\left.jsonl --right .\right.jsonl --mode checksum --out .\diff.json
```

#### Output (stdout)

```
Compare mode:   Fast
Same:           4
OnlyInLeft:     1
OnlyInRight:    1
Different:      1
Unstable:       0
  Different    a.txt
  OnlyInLeft   b.txt
  OnlyInRight  c.txt
```

#### Output (`--out`)

```json
{
  "schemaVersion": "1",
  "compareMode": "Fast",
  "entries": [
    { "relativePath": "a.txt", "kind": "Different",
      "left":  { "sizeBytes": 12, "lastModifiedUtc": "...", "checksum": "...", "status": "Ok" },
      "right": { "sizeBytes": 31, "lastModifiedUtc": "...", "checksum": "...", "status": "Ok" } }
  ]
}
```

---

### 3.4 `plan`

Generate a versioned, immutable JSON sync plan from two manifests.

#### Synopsis

```
aegissync plan --left <a.jsonl> --right <b.jsonl> --mode <oneway-lr|verify-only> [--compare <fast|checksum>] --out <plan.json>
```

#### Options

| Option      | Required | Type | Description                                                                            |
|-------------|----------|------|----------------------------------------------------------------------------------------|
| `--left`    | yes      | file | Left-side manifest.                                                                    |
| `--right`   | yes      | file | Right-side manifest.                                                                   |
| `--mode`    | yes      | enum | `oneway-lr` (left is authoritative) or `verify-only` (no copies; surface differences). |
| `--compare` | no       | enum | `fast` (default) or `checksum`.                                                        |
| `--out`     | yes      | file | Plan output path (`.json`).                                                            |
|-------------|----------|------|----------------------------------------------------------------------------------------|

#### Behaviour

1. Run the chosen comparer over both manifests (see [`compare`](#33-compare) for semantics).
2. Map each diff entry to a `SyncAction`:

| Diff kind     | Mode `oneway-lr` | Mode `verify-only` |
|---------------|------------------|--------------------|
| `Same`        | omit             | omit               |
| `OnlyInLeft`  | `CopyNew`        | `Report`           |
| `OnlyInRight` | omit             | `Report`           |
| `Different`   | `CopyOverwrite`  | `Report`           |
| `Unstable`    | `Report`         | `Report`           |
|---------------|------------------|--------------------|

3. Assign sequential action IDs (`act-0001`, `act-0002`, …).
4. Copy actions carry source-side expected metadata (size, mtime, checksum, algorithm).
   `Report` actions carry the side metadata needed to explain verify/audit findings.
5. Write the plan as indented JSON with `schemaVersion: "1"`.

The plan is **immutable**. It is never auto-modified between generation and execution.

#### Exit codes

| Code | Meaning                                |
|------|----------------------------------------|
| 0    | Plan written.                          |
| 1    | Usage error.                           |
| 2    | Compare failed during plan generation. |
|------|----------------------------------------|

#### Examples

```powershell
aegissync plan --left .\left.jsonl --right .\right.jsonl `
               --mode oneway-lr --compare checksum `
               --out .\plan.json

aegissync plan --left .\left.jsonl --right .\right.jsonl `
               --mode verify-only --out .\verify-plan.json
```

#### Output (`plan.json`)

```json
{
  "schemaVersion": "1",
  "runIdCandidate": "f2c3a5e7…",
  "leftRoot": "C:\\Photos",
  "rightRoot": "\\\\AEGIS\\Backup\\Photos",
  "syncMode": "OneWayLeftToRight",
  "compareMode": "Checksum",
  "generatedAt": "2026-05-18T…",
  "actions": [
    {
      "actionId": "act-0001",
      "relativePath": "2025/img001.jpg",
      "type": "CopyOverwrite",
      "reason": "Different",
      "expectedSizeBytes": 2048,
      "expectedLastModifiedUtc": "2026-01-15T…",
      "expectedChecksum": "2cf24dba5fb0…",
      "expectedChecksumAlgorithm": "SHA-256"
    }
  ]
}
```

---

### 3.5 `profile`

A profile is a **saved declaration of what you want to sync**, not a recipe for *how to do it right now*.

#### The shape of a profile

A profile is a **bundle of folder pairs that belong together**, each with its own sync rules,
plus the named endpoint machines those pairs can point at:

```text
SyncProfile
├── schemaVersion
├── id              "photos-nightly"
├── name            "Nightly photo backup"
├── folderPairs[]   one or more FolderPair entries:
│       ├── id                  "pair-photos"
│       ├── displayName         "Photos archive"
│       ├── isEnabled           true
│       ├── leftPath            "D:\Photos"
│       ├── rightPath           "H:\Backup\Photos"
│       ├── leftEndpointId      null = local machine
│       ├── rightEndpointId     "aegis"
│       ├── syncMode            OneWayLeftToRight  ← per-pair, not profile-wide
│       ├── compareMode         Fast
│       ├── verificationMode    ModifiedAndNewFilesOnly
│       ├── deletePolicy        ReportOnly
│       └── conflictPolicy      LeaveUnresolved
└── endpoints[]     named machine definitions:
        ├── id            "aegis"
        └── machineName   "AEGIS"
```

#### What a profile is for (in today's codebase)

A profile is the user's stable answer to "what are my sync jobs, and where do they go?"
It's the thing you keep, version, share, and edit between runs.

Currently, only three things actually read a profile file:

1. **`aegissync profile show`** — pretty-print it.
2. **`aegissync profile validate`** — structural checks only (`ProfileValidator.Validate`):
   every pair has an `id`, every pair has non-empty paths, no two pairs share an id, no pair
   has identical left/right paths, no pair has left nested inside right (or vice versa).
   No filesystem I/O.
3. **`aegissync preflight --profile X.json`** — structural validation
   + filesystem readiness checks (paths exist, free space, endpoint reachable, etc., depending
   on what the `PreflightService` covers).

That's the entire current consumer list inside the engine.
The WPF Jobs page also reads profile files as the storage backing for named jobs.

#### What a profile is *not* for (today)

This is the part that often surprises people coming from other sync tools:

- **You do not `execute` a profile from the CLI.** The execution input is a **`plan.json`**, not
  a profile. The WPF Jobs page can start a Run flow from a named job definition/profile, scan/plan
  selected pairs, review them, and submit the resulting plans through the orchestrator service.
- **There is no `aegissync sync --profile X.json`** that loops over the profile's pairs, scans
  each side, generates a plan, and submits. That bridge command doesn't exist.
- **A profile is decoupled from the runtime artifacts.** Manifests carry their own `rootPath`
  and plans carry their own `leftRoot`/`rightRoot`; neither references the profile that
  conceptually spawned them. You can throw the profile away after planning and execution still
  works fine.
- **Several profile fields are still forward-looking placeholders.** `deletePolicy`,
  `conflictPolicy`, `verificationMode`, and `leftEndpointId`/`rightEndpointId` exist on the
  `FolderPair` record but are not fully honored by the planner or executor yet. `isEnabled` is
  honored by profile-driven WPF planning and deep verification.

#### Why the profile/plan split exists

The two-document split is intentional and worth understanding:

- A **profile** says *"I want D:\Photos copied left-to-right into H:\Backup\Photos, by fast
  compare."* It's user intent. It's stable across runs. You version it in source control or save it
  to disk like a saved game.
- A **plan** says *"Right now, given what's actually on disk, here are 124 files to copy,
  8 to overwrite, and no destination cleanup work in this copy/update mode."* It's a snapshot of
  work to do. It's specific to one moment in time.

Profiles encode policy; plans encode pending work. The reviewable-plan safety model needs a fresh
plan per execution; profiles let the user not re-declare the policy every time. The current CLI
still has no `scan-and-plan-all-pairs-from-a-profile` command; the WPF Jobs page and Run flow are
the profile-driven control surface today.

#### What the WPF surface does with profiles

The `Jobs` page lists profile-backed named jobs, shows their run history, opens the definition
editor, and can queue a Phase 9 deep-verification audit for the selected named job. Its `Run`
action starts from the named job's pair list and walks the user through scan → compare → plan
review → submit for the selected pairs. Long-running scan, plan, preflight, and deep-verification
work is owned by the orchestrator service as durable wizard tasks.

#### TL;DR

A profile is a **persistent, hand-edited or WPF-generated JSON document that declares a set of
folder pairs and the policies you want applied to each**. The CLI uses it for validation,
preflight, and deep verification; the WPF UI uses it as the named-job definition shown on the Jobs
page, as the starting point of the Run flow, and as the deep-verification profile action. It is
**not** a direct execution input — sync runs still flow through generated `plan.json` artifacts.

Three subcommands for sync profile files.

#### 3.5.1 `profile new`

Create a new profile JSON.

```
aegissync profile new --out <p.json> [--id <id>] [--name <name>] [--left <path>] [--right <path>]
```

| Option    | Required | Type   | Default           | Description                                    |
|-----------|----------|--------|-------------------|------------------------------------------------|
| `--out`   | yes      | file   | —                 | Where to write the profile.                    |
| `--id`    | no       | string | `default`         | Profile id.                                    |
| `--name`  | no       | string | `Default profile` | Display name.                                  |
| `--left`  | no       | path   | —                 | Left path of the seeded folder pair `pair-1`.  |
| `--right` | no       | path   | —                 | Right path of the seeded folder pair `pair-1`. |
|-----------|----------|--------|-------------------|------------------------------------------------|

If both `--left` and `--right` are given, the profile starts with one `FolderPair`
(`pair-1`, `SyncMode: OneWayLeftToRight`, `CompareMode: Checksum`, default policies).

A profile holds a **set of folder pairs** managed together (e.g. a "nightly backup" profile may contain
pairs for photos, documents, and code). `profile new` creates a profile with at most one initial pair
from `--left`/`--right`; additional pairs are added by editing the JSON directly (a `profile add-pair`
subcommand is a planned follow-up). Otherwise the profile has zero pairs and you edit the JSON by hand.

```powershell
aegissync profile new --out .\demo.profile.json --id demo --name "Demo" `
                     --left "C:\Photos" --right "\\AEGIS\Backup\Photos"
```

#### 3.5.2 `profile show`

Print a profile's contents to stdout.

```
aegissync profile show --profile <p.json>
```

#### 3.5.3 `profile validate`

Run structural validation (no I/O) and print results.

```
aegissync profile validate --profile <p.json>
```

Checks:

| Code                             | Severity | Cause                             |
|----------------------------------|----------|-----------------------------------|
| `PROFILE_NO_ID`                  | Error    | Missing profile `id`.             |
| `PROFILE_NO_PAIRS`               | Warning  | Profile has no folder pairs.      |
| `PROFILE_DUPLICATE_PAIR_ID`      | Error    | Two pairs share an id.            |
| `PROFILE_PAIR_NO_ID`             | Error    | A pair has no id.                 |
| `PROFILE_PAIR_EMPTY_PATH`        | Error    | Left or right path is empty.      |
| `PROFILE_PAIR_SAME_PATHS`        | Error    | Left and right paths are equal.   |
| `PROFILE_PAIR_LEFT_INSIDE_RIGHT` | Error    | Left path is nested inside right. |
| `PROFILE_PAIR_RIGHT_INSIDE_LEFT` | Error    | Right path is nested inside left. |
|----------------------------------|----------|-----------------------------------|

#### Exit codes (all `profile` subcommands)

| Code | Meaning                       |
|------|-------------------------------|
| 0    | No errors.                    |
| 1    | One or more `Error` findings. |
|------|-------------------------------|

---

### 3.6 `preflight`

Run structural validation + filesystem checks against a profile, optionally sized by a plan.

#### Synopsis

```
aegissync preflight --profile <p.json> [--plan <plan.json>]
```

#### Options

| Option      | Required | Type | Description                                                                                          |
|-------------|----------|------|------------------------------------------------------------------------------------------------------|
| `--profile` | yes      | file | Profile JSON.                                                                                        |
| `--plan`    | no       | file | If supplied, run destination-space proof against the plan's approved copy actions. |
|-------------|----------|------|------------------------------------------------------------------------------------------------------|

#### Behaviour

1. Run [`profile validate`](#353-profile-validate) checks.
2. For each enabled folder pair:
   - `PREFLIGHT_LEFT_MISSING` (Error) if the left path doesn't exist.
   - `PREFLIGHT_RIGHT_MISSING` (Warning) if the destination folder doesn't exist (it will be created when the run starts).
   - Free-space check on the right volume:
     - With `--plan`: Error if destination-space safety cannot be proved for approved
       `CopyNew`/`CopyOverwrite` actions. The proof models staging peaks, the configured
       post-step free-space buffer (1 MB by default), ignored/non-copy actions, shrinking
       overwrites, and missing destination folders through the nearest existing parent/root.
     - If the proof is safe only by changing execution order, preflight reports an error because
       current execution preserves the reviewed action order.
     - Without `--plan`: Error if `available < 1 GiB`; Warning if `< 2 GiB`.
     - If the destination folder does not exist yet, the check probes the nearest existing parent
       folder or the volume root.
3. `PREFLIGHT_JOB_ROOT_WILL_BE_CREATED` (Info) if the job root doesn't yet exist.
4. If the profile lists endpoints, endpoint jobs folder configuration is checked:
   - `PREFLIGHT_ENDPOINT_JOBS_NOT_CONFIGURED` (Error) if no endpoint jobs folder is supplied.
   - `PREFLIGHT_ENDPOINT_JOBS_MISSING` (Error) if the configured folder is not reachable.
   - `PREFLIGHT_ENDPOINT_JOBS_REACHABLE` (Info) when it is reachable.

Free-space numbers are reported with binary prefixes: GiB / MiB / KiB / B.

CLI `execute` and orchestrator submit processing run the same destination-space proof again before
creating runnable work. Preflight is a user-visible early warning, not the only safety gate.

#### Exit codes

| Code | Meaning                     |
|------|-----------------------------|
| 0    | No Error findings.          |
| 1    | At least one Error finding. |
|------|-----------------------------|

#### Examples

```powershell
aegissync preflight --profile .\demo.profile.json
aegissync preflight --profile .\demo.profile.json --plan .\plan.json
```

#### Output

```
Error   PREFLIGHT_INSUFFICIENT_FREE_SPACE [\\AEGIS\Backup\Photos]: Destination volume has 5.2 GiB free; this plan needs 12.7 GiB.
Info    PREFLIGHT_JOB_ROOT_WILL_BE_CREATED [C:\ProgramData\AegisSync\Jobs]: Job root will be created on first execute.
```

---

### 3.7 `verify`

Run an explicit verification audit without modifying either side. The CLI command and WPF profile
action use the same deep verification engine and write Markdown/JSON audit reports.

#### Synopsis

```
aegissync verify --profile <p.json> --mode deep-all [--out <folder>]
```

#### Options

| Option      | Required | Type   | Default                                                   | Description                                                                 |
|-------------|----------|--------|-----------------------------------------------------------|-----------------------------------------------------------------------------|
| `--profile` | yes      | file   | -                                                         | Profile JSON containing the folder pairs to audit.                          |
| `--mode`    | yes      | enum   | -                                                         | Currently `deep-all` only. Hashes all files in enabled folder pairs.        |
| `--out`     | no       | folder | `%ProgramData%\AegisSync\DeepVerification\<runId>`        | Output folder for `deep-verification.md` and `deep-verification.json`.      |
|-------------|----------|--------|-----------------------------------------------------------|-----------------------------------------------------------------------------|

#### Behaviour

1. Load and structurally validate the profile.
2. Enumerate each enabled folder pair.
3. Hash every readable file on both sides with SHA-256.
4. Compare matching relative paths by checksum and size.
5. Record matched files, mismatches, left-only files, right-only files, unstable files, and
   read/hash errors.
6. Write both Markdown and JSON reports under the output folder.

Deep verification is intentionally slower than normal execution verification. It is for deliberate
audits, not the default run path.

#### Exit codes

| Code | Meaning                                                        |
|------|----------------------------------------------------------------|
| 0    | Audit completed with no mismatches, missing files, or errors.  |
| 1    | Usage/profile validation error.                                |
| 2    | Audit completed and found one or more verification problems.   |
|------|----------------------------------------------------------------|

#### Examples

```powershell
aegissync verify --profile .\demo.profile.json --mode deep-all
aegissync verify --profile .\demo.profile.json --mode deep-all --out C:\Tmp\AegisVerify
```

#### Output

```
Deep verification is explicit and may be slow: hashing all files in enabled folder pairs.
Run id:     f2c3a5e7…
Pairs:      1
Matched:    124
Problems:   2
Report MD:  C:\Tmp\AegisVerify\deep-verification.md
Report JSON: C:\Tmp\AegisVerify\deep-verification.json
```

---

### 3.8 `execute`

Run an approved plan. Two modes: local (Phase 3) or staged (Phase 5).

#### Synopsis

```
aegissync execute --plan <plan.json> [--mode <local|staged>] [--endpoint-jobs <folder>]
                 [--pairing-key <key>] [--master-id <id>] [--endpoint-id <id>] [--key-id <id>]
```

#### Options

| Option            | Required    | Type   | Default | Description                                                                                                      |
|-------------------|-------------|--------|---------|------------------------------------------------------------------------------------------------------------------|
| `--plan`          | yes         | file   | —       | Plan JSON to execute.                                                                                            |
| `--mode`          | no          | enum   | `local` | `local` = in-process executor; `staged` = orchestrator/endpoint protocol.                                        |
| `--endpoint-jobs` | conditional | folder | —       | Required when `--mode staged`. Path to the endpoint AegisSyncJobs folder (typically on AEGIS, accessed via SMB). |
| `--pairing-key`   | conditional | string | —       | Required when `--mode staged`. Shared key used to sign ready markers. Prefix with `base64:` for base64 input.    |
| `--master-id`     | no          | string | master  | Trusted master id written into marker authorization.                                                             |
| `--endpoint-id`   | no          | string | endpoint| Endpoint id written into marker authorization.                                                                   |
| `--key-id`        | no          | string | default | Pairing key id written into marker authorization.                                                                |
|-------------------|-------------|--------|---------|------------------------------------------------------------------------------------------------------------------|

#### Behaviour

1. Read the plan. Safety-sensitive enum values in the plan, including per-action `approval`, are
   required and must be valid; malformed values fail closed instead of defaulting to `Process`.

2. Evaluate the approved plan with the suspicious-batch guard before creating a job. If the plan
   contains a suspicious overwrite or new-extension wave, execution is blocked and no job folder is
   created.

3. Prove destination-space safety for approved copy actions before creating a job. Missing expected
   source sizes, unreadable destination free space, insufficient projected free space, or a schedule
   that would require currently unsupported action reordering blocks execution and returns exit
   code 2.

4. Mint a fresh execution run id and create a durable job folder at
   `%ProgramData%\AegisSync\Jobs\<runId>\` containing `job.json`, `plan.json`, an empty
   `action-events.jsonl`, and `logs/`/`reports/` subfolders. Reusing an existing run id is a
   recovery/resume concern, not a new execution concern. CLI `execute` updates `job.json` to
   `Running` before execution and to the terminal outcome (`Completed` or `Failed`) after reports
   are written.

5. For each action:
   - **`local` mode**: pre-validate source (skip on drift), stream-copy to `<dest>.aegissync-part` while hashing,
     compare against `expectedChecksum`, atomic-move on match, delete staging on mismatch.
   - **`staged` mode**: stream-copy to `<destination-volume>\.AegisSyncStaging\incoming\` while hashing,
     write a ready marker, then poll the endpoint jobs folder for `completed/<runId>/<actionId>/result.json` or `failed/<runId>/<actionId>/failure.json`.

6. Emit per-action events to `action-events.jsonl`. The state machine for each copy is:
   ```
   Approved → CopyingToStaging → CopiedToStaging → DestinationVerifying → Finalized
                                                                        → DestinationVerificationFailed
                                                                        → Failed
                                                                        → Skipped
   ```
7. Write `current-state.json` and both `reports/report.md` and `reports/report.json`.

The left (source) side is never written to. There is no delete action.

#### Exit codes

| Code | Meaning                                                                   |
|------|---------------------------------------------------------------------------|
| 0    | All actions ended in `Finalized`, `Reported`, or `Skipped`.               |
| 1    | Usage error.                                                              |
| 2    | Plan was blocked by the suspicious-batch guard, destination-space safety could not be proved, or at least one action ended in `Failed` or `DestinationVerificationFailed`. |
|------|---------------------------------------------------------------------------|

#### Examples

```powershell
# Local same-volume sync.
aegissync execute --plan .\plan.json

# Staged sync to an endpoint running on AEGIS via SMB.
aegissync execute --plan .\plan.json --mode staged `
                  --endpoint-jobs "\\AEGIS\AegisSyncJobs" `
                  --pairing-key "<shared-secret>"
```

#### Output

```
Job folder: C:\ProgramData\AegisSync\Jobs\f2c3a5e7…
Mode:       staged
Executing 3 action(s) ...
Run id:    f2c3a5e7…
Planned:   3
Finalized: 2
Reported:  1
Skipped:   0
Failed:    0
Verif.fail:0
```

---

### 3.9 `report`

Re-render the report for an existing job to stdout.

#### Synopsis

```
aegissync report --job <runId> [--format <md|json>]
```

#### Options

| Option     | Required | Type   | Default | Description                                                                      |
|------------|----------|--------|---------|----------------------------------------------------------------------------------|
| `--job`    | yes      | string | —       | Run id. The job folder must exist under `%ProgramData%\AegisSync\Jobs\<runId>\`. |
| `--format` | no       | enum   | `md`    | `md` = Markdown; `json` = structured.                                            |
|------------|----------|--------|---------|----------------------------------------------------------------------------------|

#### Behaviour

1. Load the job (`job.json` + `plan.json` + `action-events.jsonl`).
2. Replay events to compute the current per-action state.
3. Render the report in the requested format and write it to stdout.

Reports include:
- Run id, generated time, sync mode, compare mode, left/right roots.
- Summary counts: Planned / Finalized / Reported / Skipped / Failed / Verification failed.
- Per-action table: id, path, type, reason, user approval, final state, expected hash, actual hash, message.
- A "Failed payloads" section listing the on-disk locations of any failed staged payloads.

Reports are also written to the job folder under `reports\report.md` and `reports\report.json` during `execute`;
this command lets you regenerate or re-view them. Cancelled jobs can still have reports for actions
that reached durable states before cancellation.

#### Exit codes

| Code | Meaning                      |
|------|------------------------------|
| 0    | Report printed.              |
| 1    | Job not found or unreadable. |
|------|------------------------------|

#### Examples

```powershell
aegissync report --job f2c3a5e7…
aegissync report --job f2c3a5e7… --format json
```

---

### 3.10 `orchestrator stage-file`

Orchestrator role. Stage a single source file to the destination volume and write its ready marker.
Use this to drive the staged protocol manually (one file at a time).
`master stage-file` is accepted as a compatibility alias.

#### Synopsis

```
aegissync orchestrator stage-file --source <path> --dest <path> --endpoint-jobs <folder>
                                  --pairing-key <key>
                                  [--source-root <path>] [--overwrite]
                                  [--run-id <id>] [--action-id <id>]
                                  [--master-id <id>] [--endpoint-id <id>] [--key-id <id>]
```

#### Options

| Option            | Required | Type   | Default    | Description                                                                                                                                            |
|-------------------|----------|--------|------------|--------------------------------------------------------------------------------------------------------------------------------------------------------|
| `--source`        | yes      | file   | —          | The file to stage.                                                                                                                                     |
| `--dest`          | yes      | path   | —          | Final destination path on the endpoint volume. Must be a full file path, not a directory.                                                              |
| `--endpoint-jobs` | yes      | folder | —          | Endpoint's AegisSyncJobs folder.                                                                                                                       |
| `--source-root`   | no       | path   | —          | If supplied, the marker's `relativePath` is derived as `<source>` relative to `<source-root>`. Preserves subdirectory structure (e.g. `sub/file.bin`). |
| `--overwrite`     | no       | flag   | false      | Allow finalization to replace an existing destination.                                                                                                 |
| `--run-id`        | no       | string | new GUID   | Stable run id for this stage operation.                                                                                                                |
| `--action-id`     | no       | string | `act-0001` | Stable action id.                                                                                                                                      |
| `--pairing-key`   | yes      | string | —          | Shared key used to sign the ready marker. Prefix with `base64:` for base64 input.                                                                      |
| `--master-id`     | no       | string | master     | Trusted orchestrator/master compatibility id written into marker authorization.                                                                         |
| `--endpoint-id`   | no       | string | endpoint   | Endpoint id written into marker authorization.                                                                                                         |
| `--key-id`        | no       | string | default    | Pairing key id written into marker authorization.                                                                                                      |
|-------------------|----------|--------|------------|--------------------------------------------------------------------------------------------------------------------------------------------------------|

#### Behaviour

1. Resolve the staging root as `<destination-volume>\.AegisSyncStaging\incoming\` (same volume as `--dest`).
2. Stream-copy `--source` into the staging area as `<runId>.<actionId>.<sanitized>.aegissync-part`, computing SHA-256.
3. If the source drifts during streaming, delete the staged payload and exit non-zero.
4. Write a ready marker via temp-file + atomic rename to `<endpoint-jobs>\incoming\<runId>.<actionId>.ready.json`.

The endpoint will not see the marker until the rename completes (SR-STAGE-006).

#### Exit codes

| Code | Meaning                             |
|------|-------------------------------------|
| 0    | Payload + marker written.           |
| 1    | Usage error or source file missing. |
|------|-------------------------------------|

#### Examples

```powershell
# Phase 4 style: single file, no relative path preserved.
aegissync orchestrator stage-file `
  --source "D:\Source\film.mov" `
  --dest   "H:\Backup\film.mov" `
  --endpoint-jobs "H:\AegisSyncJobs" `
  --pairing-key "<shared-secret>"

# With --source-root: preserves "videos/2025/film.mov" as the marker's relativePath.
aegissync orchestrator stage-file `
  --source      "D:\Source\videos\2025\film.mov" `
  --source-root "D:\Source" `
  --dest        "H:\Backup\videos\2025\film.mov" `
  --endpoint-jobs "H:\AegisSyncJobs" `
  --run-id      "run-2026-05-18" `
  --action-id   "act-0001" `
  --pairing-key "<shared-secret>"
```

#### Output

```
Run id:      run-2026-05-18
Action id:   act-0001
Relative:    videos/2025/film.mov
Staged at:   H:\.AegisSyncStaging\incoming\run-2026-05-18.act-0001.videos_2025_film.mov.aegissync-part
Marker:      H:\AegisSyncJobs\incoming\run-2026-05-18.act-0001.ready.json
Bytes:       2097152000
SHA-256:     a1b2c3d4…
```

---

### 3.11 `orchestrator read-result`

Orchestrator role. Look up the endpoint's outcome for a specific (run-id, action-id).
`master read-result` is accepted as a compatibility alias.

#### Synopsis

```
aegissync orchestrator read-result --jobs <folder> --run-id <id> --action <id>
```

#### Options

| Option     | Required | Type   | Description                      |
|------------|----------|--------|----------------------------------|
| `--jobs`   | yes      | folder | Endpoint's AegisSyncJobs folder. |
| `--run-id` | yes      | string | Run id.                          |
| `--action` | yes      | string | Action id.                       |
|------------|----------|--------|----------------------------------|

#### Behaviour

1. Look for `<jobs>\completed\<runId>\<actionId>\result.json` — if found, print `succeeded` and the JSON.
2. Else look for `<jobs>\failed\<runId>\<actionId>\failure.json` — if found, print `failed` and the JSON.
3. Else print `pending`.

#### Exit codes

| Code | Meaning                                               |
|------|-------------------------------------------------------|
| 0    | Succeeded (result.json found).                        |
| 1    | Pending (neither result.json nor failure.json found). |
| 2    | Failed (failure.json found).                          |
|------|-------------------------------------------------------|

#### Examples

```powershell
aegissync orchestrator read-result --jobs "H:\AegisSyncJobs" `
                                   --run-id "run-2026-05-18" --action "act-0001"
```

#### Output

```
succeeded

{
  "schemaVersion": "1",
  "runId": "run-2026-05-18",
  "actionId": "act-0001",
  "status": "Succeeded",
  "completedAt": "2026-05-18T…",
  "expectedChecksum": "a1b2c3d4…",
  "actualChecksum": "a1b2c3d4…",
  "finalSizeBytes": 2097152000,
  "message": "Finalized."
}
```

---

### 3.12 `endpoint process-once`

Endpoint role. Process exactly one waiting ready marker, then exit.

#### Synopsis

```
aegissync endpoint process-once --jobs <folder> --pairing-key <key>
                                [--master-id <id>] [--endpoint-id <id>] [--key-id <id>]
                                [--allowlist <root> [<root> ...]]
```

#### Options

| Option        | Required | Type              | Description                                                                                                                                                  |
|---------------|----------|-------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `--jobs`      | yes      | folder            | The endpoint AegisSyncJobs folder to drain from.                                                                                                             |
| `--pairing-key` | yes    | string            | Shared key used to verify ready-marker authorization. Prefix with `base64:` for base64 input.                                                               |
| `--master-id` | no       | string            | Trusted orchestrator/master compatibility id. Defaults to `master`.                                                                                           |
| `--endpoint-id` | no     | string            | This endpoint id. Defaults to `endpoint`.                                                                                                                    |
| `--key-id`    | no       | string            | Trusted pairing key id. Defaults to `default`.                                                                                                               |
| `--allowlist` | no       | one or more paths | Optional restricted-mode destination roots. When omitted, safe absolute destination paths are allowed. When supplied, `finalDestinationPath` must lie under one of these roots. |
|---------------|----------|-------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------|

#### Behaviour

1. Scan `<jobs>\incoming\` for the first `*.ready.json`. Exit with "no markers to process" if none.
2. Read the marker and verify trusted-orchestrator/master compatibility authorization.
3. Move authorized markers to `<jobs>\working\`.
4. Check the marker's `finalDestinationPath` against endpoint path policy. Reject (writes failure.json under `failed/`) if unsafe or outside configured restricted roots.
5. Confirm the staged payload exists on disk.
6. Re-check destination precondition (e.g. `CreateNew` and destination already exists → fail).
7. Hash the staged payload locally with SHA-256.
8. Compare against the marker's `expectedChecksum`. On match: atomic-move to the final destination, write `completed/<runId>/<actionId>/result.json`.
   On mismatch: move the staged payload to `failed/<runId>/<actionId>/payload.aegissync-failed`, write `failure.json` with `failureStage: "EndpointHashMismatch"`.
9. Delete the marker from `<jobs>\working\`.

#### Exit codes

| Code | Meaning                                                                     |
|------|-----------------------------------------------------------------------------|
| 0    | Action succeeded (or there was nothing to do).                              |
| 1    | Usage error.                                                                |
| 2    | Action failed (hash mismatch, staged payload missing, precondition failed). |
| 3    | Action rejected by endpoint policy.                                         |
|------|-----------------------------------------------------------------------------|

#### Examples

```powershell
aegissync endpoint process-once --jobs "H:\AegisSyncJobs" `
                                --pairing-key "<shared-secret>"

# Optional restricted roots:
aegissync endpoint process-once --jobs "H:\AegisSyncJobs" `
                                --pairing-key "<shared-secret>" `
                                --allowlist "H:\Backup" "G:\Archive"
```

#### Output

```
Run id:    run-2026-05-18
Action id: act-0001
Status:    Succeeded
Message:   Finalized.
```

---

### 3.13 `endpoint run`

Endpoint role. Drain ready markers in a loop until cancelled (Ctrl+C).

#### Synopsis

```
aegissync endpoint run --jobs <folder> --pairing-key <key>
                     [--master-id <id>] [--endpoint-id <id>] [--key-id <id>]
                     [--allowlist <root> [<root> ...]]
```

#### Options

Same as [`endpoint process-once`](#312-endpoint-process-once).

#### Behaviour

1. Print the configured `--jobs` folder and path-policy mode.
2. Loop:
   - Try to process one marker via the same logic as `process-once`.
   - If processed: log the outcome and loop immediately for the next.
   - If no marker: sleep briefly (500 ms by default) and re-poll.
3. On Ctrl+C: shut down cleanly, print `Endpoint stopped.`

#### Exit codes

| Code | Meaning         |
|------|-----------------|
| 0    | Clean shutdown. |
| 1    | Usage error.    |
|------|-----------------|

#### Examples

```powershell
aegissync endpoint run --jobs "H:\AegisSyncJobs" --pairing-key "<shared-secret>"
```

#### Output (interactive)

```
Endpoint running. Jobs: H:\AegisSyncJobs
Restricted roots: (off)
Press Ctrl+C to stop.
[14:30:02] run=run-2026-05-18 action=act-0001 status=Succeeded — Finalized.
[14:30:02] run=run-2026-05-18 action=act-0002 status=Succeeded — Finalized.
[14:30:03] run=run-2026-05-18 action=act-0003 status=Failed — Hash mismatch.
...
```

---

### 3.14 `submit`

Submit an approved plan to a running orchestrator service through the file-based submit folder.

#### Synopsis

```
aegissync submit --plan <plan.json> [--submit-folder <folder>] [--endpoint-jobs <folder>]
```

`--master-folder` is accepted as an alias for `--submit-folder`.

#### Options

| Option            | Required | Type   | Description                                                                 |
|-------------------|----------|--------|-----------------------------------------------------------------------------|
| `--plan`          | yes      | file   | Approved plan JSON to submit.                                               |
| `--submit-folder` | no       | folder | Orchestrator submit folder. Defaults to `%ProgramData%\AegisSync\Submit`.   |
| `--endpoint-jobs` | no       | folder | Endpoint jobs folder to include in the submit request.                      |
|-------------------|----------|--------|-----------------------------------------------------------------------------|

#### Behaviour

1. Read the plan and evaluate it with the suspicious-batch guard.
2. Mint a fresh execution run id for this submission. The plan's `runIdCandidate` remains part of
   the reusable plan artifact, but new submissions do not silently reuse it.
3. Write a unique temporary file in the submit folder.
4. Atomically rename it to `<runId>.submit.json`; the write fails if a pending or processing
   submit artifact already exists for that run id.
5. The orchestrator service claims it by renaming it to `<runId>.processing.json`.

If the orchestrator can read the claim and plan safely but rejects the work before execution, including
because suspicious-batch or destination-space safety blocks the run, it creates a normal failed job
artifact. If the claim or required identifiers/paths are unsafe or unreadable, the claim is moved
to `failed-submissions/<timestamp-safe-id>/` with a `failure.json` record and is removed from the
active queue.

#### Exit codes

| Code | Meaning                              |
|------|--------------------------------------|
| 0    | Submit request written.              |
| 1    | Usage error or unreadable plan file. |
|------|--------------------------------------|

#### Example

```powershell
aegissync submit --plan "C:\tmp\plan.json" `
                 --submit-folder "C:\ProgramData\AegisSync\Submit" `
                 --endpoint-jobs "\\AEGIS\AegisSyncJobs"
```

---

### 3.15 `status`

Print a structured snapshot of orchestrator job folders.

#### Synopsis

```
aegissync status [--jobs-root <folder>] [--job <runId>] [--format <text|json>]
```

#### Options

| Option        | Required | Type   | Description                                                        |
|---------------|----------|--------|--------------------------------------------------------------------|
| `--jobs-root` | no       | folder | Orchestrator job root. Defaults to `%ProgramData%\AegisSync\Jobs`. |
| `--job`       | no       | string | Optional run id. Without it, all jobs are listed newest first.     |
| `--format`    | no       | enum   | `text` (default) or `json`.                                        |
|---------------|----------|--------|--------------------------------------------------------------------|

#### Behaviour

1. Read job metadata, plan, and `action-events.jsonl`.
2. Replay the event log into per-action current state.
3. Print counts for approved, copying, verifying, finalized, skipped, failed, and verification-failed actions.

`status` reads the durable orchestrator job folder directly. In Phase 6 this was the file-based
equivalent of querying the service process; the WPF/control-channel phases now use loopback HTTP.

#### Exit codes

| Code | Meaning                                |
|------|----------------------------------------|
| 0    | Status printed, or no jobs were found. |
| 1    | Requested job was unreadable/missing.  |
|------|----------------------------------------|

---

### 3.16 `pairing`

Trusted endpoint pairing helper commands.

##### `pairing generate-key`

```
aegissync pairing generate-key [--bytes <count>]
```

Generates a random base64 pairing key suitable for `--pairing-key` or service configuration files.
The default is 32 random bytes and the output includes the required `base64:` prefix.

Example:

```powershell
$key = aegissync pairing generate-key
AegisSync.Service --role endpoint --jobs "H:\AegisSyncJobs" --pairing-key $key
```

Exit codes:

| Code | Meaning                                |
|------|----------------------------------------|
| 0    | Key printed.                           |
| 1    | Usage error, such as `--bytes < 32`.   |
|------|----------------------------------------|

---

### 3.17 `abandoned`

Inspect the endpoint's `abandoned/` folder produced by Phase 7 startup recovery. The endpoint moves
unsafe restart residue (claimed-but-orphaned markers, orphan payloads, malformed markers) into
`<endpoint-jobs>/abandoned/<runId>/<actionId>/` and writes an `abandoned.json` record describing
the reason. These records are not deleted; an operator inspects them and decides next steps.

#### Subcommands

##### `abandoned list`

```
aegissync abandoned list --jobs <endpoint-jobs-folder>
```

Lists every `abandoned.json` in the folder, sorted by `observedAt`, with run id, action id, and reason.

##### `abandoned show`

```
aegissync abandoned show --jobs <endpoint-jobs-folder> --run-id <runId> --action <actionId>
```

Prints the raw `abandoned.json` content for one record.

#### Exit codes

| Code | Meaning                                |
|------|----------------------------------------|
| 0    | Listing printed (or no records found). |
| 1    | Usage error.                            |
| 2    | Requested record missing/unreadable.    |
|------|----------------------------------------|

---

## 4. Service host

`AegisSync.Service` is a console-runnable host for the preferred orchestrator role and endpoint roles. It is
composition-only: the hosted roles reuse the same Application and Infrastructure services exercised by
the CLI. In the service-host topology, both roles require the same pairing configuration so the
orchestrator/master compatibility executor can sign ready markers and the endpoint can verify them before local I/O.

### Orchestrator role

```
AegisSync.Service --role orchestrator --console `
                  [--config <file>] `
                  --pairing-key <key> `
                  [--submit-folder <folder>] `
                  [--endpoint-jobs <folder>] `
                  [--endpoint-job-root <endpointId=folder> ...] `
                  [--jobs-root <folder>] `
                  [--http-port <port>] `
                  [--master-id <id>] `
                  [--endpoint-id <id>] `
                  [--key-id <id>] `
                  [--profiles-folder <folder>] `
                  [--scratch-folder <folder>]
```

`--role master` is accepted as a compatibility alias for `--role orchestrator`.

When both `firebird` and `aegis` endpoint job roots are configured through repeated
`--endpoint-job-root endpointId=folder` options or the `endpointJobRoots` configuration object, the
orchestrator uses endpoint-symmetric file-based endpoint work as the primary execution path. The
source endpoint stages and proves source bytes; the destination endpoint verifies and finalizes
locally. If the endpoint-root map is incomplete, the orchestrator uses compatibility ready-marker
staged execution only when `--endpoint-jobs <folder>` is configured. With neither a complete map nor
`--endpoint-jobs`, startup fails with a configuration error.

The orchestrator watches the submit folder for `*.submit.json`, claims each request by renaming it to
`*.processing.json`, executes the submitted plan, writes the standard job folder and reports, and
deletes the processing file after successful completion, terminal failed-job creation, or
operator-cancelled processing. Unsafe or unreadable claims are moved to
`failed-submissions/<timestamp-safe-id>/` with `failure.json`. If the orchestrator restarts with a claimed
`.processing.json` file but no corresponding job folder or failed-submission record, the claim is
requeued as `*.submit.json` instead of being discarded.
HTTP cancel is a non-terminal request: it sets the in-process cancel flag, the current service run
stops between actions, and the job remains recoverable from durable job state.

Both roles can load settings from a JSON configuration file. If `--config <file>` is omitted,
`AegisSync.Service` reads `%ProgramData%\AegisSync\Config\service.json` when that file exists.
Command-line options override values from the file. The supported keys match the service host
configuration property names; JSON property casing is not significant:

```json
{
  "role": "orchestrator",
  "submitFolder": "C:\\ProgramData\\AegisSync\\Submit",
  "endpointJobs": "H:\\AegisSyncJobs",
  "endpointJobRoots": {
    "firebird": "C:\\ProgramData\\AegisSync\\FirebirdEndpointJobs",
    "aegis": "H:\\AegisSyncJobs"
  },
  "jobsRoot": "C:\\ProgramData\\AegisSync\\Jobs",
  "httpPort": 9444,
  "profilesFolder": "C:\\ProgramData\\AegisSync\\Profiles",
  "scratchFolder": "C:\\ProgramData\\AegisSync\\WizardScratch",
  "pairingKey": "local-dev-pairing-key",
  "masterId": "master",
  "endpointId": "endpoint",
  "keyId": "default",
  "planSafety": {
    "minimumActionCountForOverwriteWave": 20,
    "maximumOverwriteRatio": 0.8,
    "maximumOverwriteBytes": 1099511627776,
    "minimumActionCountForNewExtensionWave": 50,
    "maximumSingleExtensionNewFileRatio": 0.8,
    "minimumActionCountForSameSizeOverwriteWave": 50,
    "maximumSameSizeOverwriteRatio": 0.8
  },
  "destinationSpace": {
    "minimumFreeBytes": 1048576
  }
}
```

The `planSafety` and `destinationSpace` sections are orchestrator runtime policy. They can also be edited
from WPF `Configuration`; successful updates are applied immediately to orchestrator submission blocking
and reflected in WPF plan-review warnings. Invalid values fail closed: action-count thresholds must
be zero or greater, ratios must be between 0 and 1, and byte thresholds/buffers must not be
negative. For suspicious-plan guard fields, `0` intentionally disables that specific guard or
threshold; for the destination-space buffer, `0` means no extra buffer while destination-space proof
itself still runs.

#### Phase 8 HTTP control channel (`--http-port`)

When `--http-port <port>` is provided, the orchestrator also binds a loopback HTTP server on
`http://127.0.0.1:<port>` exposing a JSON control surface used by the WPF UI
(`AegisSync.Presentation.Wpf`). The HTTP server is loopback-only; it is not accessible from the network.

| Method | Path                          | Purpose                                                       |
|--------|-------------------------------|---------------------------------------------------------------|
| GET    | `/health`                     | Orchestrator alive, topology role, execution mode, version, ready-marker signing status, configured endpoint jobs folder/root map, and runtime configuration snapshot. |
| GET    | `/configuration`              | Returns runtime safety policy (`planSafety`, `destinationSpace`). |
| PUT    | `/configuration`              | Updates runtime safety policy and persists it into the service configuration file. |
| GET    | `/jobs`                       | All jobs newest-first.                                        |
| GET    | `/jobs/{runId}`               | One job's status + per-state action counts + pause flags.     |
| GET    | `/jobs/{runId}/events`        | Replays the action-event log; `?since=<idx>` for incremental polling. |
| GET    | `/jobs/{runId}/report`        | Returns Reports v4 JSON when written, else 404.               |
| POST   | `/jobs/submit`                | `{ "planPath", "endpointJobsFolder" }` -> validates the plan, mints a fresh execution run id, and writes a `*.submit.json` file the orchestrator watcher then claims. |
| GET    | `/job-groups`                 | Lists grouped multi-pair submissions with aggregated parent status and child run streams. |
| GET    | `/job-groups/{groupId}`       | Returns one grouped multi-pair submission.                    |
| POST   | `/job-groups/submit`          | `{ plans: [...] }` → writes one durable group artifact plus one fresh `*.submit.json` child run per reviewed folder pair. |
| POST   | `/jobs/{runId}/cancel`        | Sets the in-process cancel flag without marking the job terminal. |
| POST   | `/jobs/{runId}/pause`         | Soft pause (executor stops between actions).                  |
| POST   | `/jobs/{runId}/resume`        | Release the pause gate.                                       |

If `--http-port` is omitted, the orchestrator runs as before (file-based submit only, no HTTP).

#### Phase 8.1 engine endpoints (ADR-017)

When `--http-port` is set, the orchestrator also exposes the engine operations the WPF wizard needs
so the GUI runs scan / compare / plan / preflight without dropping to the CLI.

| Method | Path                       | Purpose                                                                                          |
|--------|----------------------------|--------------------------------------------------------------------------------------------------|
| POST   | `/scan`                    | `{ folder, hash }` → runs `ScanService`; returns a manifest path + `{ fileCount, errorCount, totalBytes }`. |
| POST   | `/plan`                    | `{ leftManifestPath, rightManifestPath, syncMode, compareMode }` → runs compare + plan; returns plan path + action summary + the full action list. |
| POST   | `/plan/approvals`          | `{ planPath, actions: [{ actionId, approval }] }` → persists per-action approval choices into the plan artifact. |
| POST   | `/preflight`               | `{ profilePath?, folderPairId?, leftPath?, rightPath?, planPath? }` → runs `PreflightService`; returns the issue list. |
| GET    | `/profiles`                | Lists `*.profile.json` files in `--profiles-folder`.                                              |
| GET    | `/profiles/{name}`         | Loads one profile.                                                                                |
| POST   | `/profiles`                | `{ name, profile }` → writes/updates a profile file under `--profiles-folder`.                    |

#### Durable wizard task endpoints

The synchronous `/scan`, `/plan`, and `/preflight` endpoints remain available for compatibility.
The WPF client now prefers durable wizard tasks so long-running pre-execution and verification work is owned by the
orchestrator service and can be observed/cancelled while the UI is running. WPF does not resume unfinished
job definitions across application restarts; startup cleanup clears existing preparation task records.

| Method | Path                              | Purpose                                                                 |
|--------|-----------------------------------|-------------------------------------------------------------------------|
| POST   | `/wizard/tasks/scan`              | Starts a background scan task; returns a durable task record immediately. |
| POST   | `/wizard/tasks/plan`              | Starts a background compare/plan task from two manifest paths.           |
| POST   | `/wizard/tasks/preflight`         | Starts a background preflight task.                                      |
| POST   | `/wizard/tasks/deep-verification` | Starts a background deep verification task for a saved profile name.     |
| GET    | `/wizard/tasks`                   | Lists persisted wizard tasks newest-first for status/inspection.        |
| GET    | `/wizard/tasks/{taskId}`          | Returns task status, progress, result, and error details.                |
| POST   | `/wizard/tasks/{taskId}/cancel`   | Requests cancellation for a queued/running wizard task.                  |
| DELETE | `/wizard/tasks/completed`         | Best-effort cleanup of terminal wizard task records and unreferenced scratch artifacts. |
| DELETE | `/wizard/tasks`                   | Best-effort startup cleanup of all wizard task records and unreferenced scratch artifacts. |
| GET    | `/setup/data/preview`             | Returns reset-area summaries and exact files/folders that setup cleanup would remove. |
| DELETE | `/setup/data`                     | Clears selected or all previewed setup-data areas.                       |

The wizard's scratch folder (`--scratch-folder`, defaults to `<jobs-root>/WizardScratch`) holds the
manifests + plan files produced by `/scan` and `/plan`, plus task records under `Tasks/<taskId>/`.
Task IDs are treated as filesystem-safe path segments before records are loaded, cancelled, or
deleted. Running task work is linked to the orchestrator-service lifetime so shutdown cancels and drains
active scan/plan/preflight operations before the host exits. Terminal-task cleanup also removes
scratch manifests and plans that are no longer referenced by remaining wizard tasks or submit-queue
records. Plans still referenced by pending, claimed, or failed submit records are retained so queued
work and diagnostics are not broken. Manual Clear setup remains the explicit full preview/clear path.
Deep verification reports are written under the service deep-verification report root and surfaced
through each completed task's result paths.

`/setup/data/preview` and `/setup/data` back the WPF `Clear setup` dialog. The cleanup model
distinguishes submit queue records, jobs/run history, scratch artifacts, endpoint job/result
artifacts, profiles, and deep-verification reports. Shared/configured containers remove only
recognized AegisSync artifacts listed by the preview. AegisSync-created operational roots can carry
`.aegissync-owned-root.json`; a valid marker for the matching reset area lets cleanup remove the
root folder itself only after approved cleanup leaves it empty. If unrecognized entries keep a
marked root in place, the marker remains so future cleanup can still prove ownership. Cleanup never
targets source or destination folders, and active wizard tasks block unsafe cleanup.

### Endpoint role

```
AegisSync.Service --role endpoint --console `
                  [--config <file>] `
                  --pairing-key <key> `
                  --jobs <folder> `
                  [--master-id <id>] `
                  [--endpoint-id <id>] `
                  [--key-id <id>] `
                  [--allowlist <root> [<root> ...]]
```

The endpoint drains ready markers from the endpoint jobs folder and verifies that each marker was
signed by the paired master before claiming and touching local destination paths. `--pairing-key`
is required for the service host. `--master-id`, `--endpoint-id`, and `--key-id` default to
`master`, `endpoint`, and `default`; use matching values on both service roles.

`--allowlist` is optional restricted mode. When omitted, safe absolute destination paths are
allowed. When supplied, destination paths must also lie under one of the configured roots.
Endpoint configuration uses the same file shape; the endpoint-specific keys are `role`, `jobs`,
`pairingKey`, `masterId`, `endpointId`, `keyId`, and optional `allowlist`.

---

## 5. Artifact locations

### Job folder

```
%ProgramData%\AegisSync\Jobs\<runId>\
├── job.json                  # run metadata
├── plan.json                 # the approved plan (copy of the input plan)
├── action-events.jsonl       # append-only state-transition log
├── current-state.json        # snapshot replayed from events
├── logs\                     # reserved for verbose logs
└── reports\
    ├── report.md             # human report
    └── report.json           # structured report
```

`%ProgramData%` typically resolves to `C:\ProgramData`. This is per-machine, not per-user.

### Destination-volume staging area

```
<destination-volume-root>\.AegisSyncStaging\
├── incoming\                 # staged payloads written by master, awaiting endpoint pickup
├── working\                  # reserved
├── failed\                   # reserved (per-action failed payloads land under jobs/failed/)
├── abandoned\                # reserved for Phase 7 cleanup
└── logs\                     # reserved
```

For example, if `--dest` is `H:\Backup\film.mov`, the staging root is `H:\.AegisSyncStaging\`.
This is required to be on the same volume so the endpoint can finalize via a rename rather than a second copy.

### Endpoint jobs folder

```
<endpoint-jobs>\
├── incoming\                 # *.ready.json markers awaiting endpoint pickup
├── working\                  # markers being processed
├── completed\
│   └── <runId>\<actionId>\
│       └── result.json
└── failed\
    └── <runId>\<actionId>\
        ├── failure.json
        └── payload.aegissync-failed   # only present on EndpointHashMismatch
```

For real FIREBIRD↔AEGIS use, this is typically a share on AEGIS like `\\AEGIS\AegisSyncJobs`.

### Orchestrator submit folder

```
%ProgramData%\AegisSync\Submit\
├── <runId>.submit.json       # written atomically by aegissync submit
├── <runId>.processing.json   # claimed by AegisSync.Service --role orchestrator
└── failed-submissions\
    └── <timestamp-safe-id>\
        ├── <runId>.processing.json
        └── failure.json
```

Successful processing removes the `.processing.json` file. Operator-cancelled processing also removes
the claim after the current service run stops; the durable job remains recoverable. Safe/readable
pre-execution failures become normal failed job artifacts. Unsafe or unreadable claims move to
`failed-submissions/` so they do not remain in the active queue.

### Deep verification report folder

```
%ProgramData%\AegisSync\DeepVerification\<runId>\
├── deep-verification.md      # human audit report
└── deep-verification.json    # structured audit report
```

Use `aegissync verify --out <folder>` to choose a different location.

---

## 6. File formats

All artifact formats carry a `schemaVersion` string (currently `"1"`). Readers reject unknown versions.

### Manifest (`*.manifest.jsonl`)

One JSON object per line: `type ∈ { header, file, error, footer }`. See [`scan`](#31-scan) output.

### Plan (`plan.json`)

Indented JSON. See [`plan`](#34-plan) output.

### Diff (`--out` of `compare`)

Indented JSON. See [`compare`](#33-compare) output.

### Deep verification report (`deep-verification.json`)

Indented JSON with `schemaVersion`, run/profile metadata, aggregate summary counts, and one entry
per audited path. Entry statuses are `Matched`, `Mismatched`, `OnlyInLeft`, `OnlyInRight`,
`Unstable`, or `Error`. The Markdown report contains the same information in a human-readable
table.

### Ready marker (`<runId>.<actionId>.ready.json` in `incoming/`)

Indented JSON written via temp + atomic rename.

```json
{
  "schemaVersion": "1",
  "runId": "run-2026-05-18",
  "actionId": "act-0001",
  "operation": "CopyNew",
  "relativePath": "videos/2025/film.mov",
  "stagedPayloadPath": "H:\\.AegisSyncStaging\\incoming\\run-2026-05-18.act-0001.videos_2025_film.mov.aegissync-part",
  "finalDestinationPath": "H:\\Backup\\videos\\2025\\film.mov",
  "expectedSizeBytes": 2097152000,
  "expectedChecksum": "a1b2c3d4…",
  "expectedChecksumAlgorithm": "SHA-256",
  "finalizationMode": "CreateNew",
  "writtenAt": "2026-05-18T…",
  "authorization": {
    "masterId": "master",
    "endpointId": "endpoint",
    "keyId": "default",
    "algorithm": "HMAC-SHA256",
    "signature": "base64-signature..."
  }
}
```

### Endpoint result (`completed/<runId>/<actionId>/result.json`)

```json
{
  "schemaVersion": "1",
  "runId": "run-2026-05-18",
  "actionId": "act-0001",
  "status": "Succeeded",
  "completedAt": "2026-05-18T…",
  "expectedChecksum": "a1b2c3d4…",
  "actualChecksum": "a1b2c3d4…",
  "finalSizeBytes": 2097152000,
  "message": "Finalized."
}
```

### Endpoint failure (`failed/<runId>/<actionId>/failure.json`)

```json
{
  "schemaVersion": "1",
  "runId": "run-2026-05-18",
  "actionId": "act-0001",
  "failureStage": "EndpointHashMismatch",
  "recordedAt": "2026-05-18T…",
  "expectedChecksum": "a1b2c3d4…",
  "actualChecksum": "deadbeef…",
  "expectedSizeBytes": 2097152000,
  "actualSizeBytes": 2097152000,
  "message": "Endpoint-local hash did not match expected.",
  "finalDestinationPath": "H:\\Backup\\videos\\2025\\film.mov"
}
```

`failureStage` is one of: `EndpointHashMismatch`, `EndpointPolicyRejected`,
`EndpointAuthorizationFailed`, `StagedPayloadMissing`, `DestinationPreconditionFailed`,
`MalformedMarker`.

### Submit request (`<runId>.submit.json`)

Written by `aegissync submit` and claimed by the orchestrator service through an atomic rename to
`<runId>.processing.json`.

```json
{
  "schemaVersion": "1",
  "runId": "run-2026-05-18",
  "planPath": "C:\\tmp\\plan.json",
  "endpointJobsFolder": "\\\\AEGIS\\AegisSyncJobs",
  "submittedAt": "2026-05-18T..."
}
```

### Action event log (`action-events.jsonl`)

Append-only, one JSON object per line:

```json
{
  "actionId": "act-0001",
  "timestamp": "2026-05-18T…",
  "fromState": "CopyingToStaging",
  "toState": "CopiedToStaging",
  "message": "Staged 2097152000 bytes; hash=a1b2c3d4…",
  "details": {
    "stagingPath": "H:\\.AegisSyncStaging\\incoming\\…",
    "stagingHash": "a1b2c3d4…",
    "bytes": "2097152000"
  }
}
```

### Current state (`current-state.json`)

Compact per-action snapshot replayed from the event log:

```json
{
  "schemaVersion": "1",
  "runId": "run-2026-05-18",
  "generatedAt": "2026-05-18T…",
  "actions": [
    {
      "actionId": "act-0001",
      "state": "Finalized",
      "lastTransitionAt": "2026-05-18T…",
      "lastMessage": "Endpoint finalized."
    }
  ]
}
```

### Profile (`*.profile.json`)

```json
{
  "schemaVersion": "1",
  "id": "demo",
  "name": "Demo",
  "folderPairs": [
    {
      "id": "pair-1",
      "displayName": "Pair 1",
      "isEnabled": true,
      "leftPath": "C:\\Photos",
      "rightPath": "\\\\AEGIS\\Backup\\Photos",
      "leftEndpointId": null,
      "rightEndpointId": null,
      "syncMode": "OneWayLeftToRight",
      "compareMode": "Checksum",
      "verificationMode": "ModifiedAndNewFilesOnly",
      "deletePolicy": "ReportOnly",
      "conflictPolicy": "LeaveUnresolved"
    }
  ],
  "endpoints": []
}
```

Profile enum values must be valid strings for their fields. Malformed JSON or transport/read
failure is treated as an unreadable request; well-formed JSON with an invalid value such as
`"compareMode": "Checksumm"` is rejected with a field-specific validation error and does not
silently downgrade to a default such as `Fast`.

---

## 7. Recipes

### 7.1 Local one-way sync between two folders on the same machine

```powershell
$tmp = "C:\Temp\AegisDemo"
New-Item -ItemType Directory -Path "$tmp\Left", "$tmp\Right" -Force | Out-Null
# (populate $tmp\Left with files)

aegissync profile new --out "$tmp\demo.profile.json" --id demo `
                     --left "$tmp\Left" --right "$tmp\Right"
aegissync scan "$tmp\Left"  --hash --out "$tmp\left.jsonl"
aegissync scan "$tmp\Right" --hash --out "$tmp\right.jsonl"
aegissync plan --left "$tmp\left.jsonl" --right "$tmp\right.jsonl" `
               --mode oneway-lr --compare checksum --out "$tmp\plan.json"
aegissync preflight --profile "$tmp\demo.profile.json" --plan "$tmp\plan.json"
aegissync execute   --plan "$tmp\plan.json"
# Inspect %ProgramData%\AegisSync\Jobs\<runId>\reports\report.md
```

### 7.2 Staged transfer in one machine, two PowerShell windows

Window A (endpoint, simulating AEGIS):

```powershell
$key = aegissync pairing generate-key
aegissync endpoint run --jobs "D:\AegisDemo\Jobs" --pairing-key $key
```

Window B (orchestrator/master compatibility executor, simulating FIREBIRD):

```powershell
$src = "C:\Source"
aegissync scan "$src"            --hash --out "$env:TEMP\left.jsonl"
aegissync scan "D:\AegisDemo\Dest" --hash --out "$env:TEMP\right.jsonl"
aegissync plan --left "$env:TEMP\left.jsonl" --right "$env:TEMP\right.jsonl" `
               --mode oneway-lr --compare checksum --out "$env:TEMP\plan.json"
aegissync execute --plan "$env:TEMP\plan.json" --mode staged `
                  --endpoint-jobs "D:\AegisDemo\Jobs" `
                  --pairing-key $key
```

Ctrl+C window A when done.

### 7.3 Service-host staged transfer in three or four PowerShell windows

Window A (endpoint host):

```powershell
$key = aegissync pairing generate-key
AegisSync.Service --role endpoint --console `
                  --jobs "D:\AegisDemo\Jobs" `
                  --pairing-key $key
```

Window B (orchestrator host):

```powershell
AegisSync.Service --role orchestrator --console `
                  --submit-folder "D:\AegisDemo\Submit" `
                  --endpoint-jobs "D:\AegisDemo\Jobs" `
                  --pairing-key $key
```

Window C (submit work and inspect status):

```powershell
aegissync submit --plan "$env:TEMP\plan.json" `
                 --submit-folder "D:\AegisDemo\Submit"
aegissync status
```

### 7.4 Real FIREBIRD → AEGIS over SMB

Prerequisites: a share `\\AEGIS\AegisSyncJobs` reachable from FIREBIRD; AEGIS has `aegissync.exe`
installed and the destination folder on a local volume.

On AEGIS:

```powershell
AegisSync.Service --role endpoint --console `
                  --jobs "H:\AegisSyncJobs" `
                  --pairing-key "<shared-secret>"
```

On FIREBIRD, create the plan:

```powershell
aegissync scan "D:\Source"           --hash --out "C:\tmp\left.jsonl"
aegissync scan "\\AEGIS\Backup"      --hash --out "C:\tmp\right.jsonl"
aegissync plan --left "C:\tmp\left.jsonl" --right "C:\tmp\right.jsonl" `
               --mode oneway-lr --compare checksum --out "C:\tmp\plan.json"
```

In a FIREBIRD orchestrator-service window:

```powershell
AegisSync.Service --role orchestrator --console `
                  --submit-folder "C:\ProgramData\AegisSync\Submit" `
                  --endpoint-jobs "\\AEGIS\AegisSyncJobs" `
                  --pairing-key "<shared-secret>"
```

Then submit from another FIREBIRD shell:

```powershell
aegissync submit --plan "C:\tmp\plan.json" `
                 --submit-folder "C:\ProgramData\AegisSync\Submit"
```

Local hashing happens on AEGIS, which is the whole point — large destination files never travel back over the wire for verification.

### 7.5 Single-file manual staging (Phase 4 style)

```powershell
# Stage one file.
aegissync orchestrator stage-file --source "D:\Source\big.mov" `
                                  --dest   "H:\Backup\big.mov" `
                                  --endpoint-jobs "H:\AegisSyncJobs" `
                                  --pairing-key "<shared-secret>"
# (note the printed run-id and action-id)

# Run the endpoint once.
aegissync endpoint process-once --jobs "H:\AegisSyncJobs" `
                                --pairing-key "<shared-secret>"

# Read back the result.
aegissync orchestrator read-result --jobs "H:\AegisSyncJobs" `
                                   --run-id <run-id> --action act-0001
```

### 7.6 Inspect or re-print a job's report

```powershell
aegissync report --job <runId>
aegissync report --job <runId> --format json
```

### 7.7 Verify a destination matches the source without copying

```powershell
aegissync plan --left .\left.jsonl --right .\right.jsonl `
               --mode verify-only --compare checksum --out .\verify.json
aegissync execute --plan .\verify.json
# Every action is a Report; nothing is written.
```

### 7.8 Deep verify every file in a profile

```powershell
aegissync verify --profile .\demo.profile.json --mode deep-all --out C:\Tmp\AegisVerify
```

This hashes every readable file in each enabled folder pair and writes
`deep-verification.md` plus `deep-verification.json`. Exit code `2` means the audit completed and
found at least one mismatch, missing-side file, unstable file, or read/hash error.
