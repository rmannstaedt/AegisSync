# AegisSync Staged Implementation Plan

## 1. Purpose of this document

This plan is a project steering document, not only an engineering construction sequence. After reading any section, the reader should be able to answer:

- What do we have now?
- What can I run?
- What does it prove?
- What is still fake or incomplete?
- What should I verify manually?
- What should the automated tests protect?
- What is the next meaningful user-visible deliverable?

Every phase below uses the same eight-section structure:

1. **Purpose** — what capability the phase adds and why it exists in the overall project.
2. **Engineering work** — projects/classes/components touched, main implementation tasks, and architecture/layering notes.
3. **User-testable deliverable** — what the user can actually run or inspect after the phase, which executable or role is used, and what output should appear.
4. **Manual test procedure** — concrete commands or steps, example folders/files, and the expected visible result.
5. **What this proves** — the specific AegisSync behavior or design assumption validated by the phase.
6. **What is still simulated / not implemented** — anything still fake, local-only, single-file-only, in-process, non-service, or non-WPF.
7. **Automated tests** — which tests should exist, what safety/business rules they protect, kept contract-oriented rather than tied to implementation details.
8. **Exit criteria** — explicit conditions for considering the phase complete.

## 2. Guiding strategy

Build AegisSync in small, deliverable-oriented slices. Each phase produces a buildable, runnable artifact that a user can exercise by hand and that automated tests defend.

Strategy:

1. Stand up the solution layout and test infrastructure (M0).
2. Drive the early engine from `xUnit` tests and `AegisSync.Cli`. The CLI is the early **control surface** for the user. It is not the real UI; the WPF UI arrives later in M8.
3. Reach a local verified one-way sync end-to-end without services or WPF (M1–M3).
4. Introduce destination-volume staging, ready markers, and an endpoint role in-process; then split it across a service host (M4–M6).
5. Add job-level resume across the master/endpoint pair (M7).
6. Add the WPF control surface on top of a working engine (M8).
7. Layer in advanced safety features, deep verification, quarantine, right-to-left, and finally two-way synchronization (hardening phases).

The first stable release targets verified one-way synchronization. Two-way synchronization is later and requires stored baseline state.

## 3. Plan principles

- One slice at a time. Each slice is buildable, tested, and exercisable before the next starts.
- Every Application abstraction has at least one Infrastructure implementation and one in-memory fake used by tests.
- xUnit tests grow alongside production code from M0; the CLI grows alongside from M1.
- Safety invariants from `docs/AegisSync-SafetyRequirements.md` are encoded as tests as soon as the code they protect exists.
- Service hosting (separate processes, IPC, WPF) only appears after the engine works end-to-end in-process.
- Cross-cutting decisions (MVVM helper, CLI parser, control-channel transport) are deferred to the phase that needs them (see section 14).
- The plan distinguishes internal engineering milestones, user-testable deliverables, automated-test gates, manual-test gates, and later production-hardening work (see section 13).

## 4. Terminology

- **CLI control surface** — `AegisSync.Cli` acts as the user-facing control surface before the WPF UI exists. It is not the real UI.
- **Master role / master service** — the FIREBIRD-side role that owns durable approved jobs, transfer execution, source hashing, ready-marker submission, and job-state coordination. Early phases may run this in-process as a class; later phases run it as a separate service-host process.
- **Endpoint role / endpoint service** — the AEGIS-side role that watches job/staging folders, accepts work only from a trusted/paired master, hashes staged payloads locally, finalizes verified payloads, handles failed payloads, and writes result artifacts. Optional path restrictions may exist for restricted deployments, but broad trusted-pair backup scenarios must not require enumerating destination drives.
- The term **SlaveService** is not used. The receiver-side role is always called the **endpoint role** or **endpoint service**.
- **In-process** vs **hosted** — "in-process" means a plain class instantiated inside a single executable (CLI or test). "Hosted" means running inside the `AegisSync.Service` process via `Microsoft.Extensions.Hosting`.

## 5. Architectural principles preserved

- `AegisSync.Domain` has no dependencies on other solution projects.
- `AegisSync.Application` depends only on `AegisSync.Domain`.
- `AegisSync.Infrastructure` implements Application abstractions and depends on Application + Domain only.
- `AegisSync.Cli`, `AegisSync.Service`, and `AegisSync.Presentation.Wpf` are composition/host layers. They reference Application + Infrastructure as needed.
- `AegisSync.Presentation` contains ViewModels and presentation state and has **no WPF dependencies**. It targets `net10.0` and is unit-testable on any platform.
- `AegisSync.Presentation.Wpf` contains WPF views, App.xaml, WPF-specific mechanics, and the composition root for the WPF executable.
- The WPF UI is a control surface. It does not perform long-running file transfer, hashing, verification, finalization, or resume work.
- The FIREBIRD master service owns durable jobs and performs transfer execution.
- The AEGIS endpoint service verifies staged files locally and finalizes them into destination paths.
- The endpoint service must not execute arbitrary commands.
- The endpoint service must authenticate/authorize its paired master before accepting work. Destination path restrictions are optional deployment policy, not a mandatory safety boundary for trusted-pair mode.
- Job-level resume is required. Partial-file resume is not required initially; interrupted individual file transfers may be redone from the beginning.
- The plan stays focused on verified one-way synchronization first. Two-way synchronization comes later and requires baseline state.

## 6. Safety principles preserved

- No silent deletion.
- Destructive operations are allowed only when the selected sync/copy policy produces explicit
  planned actions and the user or automation policy accepts that plan.
- No arbitrary remote execution.
- Authoritative side is never modified in one-way sync.
- Copy completion alone is not proof of success.
- Checksums prove copied content.
- Destination files are staged first.
- Endpoint finalization happens only after destination-local checksum verification.
- Ready markers prevent hashing incomplete staged payloads.
- Suspicious high-volume change batches must be blocked or escalated before execution so AegisSync
  does not blindly propagate ransomware-style damage.
- Every run leaves inspectable artifacts: manifests, plans, action event logs, result files, and reports.
- File formats stay boring and inspectable: JSON, JSONL, Markdown, HTML where appropriate.

## 7. Project structure

Physical layout under the repository root:

```text
AegisSync/
  AegisSync.slnx
  Directory.Build.props
  README.md
  AGENTS.md
  docs/
  .ai/

  src/
    AegisSync.Domain/                 net10.0
    AegisSync.Application/            net10.0
    AegisSync.Infrastructure/         net10.0
    AegisSync.Cli/                    net10.0           (console executable, early control surface)
    AegisSync.Service/                net10.0           (console-runnable service host; master + endpoint roles)
    AegisSync.Service.Endpoint/       net10.0           (Visual Studio endpoint launch convenience)
    AegisSync.Presentation/           net10.0           (ViewModels, presentation state, no WPF deps)
    AegisSync.Presentation.Wpf/       net10.0-windows   (WPF executable and composition root)

  tests/
    AegisSync.Domain.Tests/           xUnit
    AegisSync.Application.Tests/      xUnit
    AegisSync.Infrastructure.Tests/   xUnit
    AegisSync.Presentation.Tests/     xUnit   (added in M8)
    AegisSync.Presentation.Wpf.Tests/ xUnit   (WPF smoke automation, opt-in)
    AegisSync.Service.Tests/          xUnit   (added when master/endpoint hosting behavior becomes non-trivial, around M7)
    AegisSync.Cli.Tests/              xUnit
```

## 8. Deliverable roadmap at a glance

| Phase | Milestone label             | What the user can do                                 | Executable / role                                  | Real, simulated, or absent        |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  0    | Project skeleton            | Build the solution and run the test suite            | none                                               | No AegisSync feature yet          |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  1    | File inspection & manifest  | Inspect a single file; scan a folder; produce a      | CLI                                                | Local only                        |
|       |                             | JSONL metadata + hash manifest                       |                                                    |                                   |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  2    | Compare & plan              | Diff two manifests; produce a reviewable one-way     | CLI                                                | No file copy yet                  |
|       |                             | left-to-right JSON plan                              |                                                    |                                   |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  3    | Local verified copy         | Execute an approved plan; copy + verify by checksum; | CLI (in-process executor)                          | No staging, no endpoint, no       |
|       |                             | produce Markdown + JSON reports                      |                                                    | service host, no WPF              |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  4    | Single-file staged endpoint | Master-CLI copies one file into staging and writes a | CLI (master-role and endpoint-role                 | One physical machine simulating   |
|       | verification                | ready marker; endpoint-CLI verifies and finalizes    |    subcommands, in-process)                        | FIREBIRD/AEGIS via separate       |
|       |                             | (or fails) and writes a result file; master reads    |                                                    | folders; one file per invocation  |
|       |                             | the result                                           |                                                    |                                   |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  5    | Multi-file staged transfer  | Same staged workflow for a whole plan; per-action    | CLI (in-process)                                   | Still one physical machine;       |
|       |                             | event log; report shows successes, failures,         |                                                    | still no service-host process     |
|       |                             | verification results                                 |                                                    | still no service-host process     |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  6    | Service-host master and     | Run master and endpoint as separate console-runnable | `AegisSync.Service --role master/--role endpoint`  | Still no WPF; usually one machine |
|       | endpoint                    | service-host processes pointing at shared folders    |                                                    | for smoke; resume not yet wired   |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  7    | Job-level resume            | Kill a service mid-job; restart; the job resumes,    | `AegisSync.Service` (master + endpoint)            | Still no WPF                      |
|       |                             | completed actions are not repeated, interrupted      |                                                    |                                   |
|       |                             | transfers redo from the beginning                    |                                                    |                                   |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  8    | WPF control surface         | Create named jobs, run compare, review the plan,     | `AegisSync.Presentation.Wpf` + `AegisSync.Service` | Production hardening still        |
|       |                             | submit for execution, monitor progress, open reports |                                                    | ongoing                           |
|       |                             | — all from a WPF window                              |                                                    |                                   |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|
|  9+   | Hardening                   | Deep verify all files, live progress/ETA,            | various                                            | Each phase explicitly scoped      |
|       |                             | right-to-left, baseline-state two-way sync,          |                                                    |                                   |
|       |                             | bounded concurrent execution, quarantine policy,     |                                                    |                                   |
|       |                             | operational hardening                                |                                                    |                                   |
|-------|-----------------------------|------------------------------------------------------|----------------------------------------------------|-----------------------------------|

### Current implementation status snapshot

This table is a current status overlay on the staged plan; it does not change the original phase
ordering. When the worktree is dirty, the current worktree and `.ai/context/HANDOFF.md` supersede
any earlier status snapshot.

| Phase | Status | Verified implemented | Still outstanding |
|-------|--------|----------------------|-------------------|
| 0 | Implemented | Solution skeleton, `Directory.Build.props`, `AegisSync.slnx`, Domain test bootstrap. | None for this phase. |
| 1 | Implemented | `scan`, `inspect-file`, JSONL manifests, streaming SHA-256 hashing, scan progress/error records. | None for this phase. |
| 2 | Implemented | Fast/checksum compare, one-way left-to-right plan generation, immutable JSON plans, no filesize-only mode. | None for this phase. |
| 3 | Implemented | Profiles, preflight, durable job store/event log, local verified execution, Markdown/JSON reports. | None for this phase. |
| 4 | Implemented | Single-file staged payloads, ready markers, endpoint processing, endpoint result artifacts. Later hardening added signed ready markers and optional restricted-path policy. | None for this phase. |
| 5 | Implemented | Whole-plan staged execution, endpoint drain loop, per-action events, verification/failure report fields. | None for this phase. |
| 6 | Implemented | `AegisSync.Service` master/endpoint roles, file-based submit queue, `submit`, `status`, console-host smoke coverage. | Windows-service installation remains Phase 14. |
| 7 | Implemented | Job-level resume, master recovery/reconciliation, endpoint recovery/abandoned records, abandoned CLI inspection. | Master-side stale staged payload reaper is deferred until the reverse-direction staging model in Phase 11. |
| 8 | Implemented | WPF shell, Presentation ViewModels, loopback HTTP control channel, jobs/reports/job-definitions pages, pause/resume/cancel. | Production deployment polish remains Phase 14. |
| 8.1 | Implemented | Wizard scan/plan/preflight/profile-backed definition endpoints and WPF wizard/definition editing integration. | Older synchronous endpoints remain for compatibility. |
| 8.5 | Implemented for the current product surface | Durable wizard tasks, startup cleanup, task cancellation/status, multi-pair serial review, per-file approval, grouped submission, retained task inspection, required named jobs, and rerun-from-previous-job loading. Follow-up hardening added safe task IDs and service-lifetime task draining. | The serial folder-pair review flow is intentionally superseded by the combined folder-structured review workspace in Phase 8.7. Long-term scratch/report retention remains Phase 14. |
| 8.6 | Implemented for the current product surface | HMAC ready-marker trust, optional restricted-path mode, pairing status in UI health, suspicious overwrite/new-extension guards across CLI submit, CLI execute, HTTP submit, and service submission, plus explicit WPF-reviewed safety approval for legitimate suspicious batches. | Delete-wave detection awaits explicit delete actions; scheduled-job-specific guard tests await a scheduler surface. |
| 8.7 | Implemented for the current product surface | Combined run-level review across all prepared folder pairs; Grouped by Folder and Folder tree modes; detached large review window; action filters/search; explicit missing-side markers; explanatory hover text; keyboard navigation; selected-row details; final run summary; and one Run action for the reviewed combined plan. | Advanced polish only: click-to-drill folder summary rows, column customization, pinned/richer hover cards, and future action categories as Phases 10-13 add them. |
| 9 | Implemented | Deep verification service, `aegissync verify --profile ... --mode deep-all`, WPF profile action backed by durable master-service wizard tasks, Markdown/JSON deep-audit reports, focused tests, and an opt-in large-sample performance-posture test. | No automatic remediation; repair planning remains a later phase. |
| 9.1 | Implemented for the current product surface | Live copy and endpoint-verification byte sampling, UI-neutral progress snapshots, copy/verify bytes, current and one-minute copy/verify MB/s, cautious structured ETA with confidence/ranges, paused ETA display, WPF execution display, and focused tests. | Historical performance storage, size buckets, anomaly detection, benchmark commands, and deeper report-level performance summaries remain later refinements. |
| 9.2 | Partially started | Existing preflight has basic path/access/writability checks, an estimated free-space check where calculable, and now probes the nearest existing parent/root when the destination folder does not exist. | Add the hard destination-space preflight gate with per-volume peak-space accounting, a minimum 1 MB post-step free-space buffer, and execution ordering that can use only explicit approved space-releasing actions. |
| 9.3 | Outstanding | The current master executor processes approved staged actions sequentially and waits for endpoint verification/finalization before starting the next copy. | Add bounded concurrent staged execution so the master can copy later files while the endpoint verifies/finalizes earlier files, with safe pause/cancel/resume, peak-space-aware scheduling, and pipelined ETA. |
| 10 | Outstanding | Only preparatory policy enums exist. | Quarantine execution, rename-incoming execution, CLI/WPF controls, reports, and tests. |
| 11 | Outstanding | `SyncMode.OneWayRightToLeft` exists as a schema value, and unsupported modes are rejected. | Right-to-left planner/executors, CLI/WPF option, reverse-direction staged support, and tests. |
| 12 | Outstanding | No durable baseline implementation found. | Baseline schema/store, init/show/update flows, CLI/WPF surface, and tests. |
| 13 | Outstanding | `SyncMode.TwoWay`, `ConflictPolicy`, and approval-direction values exist as forward-compatible schema hooks. | Two-way planner/executor, conflict records/resolution UI, baseline use, reports, and tests. |
| 14 | Outstanding with partial prerequisites | Console service host, pairing-key helpers, launch profiles, WPF report list/open commands, and some cleanup primitives exist. | Windows-service installation, generated endpoint setup/pairing bundles, ACL/service-account hardening, throttling/low-priority IO, retention policy, report-history polish, installer/bootstrap tests. |

