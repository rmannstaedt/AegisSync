# AegisSync Staged Implementation Plan

## 1. Guiding strategy

Build AegisSync in small, testable slices. Each step is buildable and verified before the next starts. Engine correctness comes first; service hosting and WPF arrive only after the engine works end-to-end locally and in-process.

Strategy:

1. Stand up the solution layout and test infrastructure.
2. Build the domain primitives.
3. Build Application abstractions and Infrastructure implementations behind them.
4. Drive the early engine from both `xUnit` tests and `AegisSync.Cli`.
5. Reach a local verified one-way sync end-to-end without services or WPF.
6. Introduce staging, ready markers, and an endpoint service in-process, then split it across a service host.
7. Add a UI-to-service control channel and the WPF presentation layer on top of a working engine.
8. Layer in advanced safety features and two-way synchronization last.

The first stable release targets verified one-way synchronization. Two-way synchronization is later and requires stored baseline state.

## 2. Plan principles

- One slice at a time, each slice buildable and tested before the next starts.
- Every Application abstraction has at least one Infrastructure implementation and one in-memory fake used by tests.
- xUnit tests grow alongside production code from Phase 0; `AegisSync.Cli` grows alongside from Phase 4.
- Every phase has a single explicit exit gate.
- Safety invariants from `docs/AegisSync-SafetyRequirements.md` are encoded as tests as soon as the code they protect exists.
- Service hosting (Windows service, IPC, WPF) only appears after the engine works end-to-end locally.
- Cross-cutting decisions (MVVM helper, CLI parsing library, control-channel transport) are deferred to the phase that needs them.

## 3. Project structure

Physical layout under the repository root:

```text
AegisSync/
  AegisSync.slnx
  Directory.Build.props
  README.md
  AGENTS.md
  CLAUDE.md
  docs/
  .ai/

  src/
    AegisSync.Domain/                 net10.0
    AegisSync.Application/            net10.0
    AegisSync.Infrastructure/         net10.0
    AegisSync.Cli/                    net10.0       (console executable)
    AegisSync.Service/                net10.0       (console-runnable Windows service host)
    AegisSync.Presentation/           net10.0       (ViewModels and presentation state)
    AegisSync.Presentation.Wpf/       net10.0-windows  (WPF executable and composition root)

  tests/
    AegisSync.Domain.Tests/           xUnit
    AegisSync.Application.Tests/      xUnit
    AegisSync.Infrastructure.Tests/   xUnit
    AegisSync.Presentation.Tests/     xUnit   (added in Phase 19)
    AegisSync.Service.Tests/          xUnit   (added when service logic becomes non-trivial)
    AegisSync.Cli.Tests/              xUnit   (added when CLI parsing or process-level behaviour becomes non-trivial)
```

Test framework: xUnit. MVVM helper, CLI parser, DI/hosting, and control-channel transport are noted as deferred decisions in section 30.

## 4. Three large milestones

1. **Local verified one-way sync** (Phases 0–12). No services, no WPF, no network. Driven by tests and the CLI.
2. **Staged transfer with master and endpoint** (Phases 13–17). Runs in-process first; then split across two service-host processes; then resumable.
3. **UI on top of a working engine** (Phases 18–21). Control channel, ViewModels, WPF executable, end-to-end UI run.

Phases 22 onward are advanced features.

## 5. Phase 0 — Repository bootstrap

Objective: replace the placeholder root project with the new src/tests layout and establish the test rhythm.

Steps:

- 0.1 Add `Directory.Build.props` with `TargetFramework` defaulting unset (each project sets its own), `Nullable=enable`, `ImplicitUsings=enable`, and `LangVersion=latest`.
- 0.2 Remove the empty `AegisSync.csproj` at the repository root (no source, no entry point). The WPF executable is rebuilt as `AegisSync.Presentation.Wpf` in Phase 20.
- 0.3 Create `src/AegisSync.Domain/AegisSync.Domain.csproj` (`net10.0`, class library).
- 0.4 Create `tests/AegisSync.Domain.Tests/AegisSync.Domain.Tests.csproj` (xUnit, `net10.0`) and add one passing trivial test.
- 0.5 Update `AegisSync.slnx` to reference both new projects.