## 9. Three large milestones (mapped to phases)

1. **Local verified one-way sync** — Phases 0–3. No services, no WPF, no network. Driven by tests and the CLI.
2. **Staged transfer with master and endpoint roles** — Phases 4–7. In-process first; then split across two service-host processes; then resumable.
3. **WPF on top of a working engine** — Phase 8, 8.1, 8.5, 8.6, and 8.7. Control channel, ViewModels, WPF executable, end-to-end UI run, durable wizard tasks, grouped review/submission, endpoint trust hardening, suspicious-plan guards, and the combined folder-structured sync-plan review workspace.

Phase 8.7 and Phase 9.1 are implemented for the current product surface.
The remaining Phase 9.2 work, Phase 9.3, and Phases 10+ are still outstanding advanced features and
hardening, with a few forward-compatible schema hooks already present.

Recent safety/code-review hardening after Phase 9.1:

- Staged execution proves the reviewed plan checksum before copy/finalization and fails the job on
  source drift or plan checksum mismatch.
- Invalid plan action `approval` values and invalid profile enum values fail closed.
- `JobStatus.Failed` is a real terminal lifecycle state for automatic safety/action failures;
  user-chosen `Ignore` actions do not make a job failed.
- Case-only name conflicts are plan-level `Report` actions with `ActionReason.NameConflict` and
  `Approval = Ignore`, so the review surface shows a grey skip marker instead of crashing or
  silently choosing one path.
- Failed file-based submissions now become either a normal failed job artifact or a
  `failed-submissions/<timestamp-safe-id>/failure.json` record, rather than lingering forever as an
  active `.processing.json` claim.
- `FileSystemReader` streams files and subdirectories from live enumerators instead of materializing
  each directory level before yielding entries.
- CLI `execute` persists `job.json` as `Running` and then as the terminal outcome.

### Current outstanding action order

The implementation plan review on 2026-05-31 leaves the following major outstanding actions:

1. Keep the deferred Phase 8.6 safety follow-ups queued until their prerequisite product surfaces
   exist: delete-wave detection and scheduled-job guard coverage.
2. Implement Phase 9.2 destination-space preflight safety: block runs that cannot leave at least
   a 1 MB free-space buffer on each affected destination volume throughout the scheduled run; use
   only explicit approved deletes or shrinking replacements as space-releasing inputs; and keep the
   scheduling policy in Application/master-service code.
3. Implement Phase 9.3 bounded concurrent staged execution: allow master copy work, endpoint
   verification, and finalization to overlap within a peak-space-aware in-flight limit; keep
   pause/cancel/resume deterministic; and switch ETA to the pipelined model from
   `docs/AegisSync-Performance-Evaluation-Design.md`.
4. Implement Phase 10 quarantine and rename-incoming execution paths, CLI/WPF controls, reports,
   and tests.
5. Implement Phase 11 one-way right-to-left planning and execution.
6. Implement Phase 12 durable baseline state for future two-way sync.
7. Implement Phase 13 two-way planning, conflict review, execution, and reports.
8. Complete Phase 14 operational hardening: Windows-service installation, generated endpoint
   pairing/setup bundles, ACL/service-account hardening, throttling, retention, and report-history
   polish.

---

# Phases

---

## Phase 0 — Project skeleton (M0)

### Purpose

Establish the solution layout, build, and test rhythm. No AegisSync behavior yet — this is the internal engineering gate that lets every later phase reliably build and test.

### Engineering work

- `Directory.Build.props` with `Nullable=enable`, `ImplicitUsings=enable`, `LangVersion=latest`; each project sets its own `TargetFramework`.
- Remove the placeholder root project. The future WPF executable is `src/AegisSync.Presentation.Wpf` and is built in Phase 8.
- Create `src/AegisSync.Domain/AegisSync.Domain.csproj` (`net10.0`, class library) with a trivial public type so the assembly compiles.
- Create `tests/AegisSync.Domain.Tests/AegisSync.Domain.Tests.csproj` (xUnit, `net10.0`) with one passing trivial test.
- Update `AegisSync.slnx` to reference both new projects.

Architectural note: Domain has zero references to any other solution project.

### User-testable deliverable

A green build and a green test run. There is no runnable AegisSync feature.

### Manual test procedure

```powershell
dotnet build AegisSync.slnx
dotnet test  AegisSync.slnx
```

Expected: both commands exit `0`. The test run shows one passing test.

### What this proves

The repository is buildable on Windows with .NET 10. The xUnit harness works. The dependency direction Domain → (nothing else) is respected from day one.

### What is still simulated / not implemented

Everything. There is no scanning, hashing, comparing, planning, executing, staging, endpoint, service host, or UI.

### Automated tests

- `tests/AegisSync.Domain.Tests`: one trivial passing test (`BootstrapTest`).

### Exit criteria

`dotnet build AegisSync.slnx` and `dotnet test AegisSync.slnx` both succeed in a clean clone.

---

## Phase 1 — File inspection and manifest (M1)

### Purpose

Give the user the first manually inspectable artifact: a JSONL manifest of a folder that records relative path, size, last-modified timestamp, and (optionally) SHA-256 hash per file.
Also give a single-file inspection command for quick spot checks.

### Engineering work

Domain (`AegisSync.Domain`):

- `RelativeFilePath` value object: slash normalization, traversal rejection, case-insensitive equality semantics suitable for Windows.
- Enums: `SyncMode`, `CompareMode`, `VerificationMode`, `DeletePolicy`, `ConflictPolicy`.
- Aggregates: `FolderPair`, `EndpointDefinition`, `SyncProfile`.
- Manifest records: `ManifestHeader`, `ManifestFileEntry`, `ManifestErrorEntry`, `ManifestFooter`, `FileStatus` enum.

Application (`AegisSync.Application`):

- Ports: `IFileSystemReader`, `IHashCalculator`, `IClock`, `IManifestWriter`, `IManifestReader`.
- `ScanService` orchestrating reader + hash + writer with a `ScanRequest` (root path, output path, optional hashing flag).
- `ManifestValidator` for case-only collision detection (returns unsafe collisions).

Infrastructure (`AegisSync.Infrastructure`):

- `FileSystemReader` — streaming, cancellable directory enumeration capturing relative path, size, last-modified UTC.
- `JsonlManifestWriter` — progressive flush after each record.
- `JsonlManifestReader` — round-trip read.
- `SystemClock`.
- `StreamingSha256HashCalculator` using `IncrementalHash`; async; cancellable; large buffers. Captures size and mtime before and after read; emits `Unstable` status when they differ.

CLI (`AegisSync.Cli`):

- Composition root wires Application and Infrastructure.
- CLI parser decision spike (default suggestion: `System.CommandLine`).
- `aegissync scan <folder> --out <file.jsonl> [--hash]`.
- `aegissync inspect-file <path>` — prints path, size, modified timestamp, and SHA-256.

Architectural notes:

- The CLI is a composition host; it may reference Infrastructure to wire dependencies.
- Application never references Infrastructure types directly.
- Hashing is implemented behind `IHashCalculator`; tests can substitute a deterministic fake.

### User-testable deliverable

Two CLI commands:

- `aegissync inspect-file <path>` — single-file inspection report.
- `aegissync scan <folder> --out <file.jsonl> [--hash]` — folder scan that writes a JSONL manifest.

The JSONL file is the first durable, manually inspectable artifact.

### Manual test procedure

```powershell
aegissync inspect-file "D:\AegisSyncTest\Source\file.txt"

aegissync scan "D:\AegisSyncTest\Source" --out "D:\AegisSyncTest\source.manifest.jsonl"

aegissync scan "D:\AegisSyncTest\Source" --hash `
                                          --out "D:\AegisSyncTest\source.manifest.jsonl"
```

Expected:

- `inspect-file` prints the absolute path, size in bytes, modified UTC timestamp, and a 64-character SHA-256 hex string.
- `scan` (without `--hash`) writes one JSON object per line, ending with a footer record. Each file entry has `relativePath`, `size`, `modifiedUtc`. No `sha256` field.
- `scan --hash` includes `sha256` on every successfully-read file entry. Files that changed during reading have `status: "Unstable"` and no trusted checksum.
- Re-running scan on the same tree produces identical manifests (modulo header timestamp).

### What this proves

- Domain primitives (`RelativeFilePath`, manifest records) are correct.
- Streaming SHA-256 works and is deterministic.
- Changed-during-read invalidates trust (`SR-FILE-003`).
- The control surface is wired and the dependency direction holds.

### What is still simulated / not implemented

- No comparison, no plan, no copy, no staging, no endpoint, no service host, no WPF.
- No profile storage yet; the user passes paths directly.
- No preflight.
- The CLI is the only control surface; there is deliberately no UI.

### Automated tests

- `AegisSync.Domain.Tests`:
  - `RelativeFilePath` invariants: slash normalization, traversal rejection (`..`, absolute roots, drive letters), equality and hash-code semantics (case-insensitive on Windows).
  - Manifest records: round-trip identity for header/file/error/footer, defaults, enum invariants.
- `AegisSync.Application.Tests`:
  - `ScanService` driven through in-memory fakes: with and without hashing; folder tree with subdirectories; cancellation; per-file error capture.
  - `ManifestValidator`: case-only collision detection rejects pairs like `Foo.txt`/`foo.txt`.
- `AegisSync.Infrastructure.Tests`:
  - `FileSystemReader` against a `TempDirectory` fixture: relative paths, sizes, mtimes, empty folders, deep nesting.
  - `JsonlManifestWriter` + `JsonlManifestReader`: progressive flush, round-trip identity.
  - `StreamingSha256HashCalculator`: deterministic hash for known bytes; cancellation; size/mtime drift produces `Unstable`.

Tests are contract-oriented: invariants, rejection rules, normalization, and equality/hash semantics. They do not pin call order or internal field layout.

### Exit criteria

- `aegissync inspect-file` and `aegissync scan [--hash]` work on real folder trees.
- The CLI manifest matches the unit-tested writer for the same inputs.
- All listed tests pass.

---

## Phase 2 — Compare and plan (M2)

### Purpose

Turn two manifests into a structured diff and then into a reviewable one-way left-to-right JSON plan. No file copy yet; the plan is a first-class artifact.

### Engineering work

Application:

- Diff result types: `OnlyInLeft`, `OnlyInRight`, `Different`, `Same`, `Unstable`.
- `FastComparer` (relative path + size + modified timestamp). Filesize-only mode is explicitly absent and tested as such.
- `ChecksumComparer` (relative path + size + checksum).
- `OneWayLeftToRightPlanGenerator` for `VerifyOnly` and `OneWayLeftToRight`. Right-only files become `Report` actions; the authoritative side is never targeted; no delete actions are emitted by default.
- Plan domain types: `SyncAction`, `ActionReason`, `SyncPlan` (immutable).

Infrastructure:

- Versioned JSON plan persistence (`schemaVersion` field on the plan document).

CLI:

- `aegissync compare --left a.jsonl --right b.jsonl --mode fast|checksum [--out diff.json]`.
- `aegissync plan --left a.jsonl --right b.jsonl --mode oneway-lr --out plan.json`.

Architectural notes:

- All comparison and planning logic lives in Application; Infrastructure only handles JSON persistence.
- The plan is immutable once generated; later editing in the UI will produce a new plan revision.

### User-testable deliverable

Two new CLI commands:

- `aegissync compare` — emits a structured diff.
- `aegissync plan` — writes a reviewable JSON plan to disk.

### Manual test procedure

```powershell
aegissync scan "D:\AegisSyncTest\Left"  --hash --out left.manifest.jsonl
aegissync scan "D:\AegisSyncTest\Right" --hash --out right.manifest.jsonl

aegissync compare --left left.manifest.jsonl `
                  --right right.manifest.jsonl `
                  --mode fast

aegissync plan --left left.manifest.jsonl `
               --right right.manifest.jsonl `
               --mode oneway-lr `
               --out plan.json
```

Set up a small fixture, e.g.:

```
D:\AegisSyncTest\Left\a.txt        (present, modified yesterday)
D:\AegisSyncTest\Left\b.txt        (present)
D:\AegisSyncTest\Right\a.txt       (present, modified last week — different)
D:\AegisSyncTest\Right\c.txt       (present, not in Left)
```

Expected `plan.json` contents:

- `a.txt` → action `CopyOverwrite` (reason: `Different`).
- `b.txt` → action `CopyNew` (reason: `OnlyInLeft`).
- `c.txt` → action `Report` (reason: `OnlyInRight`). No delete action.
- Plan has a `schemaVersion`, a `runIdCandidate`, and the source/destination roots.

### What this proves

- Compare modes work without a filesize-only escape hatch (`BR-COMPARE-002`).
- Plans are reviewable JSON, not implicit behavior.
- The authoritative side is never targeted in one-way sync (`BR-ONEWAY-004`).
- No deletion actions appear by default (`BR-DELETE-001`).
- Right-only files become `Report` actions (`BR-ONEWAY-003`).

### What is still simulated / not implemented

- No execution yet — the plan is not run.
- No durable job state, no event log, no reports.
- No profile storage; arguments are still passed directly.
- Right-to-left and two-way modes are absent (later phases).

### Automated tests

- `AegisSync.Application.Tests`:
  - `FastComparer`: detects `OnlyInLeft`, `OnlyInRight`, `Different`, `Same` for representative inputs.
  - `ChecksumComparer`: identical size, different checksum → `Different`; identical checksum, different size → safety error.
  - Explicit test: no filesize-only mode is reachable (`BR-COMPARE-002`).
  - `OneWayLeftToRightPlanGenerator`: covers `BR-PLAN-001..004`, `BR-ONEWAY-001..004`, `BR-DELETE-001`. Contract-oriented assertions on the action set, not internal call order.
- `AegisSync.Infrastructure.Tests`:
  - Plan JSON round-trip (write → read → equal) with `schemaVersion`.

### Exit criteria

- `aegissync compare` and `aegissync plan` produce expected outputs on the fixture above.
- All listed tests pass.
- Plans on disk are valid JSON that round-trips losslessly.

---

## Phase 3 — Local verified copy with reports (M3)

### Purpose

Run an approved plan end-to-end against two local folders with all safety properties intact, leave durable job state, and emit Markdown + JSON reports.
This is the **first practical milestone**: a local verified one-way sync without UI, services, or network.

Profile storage, preflight, and durable job state are bundled into this phase because they are required for a real end-to-end run that produces inspectable artifacts.

### Engineering work

Application + Infrastructure:

- **Profile storage**
  - JSON profile schema with `schemaVersion`.
  - `IProfileRepository` (Application) and a JSON implementation (Infrastructure).
  - Validation: paths exist; no nested left-inside-right or right-inside-left; no duplicate folder-pair IDs.
- **Preflight**
  - `PreflightService` with severities `Error`, `Warning`, `Info`. Checks path existence/accessibility, unsafe nesting, writable job/report directories, and a free-space estimate where calculable.
  - Endpoint availability checks are stubbed; the real check arrives in Phase 6.
- **Durable job state**
  - Job folder layout under `%ProgramData%\AegisSync\Jobs\<runId>\` with `job.json`, `plan.json`, `action-events.jsonl`, `current-state.json`, `logs/`, `reports/`.
  - Append-only `IActionEventLog` writer and reader.
  - `IJobStore` for create/load/list and current-state reconstruction by replaying events.
- **Local in-process executor**
  - `LocalSyncExecutor` runs an approved plan against two local folders.
  - Safe copy strategy: write to a per-action staging file on the destination volume, hash while writing, atomic rename to the final path. (No endpoint role yet; this is local-only.)
  - Pre-action source revalidation (size + mtime); skip and record on drift (`SR-FILE-003`).
  - Per-action error capture; the run continues unless structurally blocked (`SR-FILE-005`).
  - Post-copy SHA-256 verification of created/modified files by default (`SR-VERIFY-002`).
- **Reports v1**
  - Application report model with run-level summary and per-action detail.
  - Markdown report writer (Infrastructure).
  - JSON report writer (Infrastructure).

CLI:

- `aegissync profile new|show|validate`.
- `aegissync preflight --profile <profile.json>`.
- `aegissync execute --plan plan.json`.
- `aegissync report --job <runId>`.

Architectural notes:

- The executor lives in Application and orchestrates Infrastructure adapters through ports.
- Job folders are the durable interface between phases; Phases 4–7 build on this layout.

### User-testable deliverable

The user can:

- Create and validate a profile.
- Run preflight on it.
- Generate a plan (Phase 2) and execute it.
- Inspect a real job folder with append-only events, a current-state snapshot, and Markdown + JSON reports.

All from the CLI control surface. No services, no WPF.

### Manual test procedure

```powershell
aegissync profile new   --out "D:\AegisSyncTest\demo.profile.json"
aegissync profile validate --profile "D:\AegisSyncTest\demo.profile.json"
aegissync preflight     --profile "D:\AegisSyncTest\demo.profile.json"

aegissync scan "D:\AegisSyncTest\Left"  --hash --out left.manifest.jsonl
aegissync scan "D:\AegisSyncTest\Right" --hash --out right.manifest.jsonl
aegissync plan --left left.manifest.jsonl `
               --right right.manifest.jsonl `
               --mode oneway-lr `
               --out plan.json

aegissync execute --plan plan.json
aegissync report --job <runId>
```

Expected:

- Preflight prints structured `Error`/`Warning`/`Info` lines. With a valid profile, no `Error` rows appear.
- `execute` copies missing/changed files, verifies each by SHA-256, and writes events as it goes.
- After the run, `%ProgramData%\AegisSync\Jobs\<runId>\` contains:
  - `job.json` (run metadata, profile reference).
  - `plan.json` (the approved plan).
  - `action-events.jsonl` (append-only, one event per state transition).
  - `current-state.json` (compact snapshot).
  - `reports/report.md` and `reports/report.json` listing planned/executed/skipped/failed/verified counts and per-action details.
- The right side reflects copied files. The left side is byte-for-byte unchanged.
- Re-running `execute` on the same plan against an already-synced state is a no-op verified run.

### What this proves

Local engine performs the full chain:

```text
scan → compare → plan → preflight → execute → verify → report
```

with `SR-FILE-001..006` (preserve authoritative side, no silent deletion, source-change invalidation, no direct blind overwrite, per-file error capture, explicit destructive operations)
and `SR-VERIFY-001..002` (copy completion is not verification; default checksum verification) honored end-to-end.

### What is still simulated / not implemented

- No destination-volume staging discipline yet beyond the per-action staging file used by `LocalSyncExecutor`. The full master/endpoint **ready marker** protocol is the next phase.
- No endpoint role. No allowlists. No failed-payload structured area. No endpoint result files.
- No service-host process; the executor runs in-process inside the CLI.
- No WPF.
- Profile editing happens via direct JSON; no editor UI yet.
- No job-level resume; if the CLI crashes mid-run, the state is recoverable manually but not yet auto-resumed (resume is Phase 7).

### Automated tests

- `AegisSync.Application.Tests`:
  - `LocalSyncExecutor` end-to-end on in-memory fakes: planned actions are executed; per-action results match plan; verification mismatch surfaces correctly.
  - Source-drift mid-action skips with an error event (`SR-FILE-003`).
  - Per-action error containment: one failed action does not stop the run (`SR-FILE-005`).
  - `PreflightService`: each failure category produces the documented severity.
  - `IProfileRepository` validation: nested left-inside-right, duplicate folder-pair IDs, non-existent roots.
  - `IJobStore` / event-log replay: round-trip reconstruction of `current-state.json` from events.
- `AegisSync.Infrastructure.Tests`:
  - Real-filesystem end-to-end (`scan → plan → execute → verify`) on a `TempDirectory` fixture.
  - Markdown and JSON report writers: counts in the report agree with the executor's terminal state.
  - Atomic rename: an interrupted copy leaves only the staging file, never a partially-written final file.

Tests stay contract-oriented: they assert observable artifacts (job folder contents, event log entries, report counts) rather than internal call order.

### Exit criteria

- `aegissync execute` produces a job folder with all listed artifacts.
- Reports show planned/executed/skipped/failed/verified counts that agree with the event log.
- All `SR-FILE-*` and `SR-VERIFY-*` tests covering this phase pass.

---

## Phase 4 — Single-file staged endpoint verification (M4)

### Purpose

Introduce the essential staged-transfer protocol — destination-volume staging, ready markers, endpoint-local verification, endpoint finalization, structured failed-payload handling,
and result artifacts — for **one file at a time**. This phase establishes the protocol before scaling it up in Phase 5.

### Engineering work

Application + Infrastructure:

- Staging root configuration. Layout per destination volume: `.AegisSyncStaging\{incoming,working,failed,abandoned,logs}`.
- Staged payload name generator: `<runId>.<actionId>.<sanitized>.aegissync-part` (`SR-STAGE-002`, `SR-STAGE-003`). The reserved suffix is mandatory so the protocol cannot collide with real user files ending in `.part`.
- Ready marker schema (run id, action id, operation, source/destination paths, expected source hash and size, finalization policy).
- Ready marker writer: write `*.tmp`, then atomic rename to `*.ready.json` (`SR-STAGE-005`, `SR-STAGE-006`).
- Ready marker reader and validator.
- `IEndpointService` (Application): claim a marker, apply the endpoint's authorization/path policy,
  hash the staged payload locally, finalize on success, move to the failed area on mismatch, write a
  result file.
- Current restricted-root path check: rejected before destination I/O. Phase 8.6 replaces mandatory
  allowlists with trusted-pair authorization plus optional restricted-path policy (`SR-ENDPOINT-002`).
- Failed area writer: `failed/<runId>/<actionId>/{payload.aegissync-failed, failure.json}` (`SR-STAGE-007`).
- Completed result writer: `completed/<runId>/<actionId>/result.json`.
- Master-side helper that, given a single source file and an endpoint job folder, writes the staged payload and the ready marker, computing the source hash while streaming bytes.

CLI:

- `aegissync master stage-file --source <path> --dest <path> --endpoint-jobs <folder> --pairing-key <key>` — master-role command that writes one staged payload plus its signed ready marker.
- `aegissync endpoint process-once --jobs <folder> --pairing-key <key> [--allowlist <roots...>]` — endpoint-role command that processes one waiting marker; `--allowlist` enables optional restricted-root mode.
- `aegissync master read-result --jobs <folder> --action <actionId>` — master-role command that reads the endpoint result and prints success/failure.

Architectural notes:

- Master role and endpoint role are exposed as separate CLI subcommands so they can be exercised independently and observed.
- The endpoint role accepts only a small, fixed operation set; there is no remote-command surface (`SR-ENDPOINT-001`).
- All artifacts are ordinary files in shared folders. No custom RPC.

### User-testable deliverable

A real ready-marker round-trip on the user's machine, exercised by hand:

1. Master-CLI copies one file into a `.AegisSyncStaging\incoming` directory and writes a ready marker.
2. Endpoint-CLI claims the marker, hashes the staged payload locally, and either finalizes the file at the destination or moves it to the failed area.
3. Master-CLI reads the result file and prints `succeeded` or `failed`.

This may run on a single physical machine using two folders that simulate FIREBIRD and AEGIS roles.

### Manual test procedure

Set up:

```
D:\AegisSyncTest\Firebird\Source\film.mov                    (any moderately large file)
H:\AegisSyncTest\Aegis\Dest\                                  (the final destination root)
H:\AegisSyncTest\Aegis\.AegisSyncStaging\                     (destination-volume staging)
H:\AegisSyncTest\Aegis\AegisSyncJobs\                         (shared job-folder protocol)
```

Success case:

```powershell
# 1. Master writes staged payload + ready marker.
aegissync master stage-file `
  --source "D:\AegisSyncTest\Firebird\Source\film.mov" `
  --dest   "H:\AegisSyncTest\Aegis\Dest\film.mov" `
  --endpoint-jobs "H:\AegisSyncTest\Aegis\AegisSyncJobs" `
  --pairing-key "<shared-secret>"

# 2. Endpoint processes the marker.
aegissync endpoint process-once `
  --jobs      "H:\AegisSyncTest\Aegis\AegisSyncJobs" `
  --pairing-key "<shared-secret>"

# 3. Master reads the result.
aegissync master read-result `
  --jobs   "H:\AegisSyncTest\Aegis\AegisSyncJobs" `
  --action <actionId-printed-in-step-1>
```

Expected:

- Step 1 prints the staged payload path and the marker path. The marker exists only as `*.ready.json` after the rename; no `*.tmp` remains.
- Step 2 prints `succeeded`, finalizes the file at `H:\AegisSyncTest\Aegis\Dest\film.mov`, deletes the staged payload, and writes `completed/<runId>/<actionId>/result.json`.
- Step 3 prints `succeeded` and includes the expected and actual SHA-256 hashes (which match).

Failure case (hash mismatch): corrupt the staged payload between steps 1 and 2 (e.g. flip a byte).
Step 2 should print `failed`, move the staged payload to `failed/<runId>/<actionId>/payload.aegissync-failed`,
write `failure.json` with `failureStage: "EndpointHashMismatch"` plus expected/actual hashes, and **not** create or modify the destination file.

Restricted-path rejection case: pass `--allowlist H:\Other\Path` so the destination is rejected. Step 2 should print `rejected` and never open the destination file.

### What this proves

- Ready markers are atomically published (`SR-STAGE-005`, `SR-STAGE-006`).
- The endpoint role ignores staged payloads without a marker (`SR-STAGE-004`).
- Endpoint authorization/path policy happens before any I/O on the destination (`SR-ENDPOINT-002`).
- Finalization requires destination-local checksum match (`SR-VERIFY-003`).
- The endpoint role does not execute arbitrary commands (`SR-ENDPOINT-001`).
- Failed payloads are preserved with metadata (`SR-STAGE-007`).
- The endpoint never independently decides sync policy (`SR-ENDPOINT-003`); it only verifies and finalizes what the master submitted.

### What is still simulated / not implemented

- One file per invocation. Multi-file plans are Phase 5.
- One physical machine. The two CLI invocations stand in for FIREBIRD and AEGIS by pointing at separate folders.
- No service-host process; both roles run as one-shot CLI subcommands.
- No durable job linking the per-file submission to a larger plan. Per-action event logging is wired into the master path, but the orchestrator does not yet drive a full plan over the staged path — that arrives in Phase 5.
- No resume.
- No WPF.

### Automated tests

- `AegisSync.Application.Tests`:
  - Endpoint claims a valid marker, hashes a fixture payload, and writes a `completed` result.
  - Hash mismatch path moves the payload to `failed/` with `failure.json` populated.
  - Missing marker is ignored even if a staged payload exists.
  - Allowlist violation rejects before any file is opened.
  - Destination precondition revalidation: if the destination changed since the marker was written, finalization fails safely (`SR-ENDPOINT-004`).
  - No arbitrary-command surface: the endpoint accepts only the documented operation set (contract test, not implementation-detail).
- `AegisSync.Infrastructure.Tests`:
  - Ready marker writer publishes atomically (a simulated crash between `*.tmp` and `*.ready.json` leaves only the `*.tmp`, never a half-formed marker).
  - Staged-name generator never produces a name without the reserved `.aegissync-part` suffix.
  - End-to-end test on a `TempDirectory`: master writes payload + marker; endpoint runs once; destination file matches source byte-for-byte.

### Exit criteria

- All three CLI commands exist and behave as described in the success, failure, and endpoint-policy
  rejection cases.
- All `SR-STAGE-*` and `SR-ENDPOINT-001..005` paths exercised here are covered by tests.

---

## Phase 5 — Multi-file staged transfer (M5)

### Purpose

Scale the Phase 4 staged-transfer protocol up to whole plans. The CLI now executes an approved plan through the staged path, with per-action event state persisted,
and emits reports that show successes, failures, and verification results.

### Engineering work

Application:

- `StagedTransferExecutor` (Application): replaces `LocalSyncExecutor` for the network-style path. For each action, the executor:
  1. Streams the source file into the destination-volume staging area while computing the source hash.
  2. Writes the ready marker atomically.
  3. Awaits the endpoint result file.
  4. Updates the per-action event log on each transition.
- Per-action state machine: `Approved → CopyingToStaging → CopiedToStaging → DestinationVerifying → Finalized` (or `Failed` with a reason). Every transition is appended to `action-events.jsonl`.
- Endpoint-side: a small in-process watcher loop processes markers as they appear (polling is acceptable).
- Reports v2 extends Phase 3 reports with verification status, failed-payload locations, and per-action staging hashes.

CLI:

- `aegissync execute --plan plan.json --mode staged --pairing-key <key>` — executes the approved plan through the staged path.
- `aegissync endpoint run --jobs <folder> --pairing-key <key> [--allowlist <roots...>]` — long-running endpoint-role loop that drains markers until cancelled; `--allowlist` enables optional restricted-root mode.

The Phase 3 `aegissync execute` (local in-process mode) remains available for local same-volume sync; the `--mode staged` switch selects the new path.

Architectural notes:

- Master role and endpoint role are still separate CLI subcommands within the same executable. They are wired to share job folders but do not yet run as separate processes (Phase 6).
- The staged executor and the local executor both implement the same Application-level executor abstraction; the choice is composition-time.

### User-testable deliverable

A user can execute a whole plan over the staged path and observe per-action progress through the event log and the resulting report.

### Manual test procedure

```powershell
# In one PowerShell window: start the endpoint loop.
aegissync endpoint run `
  --jobs      "H:\AegisSyncTest\Aegis\AegisSyncJobs" `
  --pairing-key "<shared-secret>"

# In another window: build and execute a plan over the staged path.
aegissync scan "D:\AegisSyncTest\Firebird\Source" --hash --out left.manifest.jsonl
aegissync scan "H:\AegisSyncTest\Aegis\Dest"      --hash --out right.manifest.jsonl
aegissync plan --left left.manifest.jsonl `
               --right right.manifest.jsonl `
               --mode oneway-lr `
               --out plan.json
aegissync execute --plan plan.json --mode staged `
                  --endpoint-jobs "H:\AegisSyncTest\Aegis\AegisSyncJobs" `
                  --pairing-key "<shared-secret>"

aegissync report --job <runId>
```

Expected:

- The endpoint window prints each marker it claims and the corresponding result.
- The execute window prints per-action progress and exits with a summary.
- `%ProgramData%\AegisSync\Jobs\<runId>\action-events.jsonl` shows the full state machine for each action (`Approved → CopyingToStaging → CopiedToStaging → DestinationVerifying → Finalized` or `… → Failed`).
- The report lists successes, failures, endpoint-policy rejections, and verification results.

Inject a failure by corrupting one staged payload after step 2 (or by including a destination that
violates the configured endpoint policy) to confirm structured failure reporting.

### What this proves

- The staged transfer protocol works for an arbitrary plan, not just a single file.
- The per-action event log is the single source of truth for resume reasoning (used in Phase 7).
- Reports remain trustworthy under partial failure (`SR-FILE-005` + `SR-VERIFY-001..003`).

### What is still simulated / not implemented

- Both roles still run inside the same executable (`AegisSync.Cli`); they are not yet hosted as `AegisSync.Service` processes (that is Phase 6).
- The endpoint watcher is in-process; there is no Windows service or restart-on-crash story yet.
- Resume is not yet wired (Phase 7). If the master is interrupted mid-plan, the user must rerun from the CLI; current in-process re-runs will reuse the existing job folder but full resume semantics are not guaranteed.
- No WPF.

### Automated tests

- `AegisSync.Application.Tests`:
  - End-to-end staged execution against in-memory fakes: every action passes through the full state machine and lands in `Finalized`.
  - Partial-failure scenarios: hash mismatch on one action does not affect others; endpoint-policy
    rejection on one action is reported and the run continues.
  - Event-log replay: from any partial `action-events.jsonl`, `current-state.json` is reconstructible and matches the live state.
- `AegisSync.Infrastructure.Tests`:
  - Real-filesystem end-to-end test where the executor and endpoint operate on the same `TempDirectory`.
  - Reports v2: counts agree with event-log terminal states; failed actions reference their `failed/` artifacts.

### Exit criteria

- A job traverses `Approved → CopyingToStaging → CopiedToStaging → DestinationVerifying → Finalized` for every successful action, with all transitions in the event log.
- Failures are categorized and recorded without aborting the run.
- All listed tests pass.

---

## Phase 6 — Master and endpoint as service-host processes (M6)

### Purpose

Run master and endpoint roles as separate console-runnable service-host processes. This is the first phase where AegisSync looks like its target topology (FIREBIRD master + AEGIS endpoint),
even if both processes still run on one machine for smoke testing.

### Engineering work

Service host (`AegisSync.Service`):

- New project `src/AegisSync.Service/AegisSync.Service.csproj` (`net10.0`, console-runnable, `Microsoft.Extensions.Hosting`).
- Role selection: `AegisSync.Service --role master --console` and `AegisSync.Service --role endpoint --console`.
- Configuration loading from `%ProgramData%\AegisSync\Config`.
- The master host owns the staged executor and a small queue of submitted plans.
- The endpoint host owns the marker-watcher loop and endpoint authorization/path policy enforcement.
- Both hosts use the same Application services as the Phase 5 CLI; the host is composition only.

CLI:

- `aegissync submit --plan plan.json --master-url <url>` (or equivalent file-based handoff for this phase) — instructs the running master host to take ownership of a plan.
- `aegissync status --master-url <url>` — queries the master host for running jobs.

Architectural notes:

- `AegisSync.Service` references Application + Infrastructure for composition only.
- The control-channel decision (HTTP-on-localhost vs named pipes vs a file-based handshake for this phase) is taken at the start of Phase 6; default suggestion is a file-based handshake for Phase 6 and HTTP-on-localhost in Phase 8 when the WPF UI needs a real control channel. See section 14.
- Defer `tests/AegisSync.Service.Tests` until Phase 7, when service-host orchestration becomes non-trivial.

### User-testable deliverable

Two console processes the user can launch independently and exercise via the CLI from a third window.

### Manual test procedure

```powershell
# Window A — endpoint host.
AegisSync.Service --role endpoint --console `
                  --jobs      "H:\AegisSyncTest\Aegis\AegisSyncJobs" `
                  --pairing-key "<shared-secret>"

# Window B — master host.
AegisSync.Service --role master --console `
                  --endpoint-jobs "H:\AegisSyncTest\Aegis\AegisSyncJobs" `
                  --pairing-key "<shared-secret>"

# Window C — submit work.
aegissync plan --left left.manifest.jsonl `
               --right right.manifest.jsonl `
               --mode oneway-lr `
               --out plan.json
aegissync submit --plan plan.json --master-url <configured>
aegissync status --master-url <configured>
aegissync report --job <runId>
```

Expected:

- The master process prints its run/job activity.
- The endpoint process prints marker-claim activity.
- `aegissync status` returns a structured snapshot of running and completed jobs.
- The job folder and reports look identical to Phase 5; only the **process topology** changed.

### What this proves

- Master and endpoint can run as separate processes against shared folders, matching the FIREBIRD/AEGIS topology.
- The Application layer is genuinely host-agnostic; the same services drive the CLI executor (Phase 5) and the hosted master (Phase 6).
- The endpoint role enforces endpoint authorization/path policy in a hosted process, not only in a
  one-shot CLI command.

### What is still simulated / not implemented

- Usually one physical machine for smoke testing. Real FIREBIRD/AEGIS deployment is operational hardening (Phase 11+).
- No resume yet (Phase 7).
- No WPF (Phase 8).
- Windows-service installation, ACLs, and service-account configuration are deferred to operational hardening.

### Automated tests

- Phase 6 is largely a composition/process-topology change. Defer dedicated `AegisSync.Service.Tests` until Phase 7. The Phase 5 Application + Infrastructure tests continue to apply.
- Smoke check: a small integration test boots the master and endpoint as in-process hosts inside a single test (no separate processes) and asserts a job completes end-to-end. This keeps the test suite fast while exercising the composition wiring.

### Exit criteria

- `AegisSync.Service --role master --console` and `AegisSync.Service --role endpoint --console` both run on Windows.
- The Phase 5 end-to-end scenario runs across two processes against shared folders and produces an equivalent job folder and report.

---

## Phase 7 — Job-level resume (M7)

### Purpose

Survive process or machine interruption. If the master or endpoint stops mid-job and restarts, the job resumes. Completed actions are not redone.
Interrupted file transfers are retried from the beginning. Stale partial staged payloads are handled conservatively and inspectably. This is the **second practical milestone**.

### Engineering work

Application + Service:

- Startup recovery in the master host: scan non-terminal jobs, rebuild action state from `action-events.jsonl`, reconcile pending endpoint results by reading `completed/` and `failed/`.
- Retry policy: interrupted transfers redo from the beginning (no partial-file resume).
- Stale staged payload handling: payloads in `incoming/` or `working/` without a matching live marker or in-flight action are moved to `abandoned/` with metadata, never silently deleted (`SR-STAGE-008`).
- Endpoint host startup recovery: re-scan markers, ignore claimed-but-incomplete markers older than a conservative threshold and surface them for review.
- Add `tests/AegisSync.Service.Tests/` and exercise master-host recovery directly.

Architectural notes:

- Resume reasoning lives in Application; the service host triggers recovery on startup.
- Conservative-cleanup defaults: nothing is deleted automatically without explicit configuration or operator action.

### User-testable deliverable

The user can kill a master or endpoint host mid-job, restart it, and watch the job continue without re-doing completed actions and without producing duplicate data.

### Manual test procedure

```powershell
# Start hosts as in Phase 6. Submit a plan with several files.
aegissync submit --plan plan.json --master-url <configured>

# Mid-run, in the master window: Ctrl+C.
# Restart the master host.
AegisSync.Service --role master --console ...

aegissync status --master-url <configured>
aegissync report --job <runId>
```

Expected after restart:

- The master detects the in-flight job and resumes it.
- Already-finalized actions do not appear in the event log a second time.
- Any action interrupted mid-transfer restarts from the beginning of the file. The destination volume shows no orphan finalized file from that action and no stale `.aegissync-part` is silently kept.
- Stale partial payloads (e.g. left behind by a previously failed run) are moved to `abandoned/` with metadata, not deleted.
- The final report counts agree with the event log.

Repeat the scenario by killing the endpoint mid-verification instead of the master.

### What this proves

- `SR-JOB-004` (resume semantics) and `SR-STAGE-008` (conservative cleanup) are honored.
- Per-action event log + endpoint result files are sufficient as the durable resume substrate.
- The master and endpoint can independently restart without producing duplicate data or losing the run.

### What is still simulated / not implemented

- No partial-file resume. Interrupted transfers redo the file from the beginning (deliberate design choice).
- No WPF.
- Cleanup of `abandoned/` is still conservative and manual; an operator policy for automatic cleanup lands in operational hardening.

### Automated tests

- `AegisSync.Service.Tests`:
  - Kill-the-host scenarios driven via an in-process host harness: interrupt the master mid-transfer, mid-marker-write, mid-verify, and mid-finalize; restart; assert correct outcomes.
  - Endpoint-host restart with claimed-but-incomplete markers: the endpoint surfaces them for review without finalizing.
- `AegisSync.Application.Tests`:
  - Stale-payload reasoning produces an `abandoned/` entry with the right metadata.
  - Event-log replay after every interruption point reconstructs `current-state.json` identically to a clean run that reaches the same point.

### Exit criteria

- Master and endpoint can be killed at any of the documented interruption points and the job still completes correctly on restart.
- Reports after a resumed run are indistinguishable from reports of an uninterrupted run.
- All listed tests pass.

---

## Phase 8 — WPF control surface (M8)

### Purpose

Give the user a graphical control surface for AegisSync. The WPF UI observes the master service,
submits approved plan artifacts, monitors progress, and opens report data. The UI controls and observes;
it does not perform long-running file transfer, hashing, verification, or resume work — that remains in the master service.
This is the **third practical milestone**.

This phase combines: a UI-to-service control channel, the presentation layer (ViewModels with no WPF dependency), and the WPF executable.

### Engineering work

Control channel:

- Decision: localhost HTTP plus a small JSON contract (default suggestion); alternative is named pipes. See section 14.
- Master-service endpoints: submit plan, pause, resume, cancel request, list jobs, status, events, and reports.
- Client SDK in Application (or a small `AegisSync.Client` library if the surface grows).

Presentation (`AegisSync.Presentation`):

- New project `src/AegisSync.Presentation/AegisSync.Presentation.csproj` (`net10.0`) referencing Application and the client SDK. No WPF dependencies.
- MVVM helper decision (default suggestion: `CommunityToolkit.Mvvm`). See section 14.
- ViewModels: service status, jobs list/details, submit-existing-plan workflow, profile list, and report list.
- New `tests/AegisSync.Presentation.Tests/AegisSync.Presentation.Tests.csproj` (xUnit, `net10.0`).

WPF executable (`AegisSync.Presentation.Wpf`):

- New project `src/AegisSync.Presentation.Wpf/AegisSync.Presentation.Wpf.csproj` (`net10.0-windows`, `OutputType=WinExe`, `UseWPF=true`).
- Composition root: wire DI container, client SDK, and ViewModels.
- Minimal Views for service status, job monitoring/control, submit-existing-plan workflow, profile listing, and report summaries.
- Show master service connection status.
- Code-behind reserved for WPF-specific view mechanics only; no sync logic.
- WPF smoke automation now lives in `AegisSync.Presentation.Wpf.Tests`, while most UI logic
  remains in `AegisSync.Presentation` for fast ViewModel testing.

Architectural notes:

- `AegisSync.Presentation` has no WPF dependency and can be unit-tested on any platform.
- The WPF executable references Application + Infrastructure + Presentation for composition.
- The UI never performs long-running file transfer. All such work goes through the master service control channel.

### User-testable deliverable

A WPF window the user can run on FIREBIRD to:

- Confirm master service reachability.
- Submit an existing approved plan artifact to the master service.
- Watch job status, per-action events, and report summaries.
- Request pause/resume/cancel from UI controls.

### Manual test procedure

```powershell
# Pre-req: master + endpoint hosts running (Phase 6/7), with HTTP enabled on the master.
AegisSync.Service --role endpoint --console ...
AegisSync.Service --role master   --console ... --http-port 9444