Exit: `dotnet build AegisSync.slnx` and `dotnet test AegisSync.slnx` both succeed.

## 6. Phase 1 — Domain primitives

Objective: introduce the value types and enums the rest of the engine will compose against.

Steps:

- 1.1 `RelativeFilePath` value object with slash normalization, traversal rejection, and case-insensitive equality semantics suitable for Windows.
- 1.2 Enums: `SyncMode`, `CompareMode`, `VerificationMode`, `DeletePolicy`, `ConflictPolicy`.
- 1.3 `FolderPair`, `EndpointDefinition`, `SyncProfile`.
- 1.4 Manifest record types: `ManifestHeader`, `ManifestFileEntry`, `ManifestErrorEntry`, `ManifestFooter`.
- 1.5 Unit tests in `AegisSync.Domain.Tests` covering all value-object invariants and equality semantics.

Exit: Domain compiles standalone with zero infrastructure references; invariants covered by tests.

## 7. Phase 2 — Application abstractions

Objective: define the ports the rest of the engine depends on.

Steps:

- 2.1 Create `src/AegisSync.Application/AegisSync.Application.csproj` (`net10.0`) referencing Domain.
- 2.2 Create `tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj` (xUnit, `net10.0`).
- 2.3 Define ports: `IFileSystemReader`, `IHashCalculator`, `IClock`, `IManifestWriter`, `IManifestReader`, plus a small cancellation context helper.
- 2.4 Add in-memory fakes in `AegisSync.Application.Tests` for each port. If Infrastructure tests later need the same fakes, extract a small `AegisSync.TestSupport` shared project at that point.

Exit: Application compiles with zero file-system or JSON dependencies; fakes drive Domain logic through the ports in tests.

## 8. Phase 3 — Infrastructure scaffold and metadata manifest

Objective: produce a real JSONL metadata manifest on disk.

Steps:

- 3.1 Create `src/AegisSync.Infrastructure/AegisSync.Infrastructure.csproj` (`net10.0`) referencing Application and Domain.
- 3.2 Create `tests/AegisSync.Infrastructure.Tests/AegisSync.Infrastructure.Tests.csproj` (xUnit, `net10.0`).
- 3.3 Implement `FileSystemReader` that enumerates a directory and captures relative path, size, and last-modified UTC timestamp. Streaming, cancellable.
- 3.4 Implement JSONL `ManifestWriter` (progressive flush after each record) and `ManifestReader`.
- 3.5 Manifest comparison detects case-only relative-path collisions and reports them as unsafe.
- 3.6 Integration tests against temporary directories with a disposable `TempDirectory` fixture.

Exit: Given a folder, produce a valid JSONL metadata manifest. Round-trip read produces equal records.

## 9. Phase 4 — CLI bootstrap and `scan`

Objective: stand up `AegisSync.Cli` and expose the first command. No CLI test assembly yet.

Steps:

- 4.1 Create `src/AegisSync.Cli/AegisSync.Cli.csproj` (`net10.0`, console executable).
- 4.2 Decision spike: select CLI parsing library (default suggestion: `System.CommandLine`).
- 4.3 Composition root wires Application and Infrastructure.
- 4.4 Implement `aegissync scan <folder> --out <file.jsonl>`.
- 4.5 Cover the underlying scan/write services in `AegisSync.Application.Tests` and `AegisSync.Infrastructure.Tests`; do not introduce `AegisSync.Cli.Tests` yet.

Exit: CLI invocation produces the same manifest as the unit-tested writer on a sample tree.

## 10. Phase 5 — Streaming SHA-256 and changed-during-read detection

Objective: add content hashing and trust invalidation.

Steps:

- 5.1 `StreamingSha256HashCalculator` using `IncrementalHash`; async; cancellable; large buffers.
- 5.2 Capture size and modified timestamp before and after read; emit `Unstable` status when they differ.
- 5.3 Extend manifest record with optional checksum and status enum.
- 5.4 Extend the `scan` command with `--hash`.
- 5.5 Tests: deterministic hash for known bytes; change-during-read by mutating a file after the stream is opened (`SR-FILE-003`).

Exit: `scan --hash` produces checksum manifests; changed-during-read paths are covered.

## 11. Phase 6 — Manifest comparison

Objective: produce a structured diff from two manifests.

Steps:

- 6.1 Diff result types in Application: `OnlyInLeft`, `OnlyInRight`, `Different`, `Same`, `Unstable`.
- 6.2 `FastComparer` (relative path + size + modified timestamp). Encode the absence of filesize-only mode as an explicit test (`BR-COMPARE-002`).
- 6.3 `ChecksumComparer` (relative path + size + checksum).
- 6.4 CLI `aegissync compare --left a.jsonl --right b.jsonl --mode fast|checksum`.

Exit: Scan two trees, compare, and the resulting diff matches a hand-built expected set on integration fixtures.

## 12. Phase 7 — One-way left-to-right plan generation

Objective: turn a diff into a reviewable plan.

Steps:

- 7.1 Domain types: `SyncAction`, `ActionReason`, `SyncPlan` (immutable).
- 7.2 `OneWayLeftToRightPlanGenerator` for `VerifyOnly` and `OneWayLeftToRight`.
- 7.3 JSON plan persistence (versioned schema).
- 7.4 CLI `aegissync plan --left ... --right ... --mode oneway-lr --out plan.json`.
- 7.5 Safety tests: deletion actions never appear by default (`BR-DELETE-001`); authoritative side never targeted (`BR-ONEWAY-004`); right-only files become `Report` actions (`BR-ONEWAY-003`).

Exit: Plan generator covered by tests for `BR-PLAN-001..004`, `BR-ONEWAY-001..004`, `BR-DELETE-001`.

## 13. Phase 8 — Profile storage

Objective: save and load sync profiles.

Steps:

- 8.1 Profile JSON format with `schemaVersion`.
- 8.2 `IProfileRepository` in Application; JSON implementation in Infrastructure.
- 8.3 CLI `aegissync profile new|show|validate`.
- 8.4 Validation tests: paths exist, no nested left-inside-right or right-inside-left, no duplicate pair IDs.

Exit: Round-trip save/load; validation tests cover unsafe nesting and duplicate-pair cases.

## 14. Phase 9 — Preflight checks

Objective: stop unsafe or impossible runs before compare.

Steps:

- 9.1 `PreflightService` with severities `Error`, `Warning`, `Info`.
- 9.2 Checks: path existence and accessibility, nested-path hazards, writable staging/job/report directories, free space estimate where calculable, endpoint availability stubs (real check arrives in Phase 16).
- 9.3 CLI `aegissync preflight --profile ...`.
- 9.4 Tests for each failure category.

Exit: Bad profiles produce structured preflight output; only `Error`-free profiles proceed to compare in downstream code paths.

## 15. Phase 10 — Durable job state

Objective: persist enough state to reconstruct a job after restart.

Steps:

- 10.1 Job folder layout under `%ProgramData%\AegisSync\Jobs\<runId>\` (`job.json`, `plan.json`, `action-events.jsonl`, `current-state.json`, `logs/`, `reports/`).
- 10.2 Append-only `IActionEventLog` writer and reader.
- 10.3 `IJobStore` for create, load, list.
- 10.4 Current-state reconstruction by replaying events.
- 10.5 Crash-resume tests: write partial event logs, reload, assert per-action states.

Exit: A job survives process restart; reconstruction matches expected per-action state on every covered scenario.

## 16. Phase 11 — Local in-process executor

Objective: run an approved plan against two local folders with all safety properties intact.

Steps:

- 11.1 `LocalSyncExecutor` in Application; executes approved actions against two local folders.
- 11.2 Safe copy strategy: write to per-action staging file, hash while writing, atomic rename to final.
- 11.3 Pre-action source revalidation (size and mtime); skip and record if changed (`SR-FILE-003`).
- 11.4 Per-action error capture; the run continues unless structurally blocked (`SR-FILE-005`).
- 11.5 Post-copy SHA-256 verification of created or modified files (default mode, `SR-VERIFY-002`).
- 11.6 CLI `aegissync execute --plan plan.json`.
- 11.7 End-to-end test: scan → compare → plan → execute → verify on temporary directories.

Exit: **First practical milestone.** Local verified one-way sync works fully without UI or service. All SR-FILE and SR-VERIFY rules touched here are covered by tests.

## 17. Phase 12 — Reports v1

Objective: every job leaves a readable record.

Steps:

- 12.1 Application report model with run-level summary and per-action detail.
- 12.2 Markdown report writer in Infrastructure.
- 12.3 JSON report writer for machine consumption.
- 12.4 CLI `aegissync report --job <runId>`.

Exit: Every executed job produces a Markdown report and a JSON report; tests assert counts agree with plan/execution state.

## 18. Phase 13 — Staging and ready marker protocol

Objective: introduce the staging discipline that makes endpoint verification possible. Still in-process; the executor switches paths in Phase 15.

Steps:

- 13.1 Staging root configuration (per-volume; layout `.AegisSyncStaging\{incoming,working,failed,abandoned,logs}`).
- 13.2 Staged payload name generator (`<runId>.<actionId>.<sanitized>.aegissync-part`) (`SR-STAGE-002`, `SR-STAGE-003`).
- 13.3 Ready marker schema (run id, action id, operation, paths, hashes, finalization policy).
- 13.4 Ready marker writer: write `*.tmp`, atomic rename to `*.ready.json` (`SR-STAGE-005`, `SR-STAGE-006`).
- 13.5 Ready marker reader and validator.
- 13.6 Tests: partial payload without marker is ignored (`SR-STAGE-004`); atomic publication observed under simulated crash.

Exit: Ready marker protocol works in isolation; staging directory invariants enforced.

## 19. Phase 14 — In-process endpoint service

Objective: implement endpoint-side verification and finalization as a plain object.

Steps:

- 14.1 `IEndpointService` in Application: claim marker, check allowlist, hash locally, finalize, write result.
- 14.2 In-process job-folder watcher (polling loop is acceptable initially).
- 14.3 Path allowlist enforcement, rejected before any I/O (`SR-ENDPOINT-002`).
- 14.4 Failed area writer: `failed/<runId>/<actionId>/{payload.aegissync-failed, failure.json}` (`SR-STAGE-007`).
- 14.5 Completed result writer.
- 14.6 Tests covering each safety branch (mismatch, allowlist violation, missing marker, destination precondition change).

Exit: Endpoint runs as a plain class in tests; all `SR-ENDPOINT-001..005` paths covered.

## 20. Phase 15 — Master and endpoint coordination, still in-process

Objective: replace the direct local executor path with the staged transfer path.

Steps:

- 15.1 `StagedTransferExecutor` in Application that writes staged payload + ready marker, then awaits endpoint result.
- 15.2 Endpoint processes the marker and writes a completed or failed result; master reads it and updates job state.
- 15.3 End-to-end test exercising the full ready-marker round-trip without a service host.

Exit: A job traverses `Approved → CopyingToStaging → CopiedToStaging → DestinationVerifying → Finalized` with all transitions in the event log.

## 21. Phase 16 — Service host

Objective: run master and endpoint roles as separate processes.

Steps:

- 16.1 Create `src/AegisSync.Service/AegisSync.Service.csproj` (`net10.0`, console-runnable; `Microsoft.Extensions.Hosting`).
- 16.2 Role selection: `--role master|endpoint --console`.
- 16.3 Configuration loading under `%ProgramData%\AegisSync\Config`.
- 16.4 Manual two-process smoke test on one machine, pointing master and endpoint at the same local folders that simulate SMB shares.
- 16.5 Defer `AegisSync.Service.Tests` until orchestration, resume, ready markers, or endpoint handling become non-trivial (likely Phase 17).

Exit: The Phase 15 end-to-end test runs across two processes against shared folders.

## 22. Phase 17 — Job-level resume

Objective: survive service or machine interruption.

Steps:

- 17.1 Startup recovery scans non-terminal jobs and rebuilds action state from the event log.
- 17.2 Reconcile pending endpoint results from `completed/` and `failed/`.
- 17.3 Retry interrupted transfers from the beginning; abandon stale staged payloads under a conservative policy (`SR-JOB-004`, `SR-STAGE-008`).
- 17.4 Add `tests/AegisSync.Service.Tests/` at this point and exercise master-service recovery directly.
- 17.5 Resume tests: kill the in-process master mid-transfer and mid-verify, restart, assert correct outcome.

Exit: **Second practical milestone.** Verified staged transfer with resume works across two processes.

## 23. Phase 18 — UI-to-service control channel

Objective: give the UI a way to control the master service.

Steps:

- 18.1 Decision spike: select transport. Default suggestion is localhost HTTP plus a small JSON contract, since it is easier to debug and test than named pipes.
- 18.2 Master service exposes: submit plan, start, pause, resume, cancel, retry, list jobs, status, list reports.
- 18.3 Client SDK in Application (or a small `AegisSync.Client` library if the surface grows).
- 18.4 Tests drive the channel via a real local-loopback host inside `AegisSync.Service.Tests`.

Exit: Every UI command targets a tested endpoint on the master service.

## 24. Phase 19 — Presentation layer (no WPF yet)

Objective: build the ViewModels in a non-Windows project that can be unit-tested without WPF.

Steps:

- 19.1 Create `src/AegisSync.Presentation/AegisSync.Presentation.csproj` (`net10.0`) referencing Application and the client SDK.
- 19.2 Create `tests/AegisSync.Presentation.Tests/AegisSync.Presentation.Tests.csproj` (xUnit, `net10.0`).
- 19.3 Decision spike: select MVVM helper (default suggestion: `CommunityToolkit.Mvvm` for source-generated observable properties and relay commands).
- 19.4 ViewModels: profile editor, folder pair editor, compare, plan review with filtering, service status, report list.
- 19.5 ViewModel tests covering state, commands, filtering, and warning visibility (`UI-PLAN-*`, `UI-WARN-*`, `UI-STATUS-*`).

Exit: ViewModels are covered without any WPF dependency.

## 25. Phase 20 — WPF executable

Objective: create the WPF executable and composition root.

Steps:

- 20.1 Create `src/AegisSync.Presentation.Wpf/AegisSync.Presentation.Wpf.csproj` (`net10.0-windows`, `OutputType=WinExe`, `UseWPF=true`).
- 20.2 Composition root: wire DI container, client SDK, and ViewModels.
- 20.3 Minimal Views for profile management, compare, and plan review.
- 20.4 Show master service connection status.
- 20.5 Manual smoke: load a profile, run compare, see the plan in the UI.
- 20.6 No `AegisSync.Presentation.Wpf.Tests` — keep most UI logic in `AegisSync.Presentation` and avoid early UI automation.

Exit: WPF skeleton loads a profile, runs compare via the master service, and displays the plan.

## 26. Phase 21 — Execution and monitoring in the UI

Objective: drive a full verified run from WPF.

Steps:

- 21.1 Submit approved plan to master service from the UI (`UI-EXEC-002`).
- 21.2 Live per-action progress with stage indicators (`UI-STATUS-001..004`).
- 21.3 Pause, resume, cancel, retry controls wired to the channel (`UI-EXEC-004`).
- 21.4 Open report command (`UI-REPORT-001`).

Exit: **Third practical milestone.** Full verified one-way run is driven from WPF.

## 27. Phase 22 — Deep verification

Objective: hash all files in enabled folder pairs.

Steps:

- 22.1 Deep-verify-all verification mode in the verification service and CLI.
- 22.2 Performance posture tests on representative sample data (kept out of the default fast suite per `QR-TEST-004`).

Exit: Users can request a full checksum audit with clear progress and explicit slowness messaging.

## 28. Phase 23 — Quarantine and rename incoming

Objective: provide safer alternatives to deletion and overwrite ambiguity.

Steps:

- 23.1 Quarantine policy and folder structure preserving original path (`BR-QUARANTINE-001`).
- 23.2 Numbered-duplicate rename strategy (`Report (1).pdf`, etc.) with explicit wording (`BR-RENAME-001`).
- 23.3 UI controls and report entries for these actions.

Exit: Users can preserve existing files and incoming variants without ambiguous "keep both" wording.

## 29. Further phases

- **Phase 24** — One-way right-to-left: mirror of plan generation (Phase 7), local executor (Phase 11), and staged executor (Phase 15) with direction reversed.
- **Phase 25** — Baseline state for two-way sync: schema, initialization run, verified-only baseline updates (`BR-TWOWAY-001`, `BR-TWOWAY-004`).
- **Phase 26** — Two-way plan generation and execution with explicit conflict records (`BR-TWOWAY-002`, `BR-TWOWAY-003`).
- **Phase 27** — Operational hardening: throttling, low-priority mode, report history, conservative cleanup policy (`QR-OPS-004`, `SR-STAGE-008`), progress UX polish.

## 30. Decisions deferred to the phase that needs them

- **CLI parsing library** (Phase 4) — default suggestion: `System.CommandLine`. Alternative: `Spectre.Console.Cli`.
- **DI and hosting** (Phase 4 and Phase 16) — default suggestion: `Microsoft.Extensions.Hosting` and `Microsoft.Extensions.DependencyInjection` in both the CLI and the service host.
- **Logging** (Phase 4 onward) — default suggestion: `Microsoft.Extensions.Logging` with a simple console provider initially.
- **Control-channel transport** (Phase 18) — default suggestion: localhost HTTP plus a small JSON contract. Alternative: named pipes.
- **MVVM helper** (Phase 19) — default suggestion: `CommunityToolkit.Mvvm`. Alternative: hand-rolled `INotifyPropertyChanged` + `ICommand`.
- **Hash algorithm beyond SHA-256** (after Phase 22) — adopt `BLAKE3` only if SHA-256 throughput proves to be a measured bottleneck.
- **Shared test support** — extract `AegisSync.TestSupport` only when more than one test project needs the same fakes.

None of these change phase shape; each is a small spike inside its phase.

## 31. Recommended milestones

### First practical milestone (Phase 12)

```text
AegisSync can scan two local folders, compare them, generate a one-way left-to-right plan, create a durable job, execute missing/changed file copies through the in-process executor, verify copied files with checksums, and produce Markdown and JSON reports. No WPF, no service host, no network.
```

### Second practical milestone (Phase 17)

```text
AegisSync can perform staged FIREBIRD-to-AEGIS transfer with master and endpoint services running as separate processes. Ready markers, endpoint-local verification, endpoint-side finalization, failed payload handling, and job-level resume all work. No WPF.
```

### Third practical milestone (Phase 21)

```text
AegisSync can perform the same verified one-way workflow from a saved profile through a WPF GUI driven by the local control channel.
```

## 32. Risk register

- **Two-way sync complexity** — delay two-way sync; require baseline state; surface conflicts explicitly.
- **Accidental deletion** — no deletion by default; prefer report or quarantine; require explicit user action for deletion.
- **Files changing during sync** — capture metadata before and after reads; revalidate before copy; mark unstable files (`SR-FILE-003`).
- **Network verification bottleneck** — use endpoint hashing; transfer manifests and result files instead of destination content (`QR-NET-001`).
- **Overbuilding** — focus first on verified one-way sync; defer service host, control channel, and WPF until the engine works.
- **Partial copy artifacts** — stage payloads; use ready markers; finalize only after checksum verification.
- **Service coordination complexity** — use simple file-based job folders first; persist per-action state; make every state transition inspectable.
- **WPF code-behind growth** — keep all non-view logic in `AegisSync.Presentation`; reserve `AegisSync.Presentation.Wpf` for Views, App startup, and composition.