# Launch the WPF app.
AegisSync.Presentation.Wpf.exe --master-url http://127.0.0.1:9444
```

Expected:

- The window shows master-service connection status.
- "Submit" sends an existing plan path to the master service.
- The Jobs page shows status, action events, pause/resume/cancel request controls, and report summary counts.
- Closing the WPF window does not stop the running job. Re-opening the window reconnects and shows live status.

### What this proves

- The WPF UI is a control surface only; jobs live inside the master service and survive the UI closing (`ADR-004`).
- The Application layer, the staged executor, and the master/endpoint hosts are reusable behind both the CLI (Phases 5–7) and the WPF UI (Phase 8) without change.
- ViewModels are testable without WPF and without the master service running (via the client SDK abstraction).

### What is still simulated / not implemented

- One-way left-to-right only. Right-to-left and two-way are later phases.
- WPF-native profile editing, scan/compare execution, and first-cut plan review are extended in Phase 8.1; durable long-running wizard tasks and multi-pair/per-file approval are Phase 8.5.
- Retry controls are not yet implemented.
- Deep verification, quarantine, and rename-incoming are not yet wired into the UI (later phases).
- Operational hardening (throttling, low-priority mode, report history, conservative cleanup UX) is deferred.
- Windows-service installation flow for the master and endpoint hosts is operational hardening; Phase 8 still runs them in `--console` mode for smoke.

### Automated tests

- `AegisSync.Presentation.Tests`:
  - ViewModels: profile editor validation, plan review filtering, plan review summary counts, command enable/disable rules.
  - Status ViewModel: produces correct stage labels for each per-action event (`UI-STATUS-001..004`).
  - Warning visibility rules (`UI-WARN-*`).
  - All driven against a fake client SDK; no WPF, no real master service.
- `AegisSync.Service.Tests`:
  - Control-channel contract tests: each documented operation responds correctly against an in-process master host.
- WPF executable: not unit-tested. Verified by the manual procedure above.

Tests stay contract-oriented: assertions target observable ViewModel state and command outcomes, not internal property-change order.

### Exit criteria

- A full verified one-way run can be driven from WPF on FIREBIRD against an endpoint service.
- The Phase 5/6/7 reports are reachable from the WPF UI.
- ViewModels are covered without any WPF dependency.

---

## Phase 8.1 — WPF wizard engine integration (M8.1)

### Purpose

Close the immediate GUI gap left by the Phase 8 first cut: the WPF run-preparation flow should be able to
drive scan, preflight, compare/plan, plan review, and submit through the master service without
requiring the user to drop to the CLI for the middle of the workflow.

### Engineering work

Master HTTP engine endpoints:

- `POST /scan` runs `ScanService` for one folder and writes the produced manifest into a master-owned scratch folder.
- `POST /plan` compares two manifest paths and writes a one-way left-to-right plan artifact into scratch.
- `POST /preflight` runs the preflight service against profile/plan input.
- `GET /profiles`, `GET /profiles/{name}`, and `POST /profiles` let the WPF named-job definition surface read and save profile JSON through the master.
- Master role gains `--profiles-folder` and `--scratch-folder`.

Presentation and WPF:

- Add per-step ViewModels for named-job loading, preflight, compare/plan, plan review, and submit.
- Add a profile editor ViewModel and WPF profile editor surface.
- Add WPF abstractions/implementations for folder picking and opening job/report artifacts.
- Add auto-refresh on running Jobs/Job Details.

### User-testable deliverable

The WPF app can create a simple one-pair left-to-right job from a profile or typed paths, run scan
and plan through the master, show the produced plan summary, submit the plan, and monitor the job.

### Manual test procedure

Run endpoint and master hosts with HTTP enabled and scratch/profile folders configured. Launch WPF,
create or load a one-pair profile, step through Prepare -> Plan review -> Submit, then
confirm the job appears in Jobs and produces a report.

### What this proves

- The WPF executable remains a control surface: scan/plan work runs in the master service process, not in the UI process.
- The Phase 8 HTTP channel can support engine calls as well as job-control calls.
- Profile editing and new-job flow can be driven without hand-written CLI artifacts.

### What is still simulated / not implemented

- `/scan` and `/plan` are synchronous HTTP calls in this phase. This is acceptable for small smoke tests but not for multi-TB production datasets.
- Wizard scratch artifacts are durable files, but the wizard operation itself is not yet a durable/reconnectable background task.
- The wizard currently handles one folder pair at a time. This was a Phase 8.4 limitation and is superseded by the combined Phase 8.7 review surface.
- Plan review is still a first-cut summary; full per-file action approval lands in Phase 8.5.

### Automated tests

- Presentation tests cover per-step ViewModel state transitions and command enablement.
- Service tests cover the engine HTTP endpoint contracts.
- WPF automation smoke tests may exercise the real master/endpoint/WPF topology, but remain opt-in so the normal test suite stays fast.

### Exit criteria

- A one-pair WPF-driven run can reach job submission without CLI scan/plan commands.
- Profiles can be created/loaded/saved from the GUI without violating MVVM or layer boundaries.
- Existing service/job tests continue to pass.

---

## Phase 8.5 — Durable wizard tasks, multi-pair review, and per-file approval (M8.5)

### Purpose

Make the GUI workflow production-shaped before deep verification and later sync modes add more
complexity. Phase 8.5 turns scan/plan/preflight into durable, observable, cancellable master-owned
tasks; it also defines the first multi-pair review model and the per-file approval surface.

The dense multi-folder-pair layout in `docs/screenshots/FreeFileSync interface.png` is kept as a
reference for the kind of information users need to see, not as a layout to copy directly. The
implemented Phase 8.5 review walks the user through consequences per folder pair; Phase 8.7 replaces
that serial user flow with a combined folder-structured review while preserving the internal
per-folder-pair plan artifacts.

### Engineering work

Durable wizard/session task model:

- Add master-owned wizard sessions or pre-execution job records with stable IDs, scratch folder, status, and event/progress artifacts.
- Change long-running wizard operations to return quickly and run as background tasks:
  - start scan left/right;
  - start compare/plan;
  - start preflight;
  - cancel a running wizard task.
- Add polling endpoints for task status, progress, result artifacts, and task events.
- Persist enough task state that the running WPF app can observe, cancel, and inspect pre-execution work through the master. Unfinished job definitions are intentionally not resumed across WPF restarts; startup cleanup clears existing wizard task records.
- Treat task IDs as service-generated, filesystem-safe path segments before loading, cancelling, or deleting task records.
- Tie background wizard work to the master-service lifetime so host shutdown cancels and drains active scan/plan/preflight tasks.
- Treat scratch manifests/plans as owned artifacts with explicit lifecycle state rather than orphan files tied only to one HTTP request.
- Ensure `ScanService` and related enumeration/hashing paths honor cancellation promptly between files and during hashing.

Progress and cancellation UX:

- Show progress separately for each folder pair and each side being scanned: current stage, files processed, bytes processed, error count, and current path where practical.
- Add a visible Cancel command for in-progress pre-execution tasks. Cancellation records a durable cancelled state and leaves partial artifacts clearly marked for review/cleanup.
- UI closure cancels the in-memory job-definition workflow. On next startup, WPF clears unfinished wizard preparation state and begins with an empty New Job definition.
- The left-nav action says `Add job` and always opens an empty named-job editor. The Jobs page exposes
  explicit `Copy` and `Delete` commands for the selected saved job definition.
- Reviewed plan definitions are not saved as reusable plan-review state. Returning to a job later starts a fresh
  prepare/plan-review sequence.
- Wizard task/progress details appear as a multiline status field below the New Job pages only when there is data. Submitted jobs expose retained preparation task details through a `Wizard tasks` command in the Jobs details pane.

Multi-pair workflow:

- A new WPF job requires a human-readable name. That name becomes the saved reusable job definition and may have zero or more execution runs.
- The WPF UI does not expose a separate primary "create profile" workflow; profile JSON remains the storage/CLI artifact behind named job definitions.
- A new job created from a saved definition uses the job's enabled folder pairs as a coherent set; the wizard does not offer ad-hoc "run only these pairs today" toggles.
- To run saved work again, the user selects a named job on the Jobs page and chooses `Run`; the wizard
  begins a fresh preflight/plan-review/submission sequence without reusing an old run ID. Previous
  run/job-group rerun paths still load the prior definition for review and fresh submission.
- For a saved definition with N folder pairs, the Phase 8.5 implementation produced N plan artifacts
  and reviewed them serially in the wizard. Phase 8.7 keeps the internal plan artifacts but presents
  the user with one combined run-level review.
- The Phase 8.5 serial review UI showed "folder pair X of N", pair name/id, left/right roots,
  compare mode, sync mode, counts, warnings, and plan artifact path. Phase 8.7 hides internal pair
  numbers from the primary review flow.
- If any folder pair fails preflight or cannot produce a valid plan, no pair in the current job is submitted for execution until the user resolves the issue and all selected job pairs pass preflight.
- Submission creates a coherent parent job/run concept or equivalent grouping so the Jobs page can show both overall progress and per-folder-pair progress. Individual child runs may still exist internally, but the user sees one job with multiple progress streams.

Per-file action approval:

- Plan review must expose every proposed file/folder action for the current folder pair with filtering by path, action type, conflict/error state, size, and direction.
- For directional copy/update jobs, each proposed action must allow at least:
  - `Process`;
  - `Ignore`.
- For two-way/sync jobs, each proposed action must allow at least:
  - `Ignore`;
  - `Left-to-right`;
  - `Right-to-left`.
- The approved/ignored/direction choice must be persisted into the plan/job artifact, not held only in WPF memory.
- Reports must distinguish planned, approved, ignored/skipped-by-user, executed, failed, and verification-failed actions.

### User-testable deliverable

Historical Phase 8.5 deliverable before the Phase 8.7 UX replacement:

The user can load a multi-pair named job definition, run durable scan/preflight/plan tasks with visible progress,
cancel them, restart WPF and see a fresh empty New Job definition, review each folder pair's proposed actions serially,
choose per-file actions, and submit only after all folder pairs in the job pass preflight and review.

### Manual test procedure

Historical Phase 8.5 procedure; the current combined review procedure is in Phase 8.7.

1. Create a named WPF job with at least three enabled folder pairs.
2. Start a new WPF job from that saved definition.
3. Observe independent scan/progress state per pair.
4. Cancel a scan and confirm the master records a durable cancelled wizard task.
5. Restart WPF and confirm the New Job definition is empty and old unfinished wizard task records are cleared.
6. Rerun the task, review each folder pair serially, ignore at least one file action, approve the rest, and submit.
7. Confirm the Jobs page shows grouped overall progress plus per-folder-pair progress.
8. Confirm reports preserve the user's per-file choices.

### What this proves

- Long-running GUI pre-execution work is master-owned, cancellable, observable, and intentionally session-scoped from the user's job-definition point of view.
- Multi-pair named job definitions do not silently collapse to the first pair.
- The user remains in control of every planned file operation before execution.

### What is still simulated / not implemented

- Two-way conflict resolution still depends on later baseline/two-way phases, but the action-choice surface is designed to support it.
- Parent-job/child-run internals begin with a minimal durable group artifact plus child run IDs; richer group-level pause/cancel/report aggregation can be expanded in later hardening.
- Cleanup/retention policy for old scratch artifacts remains Phase 14 unless it blocks correctness; WPF startup cleanup handles unfinished job-definition task records.

### Automated tests

- Application tests for task state transitions, cancellation, startup cleanup, and grouped folder-pair planning.
- Presentation tests for multi-pair wizard navigation, serial plan review, per-file approval commands, and copy-job command behavior.
- Service contract tests for async task start/status/cancel endpoints.
- WPF automation tests for one small multi-pair run, including at least one ignored file action.

### Exit criteria

- A multi-pair WPF job cannot submit until every folder pair has passed preflight and plan review.
- Closing WPF during scan/plan work does not lose the operation or hide its outcome.
- Per-file action choices survive reload and appear in the final report.

---

# Hardening and additional capabilities (post-M8)

Each phase below uses the same eight-section structure but is described more briefly because the foundation is now stable.

## Phase 8.6 — Trusted endpoint pairing and optional path restrictions

Status: implemented. Service-host and low-level staged CLI paths use HMAC-SHA256 signed ready
markers with a shared pairing key; endpoint path restrictions are optional restricted mode; and the
master-side suspicious-batch guard blocks overwrite waves, excessive overwrite bytes, same-size
overwrite waves, and suspicious new-extension waves before submit or service execution unless a
wizard-reviewed HTTP submission carries explicit safety approval from the user. Delete-wave
detection remains tied to future explicit delete actions.

### Purpose

Replace mandatory endpoint path allowlists with a trust model that fits the intended
FIREBIRD-to-AEGIS deployment. AEGIS may receive backups across many drives; requiring the user to
enumerate every permitted root is not acceptable. The endpoint must instead accept work only from
its trusted/paired master, while keeping strict path normalization and no-arbitrary-command
invariants.

This phase also adds the first ransomware-propagation guard. AegisSync is not trying to survive
malware that already owns the machine, but it must not make cross-machine damage easy by blindly
executing a plan that suddenly overwrites, deletes, or renames a large portion of a backup set.

### Engineering work

- Add a trusted-pair endpoint authorization model for master-to-endpoint work:
  - shared secret plus signed ready-marker envelope;
  - pairing config through service-host options/config file;
  - verification before any endpoint claim, hash, or finalization work.
- Make path restrictions optional restricted-mode policy rather than mandatory endpoint behavior.
- Keep mandatory path sanity checks:
  - reject relative paths;
  - reject path traversal and malformed paths;
  - reject Windows drive-relative paths such as `D:folder`;
  - reject arbitrary command execution or executable payload instructions.
- Update CLI/service options:
  - endpoint trusted-pair mode does not require `--allowlist`;
  - optional restricted mode may still accept one or more allowed roots.
- Update WPF/preflight wording so destination authorization failures distinguish trust/pairing
  failures from optional restricted-mode path failures.
- Add a master-side destructive/suspicious-batch policy:
  - deletes and overwrites are permitted when generated by the selected sync/copy policy, but must
    be explicit plan actions;
  - plan summaries must count deletes, overwrites, extension changes, and total changed bytes;
  - suspicious overwrite waves, excessive overwrite bytes, same-size overwrite waves, and
    suspicious new-extension waves are blocked before execution in the current plan model;
  - WPF wizard submissions may carry the reviewed `Run` decision as the human/operator escalation for
    reviewed suspicious batches;
  - large delete waves are blocked or escalated once explicit delete actions exist;
  - scheduled/automation jobs obey the same guard and cannot silently bypass it.
- Update safety requirements, system architecture, CLI reference, AGENTS/project standards, and
  tests to replace mandatory allowlist language with trusted-pair endpoint authorization.

### User-testable deliverable

The user can run the local full-stack Visual Studio profile and a broad AEGIS-style endpoint
configuration without listing destination drive roots. Endpoint work is still rejected if the
trusted-pair credential/signature is missing or invalid.

The user can also see when a proposed run is being stopped because it looks like a mass-damage
propagation event rather than an ordinary synchronization.

### Manual test procedure

1. Start the master, endpoint, and WPF UI.
2. Run a local one-way test to a destination outside the old `C:\Tmp\AegisSync\Right` sandbox.
3. Confirm endpoint execution succeeds when the trusted-pair configuration is valid.
4. Break/remove the service-host trust configuration and confirm endpoint work is rejected before destination
   I/O.
5. Enable optional restricted mode with a narrow root and confirm out-of-policy destinations fail
   with explicit restricted-mode wording.
6. Create a test plan with a high percentage of changed files and confirm it is blocked or requires
   explicit danger acknowledgement before submit.
7. Create a test plan with normal small changes and confirm the guard does not interrupt the flow.

### What this proves

- Endpoint safety comes from trusted-pair authorization plus explicit reviewed plans, not from
  manually listing every destination drive.
- Optional path restriction remains available for deployments that genuinely need it.
- The endpoint still cannot execute arbitrary remote commands or process malformed destination
  paths.
- AegisSync can perform real delete/overwrite work when the selected policy calls for it, while
  still refusing to blindly propagate suspicious mass changes.

### What is still simulated / not implemented

- Full certificate lifecycle, rotation, and Windows service account hardening may remain Phase 14
  operational hardening unless needed for correctness.
- Delete-wave detection awaits explicit delete actions. The Phase 8.6 guard covers the current
  non-delete plan model.

### Automated tests

- Application tests for endpoint authorization success/failure before claim/finalization.
- Service/WPF harness tests proving `--allowlist` is not required in trusted-pair mode.
- Restricted-mode tests proving optional roots still block out-of-policy destinations.
- Regression tests for unsafe path rejection independent of allowlist/restricted mode.
- Plan/submission tests for suspicious batch detection: high overwrite count, overwrite bytes,
  same-size overwrite waves, suspicious new-extension waves, and normal-change false-positive
  control in the current model.
- Once scheduled jobs exist, scheduled-job tests must prove automation cannot bypass the
  suspicious-batch guard.

### Exit criteria

- Normal endpoint startup no longer requires an allowlist.
- Endpoint work is rejected without valid trusted-pair authorization.
- Destination paths outside the former dev allowlist can succeed in trusted-pair mode.
- Overwrites remain available as explicit planned actions, but suspicious overwrite waves,
  excessive overwrite bytes, same-size overwrite waves, and suspicious new-extension waves are
  blocked before execution unless the WPF wizard has carried an explicit reviewed safety approval.
- HTTP and service-based submissions obey the same suspicious-batch policy as interactive submits.
- All docs and standards stop treating allowlists as a mandatory invariant.

### Deferred Phase 8.6 follow-up item

Track this as a Phase 8.6 completion follow-up once the prerequisite product surfaces exist:

- Add suspicious delete-wave detection when plans can represent explicit delete actions.
- Add scheduled-job/automation coverage proving scheduled execution cannot bypass the same
  suspicious-batch guard used by CLI submit, CLI execute, HTTP submit, and service submission.
- Update the safety requirements, CLI/service documentation, and tests at the same time so
  delete-wave and scheduled-job guard behavior are described consistently.

---

## Phase 8.7 — Combined folder-structured sync-plan review workspace

Status: implemented for the current product surface. Slices 1-6 are implemented: the WPF Run
workflow prepares all folder pairs before review, preserves the hidden per-plan/action identity
needed for execution, presents one combined folder-structured review, provides grouped-folder,
and Folder tree projections, supports detached
large review, human-readable filters, explicit missing-side markers, native file icons, explanatory
hover text, keyboard navigation, selected-row details, and final run summary text before
the combined `Run` command. Remaining Phase 8.7 work is iterative polish only: click-to-drill
folder summaries, column customization, pinned/richer hover cards, and richer future action classes
as later phases introduce them.

### Purpose

Make the folder-sync plan review page the trustworthy center of the GUI. A user should review one
coherent run plan, not click through each folder pair. The UI should answer what will happen,
where it will happen, and why, while preserving the internal folder-pair identity needed for
execution, approvals, reports, and recovery.

This phase implements the folder-structured design in
`docs/AegisSync-UIDesignGuide-SyncFolderViews.md`.

### Engineering work

Run-preparation workflow:

- Change the WPF Run flow from serial `Prepare -> Plan review` per folder pair to:
  `Prepare all folder pairs -> Combined plan review -> Run`.
- Prepare all enabled folder pairs in the selected named job before plan review is shown.
- Keep folder-pair IDs, source/target roots, plan paths, task IDs, and approval mappings internally,
  but do not make the user review the job by internal pair numbers.
- Block the combined review if any folder pair has a blocking preflight error. Warnings remain
  visible in the combined prepare summary.
- If all folder pairs produce zero proposed actions, show a clear "No changes found" result and do
  not show an empty action-review page.
- Keep `Back` behavior explicit: if preparation is still running, ask whether to stop preparation;
  if review is already built, return to the Jobs page or previous stable entry point without
  resurrecting the removed ad-hoc folder-pair entry form.

Presentation model:

- Introduce a dedicated sync-plan review model in `AegisSync.Presentation`, for example:
  - `SyncPlanReviewViewModel`;
  - `SyncPlanSummaryViewModel`;
  - `SyncPlanActionFilterViewModel`;
  - `SyncPlanViewMode`;
  - `SyncPlanRowViewModel`;
  - `FolderTreeHeaderRowViewModel`;
  - `FileSyncRowViewModel`;
  - `SyncDecisionDetailsViewModel`.
- Add an adapter from the current list of `PlanResultDto` artifacts into a normalized review model
  that can aggregate actions across all folder pairs.
- Preserve enough hidden identity on each row to map user choices back to the correct plan artifact
  and action ID.
- Enrich Application DTOs only where the UI cannot otherwise answer required user questions, such
  as source/target full paths, source/target size, modified timestamps, readable action reason,
  warning/error detail, and root display context.

WPF view:

- Replace the current plan-review grid with a dedicated review surface rather than adding more
  columns to the existing table.
- Provide a top Sync Plan Summary with counts and human-readable byte totals. Summary numbers
  should act as filters where practical.
- Provide action filters for `All`, `Will copy`, `Will update`, `Target only`, `Will delete`,
  `Skipped`, `Excluded`, `Conflicts`, `Errors`, and `Warnings` as those action classes become
  available.
- Provide a search box that combines with the active action filter and folder scope.
- Provide a stable details pane explaining the selected folder or file: decision, reason, source
  details, target details, warnings, and errors.
- Keep the final `Run` command in the bottom action area.
  The run starts from this reviewed combined plan; there is no separate submit page or separate approval checkbox.

Required view modes:

- **Grouped by Folder** is the default. It uses collapsible folder rows with an expand/collapse
  icon, folder icon, and root-prefixed folder path. File rows are indented beneath their containing
  folder, direct files appear before child folders, and folder statistics remain secondary to the
  folder path.
- **Folder tree** is the preferred large-tree inspection mode. It keeps a compact file list
  while showing the current visible left and right folder paths in the side headers. Folder paths
  are more important than folder statistics when space is tight; path truncation should preserve
  the final path segments.
- **Action-first filtering** is available through summary/filter controls and combines with the
  selected structural mode.

Action editing:

- Preserve current safe per-file choices for one-way jobs: process/include or ignore/skip.
- Show deactivated/skipped rows as visually deactivated across the whole row, not only in the action
  icon.
- Persist choices into the underlying plan artifacts before execution, including the correct child
  plan when a combined review spans multiple folder pairs.
- Keep future two-way choices in the model shape, but do not implement two-way conflict resolution
  before Phases 12 and 13.

Performance and architecture:

- Prefer a virtualized flattened row projection over a WPF `TreeView` or heavy
  `CollectionViewSource` grouping for large plans.
- Compute folder summaries once per plan-review model and update them in batches when filters or
  approval choices change.
- Avoid creating visual elements for every row in a large plan up front.
- Keep all review state, filtering, row projection, and command enablement in
  `AegisSync.Presentation`. WPF code-behind remains limited to WPF mechanics.
- The master service still owns scan, preflight, plan creation, submission, execution, resume, and
  reports. The UI does not perform long-running file work.

### User-testable deliverable

The user can select a named job with multiple folder pairs, choose `Run`, wait for one combined
prepare step, explicitly advance from the completed Prepare screen to Plan review, then review all
proposed actions in one folder-structured workspace. The user can
switch between Grouped by Folder and Folder tree modes; open a detached large review window; filter by action category; select any row to see a
plain-language explanation; use keyboard navigation to move selection and expand/collapse folders;
skip selected actions; save a review; and start the reviewed combined plan with one `Run` command.

### Manual test procedure

1. Create a named job with at least two folder pairs, including one pair with no changes and one pair
   with several new files in nested folders.
2. Choose `Run` from the Jobs page.
3. Confirm the Prepare page runs all enabled folder pairs, shows a single run-level outcome, and
   waits for the user before opening Plan review.
4. Confirm missing destination folders or other warnings are written in user language using the
   folder path, not internal names such as `pair-1`.
5. Advance to Plan review and confirm the page shows one combined action set and does not require clicking through
   "pair 1", "pair 2", and so on.
6. Switch between Grouped by Folder and Folder tree modes, then open the large review window and
   confirm it preserves the same review state.
7. Filter to `Will copy`, search for a filename, select a file row, and confirm the details pane
   explains why the file is included and what will happen.
8. Use Up/Down/Home/End and Left/Right Arrow on folder rows to confirm keyboard navigation works.
9. Skip one file, confirm the whole row deactivates visually, save the review, reload it, and
   confirm the skip choice remains.
10. Choose `Run` from the reviewed combined plan.
11. Confirm the Jobs page shows one named-job run/group while reports preserve per-action choices and
    the internal folder-pair/action mapping.

### What this proves

- AegisSync can review a multi-folder-pair job as one coherent user task while preserving the
  execution artifacts needed by the master service.
- Folder ownership is clear enough for large photo/media/document trees without forcing the user to
  infer ownership from indentation or internal folder-pair IDs.
- The plan review page explains both consequence and reason before execution.
- Safe plan edits remain durable and auditable.

### What is still simulated / not implemented

- Right-to-left execution and two-way conflict resolution remain Phases 11-13. The review model may
  be shaped for those modes, but unsupported execution modes must still be rejected or disabled.
- Quarantine and rename-incoming controls depend on Phase 10 executable actions.
- Final custom styling, column customization, click-to-drill folder summary rows, and advanced
  hover cards remain iterative UI polish now that the required view modes and details pane are
  present.
- Scratch artifact retention and report-history polish remain Phase 14 unless they block correctness.

### Automated tests

- Presentation tests for combined all-pair preparation state, including one pair with no actions and
  one pair with actions.
- Presentation tests for row-model aggregation, folder summaries, human-readable action/reason
  labels, human-readable byte sizes, and details-pane content.
- Presentation tests for each view mode projection:
  - Grouped by Folder;
  - Folder tree, including visible left/right folder-path headers.
- Presentation tests for filter/search composition and summary-card click filtering.
- Presentation tests proving approval/skip choices map back to the correct plan action even when
  multiple folder pairs contain the same relative path.
- Presentation tests proving a combined review cannot run before the reviewed plan is available and
  cannot run when a blocking preflight error exists.
- WPF smoke coverage for a small combined multi-pair review, mode switch, skip action,
  and final Run command.
- WPF smoke or focused view-mechanics coverage for detached large review and review-grid keyboard
  navigation where practical.

### Exit criteria

- The WPF Run flow no longer exposes serial folder-pair review pages.
- A multi-pair named job is prepared and reviewed as one combined run-level plan.
- Grouped by Folder and Folder tree modes are implemented.
- Folder summaries, action filters, search, details pane, detached review, keyboard navigation,
  and Run are all available in the combined review.
- User-facing text avoids internal identifiers unless the user opens diagnostic/internal details.
- All changed ViewModels are covered by focused Presentation tests, and relevant WPF smoke tests are
  updated.

---

## Phase 9.2 — Destination-space preflight safety and execution ordering

Status: partially started. Existing preflight includes a free-space estimate where calculable and
now checks the destination volume through the nearest existing parent/root when the configured
destination folder does not exist. It is not yet a hard, peak-space-aware execution gate for
destination-volume staging.

### Purpose

Prevent AegisSync from starting a run that cannot safely fit on the affected destination volume.
The check must account for staging peaks, not only net final size, and must preserve at least a
hard 1 MB free-space buffer after every scheduled step. When space is tight, the master may choose a
safe execution order, but it must never invent destructive work or treat report-only files as
deletions.

### Engineering work

- Add an Application-owned destination-space preflight model that evaluates a reviewed plan against
  the affected destination volume or volumes.
- Extend the filesystem/application boundary as needed so Infrastructure can report destination
  volume identity and available free bytes without moving OS-specific volume logic into Domain or
  Presentation.
- Compute peak required space for destination-volume staging. An overwrite that replaces a 10 GB
  destination file with a 9 GB source still needs room to stage the 9 GB payload while the existing
  destination file remains in place.
- Require at least a 1 MB free-space buffer after each simulated step, not merely after the final
  run state.
- Treat space-releasing work conservatively:
  - only explicit approved destination-side delete actions may release space;
  - report-only right-side files and default/no-delete policy outputs do not release space;
  - quarantine or rename-incoming actions release space only if their approved destination moves
    actually leave the constrained volume;
  - shrinking overwrites may improve later free space, but only after their staged payload has been
    copied, verified, and finalized.
- Add an Application/master-service action scheduler for space-constrained runs. A safe ordering is:
  explicit approved destination deletes first; then verified shrinking overwrites; then copies and
  growing overwrites; then non-space-affecting work. The scheduler must remain deterministic and
  inspectable.
- For grouped multi-folder-pair jobs, evaluate destination-space pressure per destination volume
  across the whole submitted group. If child runs may execute concurrently, preflight must assume the
  concurrent peak; otherwise the scheduler must enforce the serial order used by the preflight
  calculation.
- Block submission/execution with a structured preflight error such as
  `INSUFFICIENT_DESTINATION_SPACE` when no safe schedule exists. The finding should include the
  affected destination root or volume, currently available bytes, estimated peak bytes, projected
  free bytes, and the required minimum buffer.
- Include the space-check result and any scheduler assumptions in inspectable preflight artifacts and
  final reports where useful.

### User-testable deliverable

A run that would leave the destination volume below the minimum buffer is stopped before execution
with a clear preflight error. A run that fits only when approved space-releasing actions are executed
first can proceed, and the run/report makes that ordering explicit.

### Manual test procedure

1. Prepare a small test destination volume or quota-limited folder with little free space.
2. Create a plan whose new copies cannot fit while leaving the 1 MB buffer and confirm preflight
   blocks execution before any payload is staged.
3. Create a plan with explicit approved destination deletes that make enough room and confirm
   preflight can schedule deletes before space-consuming copies.
4. Create a shrinking-overwrite case and confirm preflight still requires enough room for the staged
   replacement before counting the later reclaimed destination bytes.
5. Repeat with a multi-folder-pair job targeting the same destination volume and confirm the
   per-volume calculation covers the whole submitted group.

### What this proves

- AegisSync does not start a run that is predictably unable to fit.
- Destination-volume staging is included in space estimates.
- Free-space optimization does not weaken the no-silent-deletion rule.
- Application/master-service code owns run-order policy; WPF remains a control and display surface.

### What is still simulated / not implemented

- This phase does not add new destructive action types by itself; it only uses explicit approved
  actions produced by the selected policy.
- It does not guarantee survival of unrelated external writes to the destination volume during the
  run; execution should still recheck space before staging large payloads where practical.
- Full scheduled-job coverage remains tied to the scheduler/automation surface.

### Automated tests

- Application tests for peak-space accounting, including copy-new, growing overwrite, shrinking
  overwrite, delete-first, quarantine-on-same-volume, and insufficient-space cases.
- Tests proving report-only/non-delete actions are not counted as free-space releases.
- Tests proving the 1 MB minimum buffer is enforced after every simulated step.
- Service/HTTP preflight tests proving insufficient-space findings block submission/execution.
- Grouped-job tests proving per-volume aggregation across child folder pairs.
- Presentation tests proving blocking space findings are shown without WPF performing the
  calculation.

### Exit criteria

- Preflight blocks any run that cannot leave at least 1 MB free on each affected destination volume
  throughout the planned schedule.
- The master uses a deterministic Application-owned schedule when ordering affects whether a run can
  fit.
- Explicit approved deletes and shrinking overwrites are the only space-releasing actions considered.
- Submission and service execution cannot bypass the hard destination-space gate.
- Tests cover both blocking and reorder-to-fit paths.

---

## Phase 9.3 — Bounded concurrent staged execution

Status: outstanding. The current master executor is intentionally sequential per action: it stages
one approved payload, waits for endpoint verification/finalization, records the result, and then
moves to the next action. This is safe and simple, but it underuses the intended master/endpoint
pipeline and makes copy and verification appear serialized in the UI.

### Purpose

Allow independent file actions in a reviewed run to overlap safely. The master should be able to
stream a later file to destination-volume staging while the endpoint verifies and finalizes an
earlier file, within a bounded in-flight limit and the destination-space schedule proven by Phase
9.2.

### Engineering work

- Add an Application/master-service execution scheduler that can keep a small, configurable number
  of independent actions in flight while preserving per-action state durability.
- Split the sequential `copy -> ready marker -> endpoint poll -> finalize result` loop into
  explicit pipeline stages: source copy/staging, ready-marker publication, endpoint verification,
  endpoint finalization/result polling, and master-side completion recording.
- Keep safety invariants intact: ready markers are still written only after payload copy completion,
  endpoint finalization still requires destination-local checksum verification, and failed payloads
  remain inspectable.
- Make the in-flight limit peak-space-aware. The scheduler must not launch copies whose combined
  staging pressure violates the Phase 9.2 per-volume free-space proof.
- Define pause/resume/cancel semantics for the pipeline:
  - pause stops launching new work and preserves the current ETA with a paused marker;
  - in-flight safe points may finish or be observed without starting more actions;
  - cancel requests remain durable and prevent new work while allowing cleanup/result recording.
- Extend recovery/reconciliation so service restart can rebuild the pipeline from durable action
  states without double-finalizing or trusting incomplete payloads.
- Update Application-owned ETA calculation to use the pipelined model from
  `docs/AegisSync-Performance-Evaluation-Design.md`: remaining time is based on the slower of the
  remaining copy and verification pipelines plus overhead/finalization, not the serial sum.
- Surface concurrent stage counts in the existing progress snapshot without moving scheduling or ETA
  ownership into WPF.

### User-testable deliverable

During a multi-file run, WPF can show at least one action copying while a previous action is waiting
for endpoint verification/finalization. Progress remains coherent under pause/resume/cancel, and ETA
uses a pipelined estimate instead of assuming copy and verification are always serial.

### Manual test procedure

1. Run a job with several medium or large files and checksum verification enabled.
2. Confirm the run can show simultaneous `CopyingToStaging` and `DestinationVerifying` work.
3. Pause while multiple actions are active and confirm no new actions launch, the ETA keeps its last
   estimate with ` (paused)`, and active safe points settle predictably.
4. Resume and confirm the scheduler continues without duplicate ready markers or duplicate
   finalization.
5. Cancel during overlapping work and confirm the run records durable cancellation/results without
   trusting incomplete payloads.
6. Repeat on a space-constrained destination and confirm the in-flight limit obeys the Phase 9.2
   peak-space calculation.

### What this proves

- AegisSync uses the master/endpoint topology as a real pipeline, not only as a remote verification
  boundary.
- Concurrency does not weaken staging, ready-marker, verification, finalization, or free-space
  safety.
- ETA matches the actual execution model: sequential while execution is sequential, pipelined after
  pipelined execution exists.

### What is still simulated / not implemented

- This phase does not require unbounded parallel copy or verification. The intended implementation
  is deliberately bounded so disks, network shares, and destination volumes remain predictable.
- Cross-job global throttling may remain Phase 14 operational hardening unless needed for the first
  scheduler.

### Automated tests

- Application tests proving the scheduler overlaps independent copy and endpoint-verification work
  without launching beyond the configured in-flight limit.
- Tests proving the scheduler respects Phase 9.2 per-volume peak-space constraints.
- Pause/resume/cancel tests for active and queued pipeline stages.
- Recovery tests proving durable states are reconciled without duplicate ready markers or duplicate
  finalization.
- Progress/ETA tests proving pipelined ETA uses the slower active pipeline plus overhead and that
  WPF only displays the Application-owned snapshot.

### Exit criteria

- Multi-file staged runs can overlap master copy and endpoint verification/finalization.
- The in-flight scheduler is bounded, deterministic, restart-safe, and peak-space-aware.
- Pause, resume, cancel, and recovery remain explicit and inspectable.
- ETA and progress display reflect the pipelined execution model.

---

## Phase 9 — Deep verification

Status: implemented. `DeepVerificationService`, `aegissync verify --profile ... --mode deep-all`,
Markdown/JSON deep-audit reports, WPF profile action, durable master-service wizard task
orchestration, and opt-in large-sample performance-posture coverage are in place.

### Purpose

Let users request a full SHA-256 audit of an entire folder pair, not just files touched by a run.

### Engineering work

- Deep-verify-all verification mode in the verification service.
- CLI flag and WPF control to request deep verification.
- Performance-posture tests on representative sample data, kept out of the default fast suite (`QR-TEST-004`).

### User-testable deliverable

`aegissync verify --profile ... --mode deep-all` and a WPF action that performs the same.

### Manual test procedure

Run deep verify against a known-good and a known-bad fixture; observe explicit slow-mode warning and accurate mismatch reporting.

### What this proves

- Deep verification is treated as slower and deliberate (`SR-VERIFY-004`).
- The verification service can run independently of a sync execution.

### What is still simulated / not implemented

- No automatic remediation; mismatches surface in reports for operator action (repair plans are a later phase).

### Automated tests

- Application: deep-verify finds mismatches on a corrupted fixture.
- Infrastructure: report includes per-file expected/actual hash for mismatches.
- Service/Presentation: WPF-requested deep verification is queued as a durable wizard task and
  writes inspectable report paths.
- Performance posture: representative large-sample test is available behind
  `AEGISSYNC_RUN_PERF_TESTS=1` so the default suite remains fast (`QR-TEST-004`).

### Exit criteria

- A deep audit can be run from CLI and WPF and produces an inspectable report.

---

## Phase 9.1 — Live execution progress and ETA

Status: implemented for the current product surface. The Jobs page shows action counts, one live
row per file based on state-transition events, throttled in-flight copy and endpoint-verification
byte progress, current and last-minute copy/verify throughput, verified-byte progress, and a
cautious structured ETA with confidence/ranges owned by Application/master-service code. Historical
performance remains a later refinement.

### Purpose

Make long-running execution visibly alive and understandable. Users should be able to see what is
happening now, how quickly data is moving, the calmer average speed over the last minute, and a
cautious estimate of time remaining without relying on console logs or interpreting raw state
names.

### Engineering work

- Add lightweight, throttled byte-sampling hooks to streaming copy/hash paths. Counter updates may
  happen per buffer, but published progress must be throttled and compact.
- Add endpoint verification/hash sampling where practical. Verification ETA remains lower confidence
  until enough endpoint-side byte samples or completed-action timings exist.
- Add an Application-owned progress snapshot model for action counts, copied/verified bytes,
  current phase, current MB/s, rolling one-minute MB/s, ETA, and confidence.
- Expose progress snapshots through the master control surface, either by extending the job-status
  DTO or by adding a focused progress endpoint.
- Keep ETA/progress calculation in Application/master-service code. WPF must display the snapshot;
  it must not parse action-event messages or perform long-running work.
- Update the WPF run/details surface to show current MB/s, one-minute average MB/s, ETA, and clear
  `estimating...` states.
- Keep high-frequency per-buffer samples out of append-only action-event logs. Durable logs may
  contain compact, throttled progress samples, not every buffer update.
- Use `docs/AegisSync-Performance-Evaluation-Design.md` as the design guide. Historical
  folder-pair performance and diagnostics are later extensions, not part of this phase.

### User-testable deliverable

While a reviewed run is executing, WPF shows:

- current operation phase;
- files/actions completed, skipped, failed, pending, copying, and verifying;
- bytes copied/verified where known;
- current MB/s for the active phase;
- average MB/s over the last minute;
- estimated time remaining, or `estimating...` when the estimate is not yet trustworthy;
- the existing live one-row-per-file activity view.

### Manual test procedure

1. Create a job with one large file and several small files.
2. Start a reviewed run from WPF.
3. During the large file copy, confirm copied bytes and current copy speed update before the file
   completes.
4. Confirm the one-minute average stabilizes more slowly than the current speed.
5. Confirm ETA begins as `estimating...`, then becomes a cautious approximate value only after
   enough live samples exist.
6. Confirm endpoint verification is labelled distinctly from copying and does not present copied
   bytes as verified before checksum verification succeeds.
7. Pause/resume/cancel while progress is visible and confirm the displayed state remains coherent.
8. Run a many-small-files job and confirm ETA does not rely only on remaining bytes.

### What this proves

- AegisSync can show real live execution progress without moving transfer, hashing, verification,
  or ETA ownership into WPF.
- Live sampling can make a single large in-flight file visibly progress without polluting durable
  event logs with per-buffer records.
- ETA is useful but honest: it improves as samples arrive and admits uncertainty when data is thin.

### What is still simulated / not implemented

- Historical per-folder-pair performance is not required in this phase.
- File-size buckets, anomaly detection, and benchmark commands are later refinements.
- Historical report-level performance comparison remains outside this phase.
- Throttling/low-priority IO remains Phase 14 operational hardening.

### Automated tests

- Application tests for progress snapshot calculation with:
  - one large in-flight file;
  - many small files;
  - mixed workloads;
  - insufficient live samples;
  - skipped and failed actions.
- Tests proving ETA separates copy and endpoint verification work.
- Tests proving current speed and one-minute average use throttled samples and do not require one
  event-log entry per buffer.
- Service contract tests for the progress snapshot endpoint or extended job-status DTO.
- Presentation tests for WPF-facing ViewModel text/properties: current MB/s, one-minute average,
  ETA, `estimating...`, and phase labels.

### Exit criteria

- WPF shows current MB/s, one-minute average MB/s, and ETA during a running job.
- A single large file visibly advances before it completes.
- ETA is never displayed with false precision when insufficient data exists.
- Progress calculation stays outside WPF code-behind/ViewModels except for display projection.
- Focused Application, Service, and Presentation tests cover the new contracts.

---

## Phase 10 — Quarantine and rename-incoming policies

Status: outstanding. The domain contains preparatory policy values, but quarantine and
rename-incoming are not yet executable plan actions or user-facing CLI/WPF workflows.

### Purpose

Provide safer alternatives to deletion and to ambiguous "keep both" wording.

### Engineering work

- Quarantine policy and folder structure that preserves original path (`BR-QUARANTINE-001`).
- Numbered-duplicate rename strategy (`Report (1).pdf`, …) with explicit wording (`BR-RENAME-001`).
- WPF controls and report entries.

### User-testable deliverable

- CLI flag and WPF option to quarantine right-only files instead of reporting them.
- CLI flag and WPF option to rename incoming files instead of overwriting.

### Manual test procedure

Run a plan with a right-only file present, with quarantine enabled. Confirm the file is moved into the quarantine folder, original path preserved.
Run a plan where an incoming file would overwrite a different existing file, with rename-incoming enabled. Confirm `Report (1).pdf` is created without overwriting `Report.pdf`.

### What this proves

- AegisSync never silently deletes (`SR-FILE-002`) and never ambiguously "keeps both."

### What is still simulated / not implemented

- No automated quarantine cleanup; operator decides.

### Automated tests

- Plan generator: quarantine and rename-incoming actions appear only when policy enables them.
- Executor: quarantine and rename operations are recorded in the event log and the report.

### Exit criteria

- Quarantine and rename-incoming flows are exercisable from CLI and WPF with explicit wording in the UI.

---

## Phase 11 — One-way right-to-left

Status: outstanding. `SyncMode.OneWayRightToLeft` exists as a forward-compatible schema value, but
the current planner rejects it and only one-way left-to-right execution is implemented.

### Purpose

Mirror of one-way left-to-right with direction reversed.

### Engineering work

- Plan generator (mirror of Phase 2).
- Local executor + staged executor support for the reversed direction (mirrors of Phase 3 + Phase 5).

### User-testable deliverable

`--mode oneway-rl` for `plan` and `execute`; equivalent option in WPF.

### Manual test procedure

Reverse-direction equivalent of the Phase 5 manual procedure.

### What this proves

- The compare/plan/execute pipeline is direction-agnostic in shape.

### What is still simulated / not implemented

- Still no two-way semantics.

### Automated tests

- Mirror of Phase 2 + Phase 5 tests for the reversed direction.

### Exit criteria

- Reverse-direction plans and runs behave symmetrically and pass the equivalent tests.

---

## Phase 12 — Baseline state for two-way sync

Status: outstanding. No durable baseline schema/store or CLI/WPF baseline workflow is implemented.

### Purpose

Introduce the durable baseline state required before two-way sync can be implemented safely.

### Engineering work

- Baseline schema (`BR-TWOWAY-001`).
- Initialization run that captures the current state of both sides as the baseline.
- Verified-only baseline updates (`BR-TWOWAY-004`).

### User-testable deliverable

- `aegissync baseline init --profile ...`
- `aegissync baseline show --profile ...`
- WPF surface to initialize and view baselines.

### Manual test procedure

Initialize a baseline on a small folder pair; verify the baseline file contents; modify one side; rerun baseline update and confirm only verified changes are accepted.

### What this proves

- Baseline state is durable, inspectable, and updated only via verified state changes.

### What is still simulated / not implemented

- No two-way plan generation yet (Phase 13).

### Automated tests

- Baseline writer/reader round-trip.
- Baseline update rejects unverified changes.

### Exit criteria

- Baseline state can be initialized, viewed, and safely updated from CLI and WPF.

---

## Phase 13 — Two-way plan generation and execution

Status: outstanding. `SyncMode.TwoWay`, conflict policy, and directional approval values exist as
schema hooks, but two-way planning, conflict resolution, execution, and reports are not implemented.

### Purpose

Add two-way synchronization with explicit conflict records.

### Engineering work

- Two-way plan generator (`BR-TWOWAY-002`, `BR-TWOWAY-003`).
- Conflict records first-class in the plan.
- Executor support for two-way actions, including conflict resolution choices recorded in the event log.

### User-testable deliverable

`--mode twoway` for `plan` and `execute`; WPF surfaces conflicts and resolution choices explicitly.

### Manual test procedure

Modify both sides between two scans; produce a two-way plan; confirm conflicts are listed; resolve each conflict explicitly; execute; confirm the report records each resolution.

### What this proves

- Two-way sync requires baseline state and never silently loses changes.

### What is still simulated / not implemented

- Three-way and N-way sync remain out of scope.

### Automated tests

- Two-way plan generator: every conflict appears as an explicit conflict record; no silent winner.
- Executor: each conflict resolution is recorded in the event log with the user's choice.

### Exit criteria

- Two-way plans can be reviewed and executed with explicit conflicts; tests cover the conflict matrix.

---

## Phase 14 — Operational hardening

Status: outstanding with partial prerequisites. The console service host, pairing helpers, launch
profiles, WPF reports surface, and safety primitives exist, but production installation,
deployment-time pairing bundles, service-account/ACL hardening, throttling, retention policy, and
installer/bootstrap tests are not implemented.

### Purpose

Production-grade behavior: generated endpoint setup packages, deployment-time pairing,
throttling, low-priority IO, report history UX, conservative cleanup policy, operational progress
polish beyond Phase 9.1, Windows-service installation, ACLs, and service-account configuration.

### Engineering work

- Throttling and low-priority mode (`QR-OPS-004`).
- Conservative cleanup policy for `abandoned/` and old reports (`SR-STAGE-008`).
- Report history view in WPF.
- Master/UI installer that installs the local UI and master service, asks for the endpoint
  machine, generates endpoint-specific bootstrap material, and writes master-side pairing config.
- Static Endpoint-service Installation Wizard plus generated endpoint-specific pairing bundle that
  can be placed locally or on a file share for the endpoint computer. The installer executable does
  not need to be generated at runtime.
- Endpoint installer bootstrap mode:
  - inert until paired;
  - no ready-marker processing, hashing, finalization, or job execution before pairing;
  - accepts only the generated bootstrap material;
  - may import a generated one-time bootstrap token from the endpoint-specific pairing bundle;
  - must not rely on a universal bootstrap secret compiled into the generic installer;
  - writes local endpoint config with the real pairing key and tight ACLs;
  - disables bootstrap mode after successful pairing.
- Windows-service installation tooling.
- No AegisSync general remote-command channel. Optional future remote deployment convenience may
  use generated setup packages plus explicit Windows administration tooling, not endpoint job
  execution privileges.
- Operational documentation.

### User-testable deliverable

A deployable master and endpoint service pair installable as Windows services on FIREBIRD and AEGIS
respectively. The master-side installer can generate an endpoint-specific pairing bundle to carry
with the static endpoint installer; the endpoint remains inert until that bundle completes pairing.
Throttling controls and a polished report history view are included.

### Manual test procedure

Install the master service on FIREBIRD and the endpoint service on AEGIS; run a real multi-terabyte job at off-peak hours with throttling enabled;
confirm UI responsiveness, report history navigation, and conservative cleanup.

### What this proves

- AegisSync is operationally suitable for the target FIREBIRD/AEGIS workload, not only test-fixture sized data.
- Pairing keys are generated during deployment and never compiled into binaries.
- Endpoint setup cannot be hijacked into a general remote execution surface.

### What is still simulated / not implemented

- Anything not explicitly scoped above stays out.

### Automated tests

- Throttling unit tests.
- Cleanup policy unit tests (no automatic deletion of unverified data).
- Installer/bootstrap state-machine tests proving an unpaired endpoint cannot process jobs.

### Exit criteria

- A real multi-terabyte FIREBIRD → AEGIS run completes with generated deployment pairing,
  throttling, reports, and conservative cleanup as designed.

---

## 13. Phase-classification reference

| Phase | Internal engineering gate | User-testable deliverable      | Automated-test gate     | Manual-test gate | Production hardening |
|-------|---------------------------|--------------------------------|-------------------------|------------------|----------------------|
|  0    |           ✓               |           –                    |          ✓              |         –        |         –            |
|  1    |           ✓               |           ✓                    |          ✓              |         ✓        |         –            |
|  2    |           ✓               |           ✓                    |          ✓              |         ✓        |         –            |
|  3    |           ✓               | ✓ (first practical milestone)  |          ✓              |         ✓        |         –            |
|  4    |           ✓               |           ✓                    |          ✓              |         ✓        |         –            |
|  5    |           ✓               |           ✓                    |          ✓              |         ✓        |         –            |
|  6    |           ✓               |           ✓                    | ✓ (smoke + composition) |         ✓        |         –            |
|  7    |           ✓               | ✓ (second practical milestone) |          ✓              |         ✓        |      partial         |
|  8    |           ✓               | ✓ (third practical milestone)  |          ✓              |         ✓        |         –            |
|  9    |           –               |           ✓                    |          ✓              |         ✓        |         –            |
|  9.1  |           ✓               |           ✓                    |          ✓              |         ✓        |         –            |
|  9.2  |           ✓               |           ✓                    |          ✓              |         ✓        |         –            |
| 10    |           –               |           ✓                    |          ✓              |         ✓        |         –            |
| 11    |           –               |           ✓                    |          ✓              |         ✓        |         –            |
| 12    |           –               |           ✓                    |          ✓              |         ✓        |         –            |
| 13    |           –               |           ✓                    |          ✓              |         ✓        |         –            |
| 14    |           –               |           ✓                    |          ✓              |         ✓        |         ✓            |

## 14. Decisions deferred to the phase that needs them

- **CLI parsing library** (Phase 1) — default suggestion: `System.CommandLine`. Alternative: `Spectre.Console.Cli`.
- **DI and hosting** (Phase 1 and Phase 6) — default suggestion: `Microsoft.Extensions.Hosting` and `Microsoft.Extensions.DependencyInjection` in both the CLI and the service host.
- **Logging** (Phase 1 onward) — default suggestion: `Microsoft.Extensions.Logging` with a simple console provider initially.
- **Phase 6 control handshake** — default suggestion: file-based handshake (master watches a submission folder) to keep the protocol inspectable while Windows-service hosting matures.
- **Phase 8 control channel** — default suggestion: localhost HTTP plus a small JSON contract, because it is easier to debug and test than named pipes. Alternative: named pipes.
- **MVVM helper** (Phase 8) — default suggestion: `CommunityToolkit.Mvvm`. Alternative: hand-rolled `INotifyPropertyChanged` + `ICommand`.
- **Hash algorithm beyond SHA-256** (after Phase 9) — adopt `BLAKE3` only if SHA-256 throughput proves to be a measured bottleneck.
- **Shared test support** — extract `AegisSync.TestSupport` only when more than one test project needs the same fakes.

None of these change phase shape; each is a small spike inside its phase.

## 15. Risk register

- **Two-way sync complexity** — delay two-way sync; require baseline state; surface conflicts explicitly.
- **Accidental deletion** — no silent deletion; destructive operations must be explicit planned
  actions accepted by the user or automation policy.
- **Ransomware propagation** — detect suspicious mass overwrites/deletes/extension changes before
  execution; block or escalate instead of silently propagating damage to backup sets.
- **Files changing during sync** — capture metadata before and after reads; revalidate before copy; mark unstable files (`SR-FILE-003`).
- **Destination volume exhaustion** — preflight must model destination-volume staging peaks, preserve
  a hard 1 MB free-space buffer after every scheduled step, and block execution when no safe schedule
  exists.
- **Network verification bottleneck** — use endpoint hashing; transfer manifests and result files instead of destination content (`QR-NET-001`).
- **Overbuilding** — focus first on verified one-way sync; defer service host, control channel, and WPF until the engine works.
- **Partial copy artifacts** — stage payloads; use ready markers; finalize only after checksum verification.
- **Service coordination complexity** — use simple file-based job folders first; persist per-action state; make every state transition inspectable.
- **WPF code-behind growth** — keep all non-view logic in `AegisSync.Presentation`; reserve `AegisSync.Presentation.Wpf` for Views, App startup, and composition.

## 16. Testing approach

- **Narrow, contract-oriented tests** for value objects and safety-critical primitives: `RelativeFilePath`, IDs, checksums, staging names, ready-marker identifiers, action states, and path normalization. These assert invariants, rejection rules, normalization, equality/hash semantics, and safety behavior. They do not pin internal call order or trivial DTO structure.
- **Broader workflow tests** for `scan → compare → plan → execute → verify` and for the staged transfer protocol. These assert observable artifacts (manifests, plans, event logs, result files, reports) end-to-end.
- **No brittle private-implementation tests.** Tests describe contracts and outcomes, not the internal sequence of calls.
- **Safety rules are encoded as tests as soon as the code they protect exists** (`SR-*`, `BR-*`, `UI-*`). When a phase introduces a new safety property, its tests land in the same phase.
