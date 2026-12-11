# Phase 8 — WPF control surface: design notes

Archived: historical first-cut UI/control-channel planning notes. Current behavior belongs in
`docs/PROJECT-GUIDE.md`, `docs/AegisSync-SystemArchitecture.md`, `docs/AegisSync-UIBehaviour.md`,
and `.agents/context/decisions.md`.

Status: implemented first cut; several surface/layout details are now historical. The current WPF
shell is Jobs-hub centered and no longer uses a prominent left navigation rail or primary Reports
page, though the underlying ViewModels and report/task inspection surfaces still exist.
Companion ADRs: ADR-014 (HTTP+JSON), ADR-015 (CommunityToolkit.Mvvm), ADR-016 (soft pause).

These notes are the design substrate for Phase 8 of `docs/AegisSync-ImplementationPlan.md` and `docs/AegisSync-UIConcept.md`.
They are precise about the control-channel contract, the ViewModel skeleton, and the scope boundaries of "first cut" Phase 8 so
the WPF executable can ship a coherent demo without overreaching.

## 1. Scope (first cut)

Per UIConcept §9, the buildable Phase 8 surface is:

- Service status banner (master + endpoint reachability).
- Jobs page (list + details + events + report tab).
- New-Job wizard (Pairs → Preflight → Compare → Plan review → Submit).
- Job definitions page (saved definitions backed by profile JSON).
- Historical first-cut report history list. Current UI prefers contextual report access from the
  selected job/run.

Out of scope for Phase 8:

- Mirror 2 → 1, two-way sync, quarantine, rename-incoming (later engine phases).
- Embedded markdown report viewer (use "Open file" + "Open folder" instead).
- Throttling / settings page (Phase 14).
- Windows-service installer for master/endpoint hosts (Phase 14).

## 2. Control-channel contract (ADR-014)

Master service binds Kestrel on `http://127.0.0.1:<port>` (loopback only).
The port is configurable via `--http-port` on `AegisSync.Service --role master`.

All endpoints use `application/json` request/response bodies and `System.Text.Json` with camelCase + `JsonStringEnumConverter`.

| Method | Path                         | Body          | Response                                                 | Notes                                                                                         |
|--------|------------------------------|---------------|----------------------------------------------------------|-----------------------------------------------------------------------------------------------|
| GET    | `/health`                    | —             | `{ "status": "ok", "role": "master", "version": "..." }` | Cheap.                                                                                        |
| GET    | `/jobs`                      | —             | `JobSummaryDto[]`                                        | All jobs newest-first.                                                                        |
| GET    | `/jobs/{runId}`              | —             | `JobStatusDto`                                           | Includes per-action state counts and overall status.                                          |
| GET    | `/jobs/{runId}/events`       | `?since=<idx>`| `ActionEventDto[]`                                       | Replays `action-events.jsonl`. `since` is the last event index seen.                          |
| GET    | `/jobs/{runId}/report`       | —             | `RunReport` JSON (Reports v3)                            | 404 if not yet written.                                                                       |
| POST   | `/jobs/submit`               | `SubmitDto`   | `{ "runId": "...", "submitFile": "..." }`                | Writes `*.submit.json` to the file-based queue; the master watcher picks it up.               |
| POST   | `/jobs/{runId}/cancel`       | —             | `{ "runId": "...", "outcome": "cancel-requested" }`      | Sets a per-job cancel flag via `IJobPauseController`; the executor honors it between actions. |
| POST   | `/jobs/{runId}/pause`        | —             | `{ "runId": "...", "paused": true }`                     | Soft pause (ADR-016).                                                                         |
| POST   | `/jobs/{runId}/resume`       | —             | `{ "runId": "...", "paused": false }`                    |                                                                                               |

Errors use HTTP status + `{ "error": "...", "detail": "..." }`. 404 for unknown runId, 400 for malformed request, 500 for server-side exceptions.

## 3. IMasterControlClient port

```csharp
public interface IMasterControlClient
{
    Task<MasterHealth> GetHealthAsync(CancellationToken ct = default);
    Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken ct = default);
    Task<JobStatusDto?> GetJobAsync(string runId, CancellationToken ct = default);
    Task<IReadOnlyList<ActionEventDto>> GetEventsAsync(string runId, int since = 0, CancellationToken ct = default);
    Task<RunReport?> GetReportAsync(string runId, CancellationToken ct = default);
    Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken ct = default);
    Task<JobControlResult> CancelAsync(string runId, CancellationToken ct = default);
    Task<JobControlResult> PauseAsync(string runId, CancellationToken ct = default);
    Task<JobControlResult> ResumeAsync(string runId, CancellationToken ct = default);
}
```

DTOs live next to the port. ViewModels and Presentation.Tests talk to `IMasterControlClient`, not to HTTP.
The concrete implementation is `HttpMasterControlClient` in Infrastructure; tests use `FakeMasterControlClient`.

## 4. IJobPauseController + executor pause gate

Application:

```csharp
public interface IJobPauseController
{
    bool IsPaused(string runId);
    bool IsCancelRequested(string runId);
    void Pause(string runId);
    void Resume(string runId);
    void RequestCancel(string runId);

    // Awaited by the executor between actions; returns immediately if not paused.
    Task WaitWhilePausedAsync(string runId, CancellationToken ct);
}
```

`StagedTransferExecutor.ExecuteAsync` is updated to:

```csharp
foreach (var action in job.Plan.Actions)
{
    cancellationToken.ThrowIfCancellationRequested();
    if (_pauseController.IsCancelRequested(job.RunId))
        throw new OperationCanceledException("Cancelled via control channel.");
    await _pauseController.WaitWhilePausedAsync(job.RunId, cancellationToken);
    // ... existing per-action work ...
}
```

In-memory implementation: a `ConcurrentDictionary<runId, JobControlState>` storing a `bool paused`, a `bool cancelRequested`,
and a `TaskCompletionSource` for the pause gate (replaced when resumed).

State is **not durable** (ADR-016). On master restart, all jobs come back Running and continue.

## 5. ViewModel skeleton

Per UIConcept §8. All in `AegisSync.Presentation` (`net10.0`, no WPF). All depend on `IMasterControlClient` and `IProfileRepository`
(Application port).

```
MainWindowViewModel
├── ServiceStatusViewModel        (banner)
├── JobsListViewModel             (Jobs page)
│   └── JobDetailsViewModel       (selected job)
│       ├── JobSummaryTabViewModel
│       ├── JobActionsTabViewModel
│       ├── JobEventsTabViewModel
│       └── JobReportTabViewModel
├── NewJobWizardViewModel         (5-step wizard)
│   ├── FolderPairsStepViewModel
│   │   └── FolderPairItemViewModel
│   ├── PreflightStepViewModel
│   ├── CompareStepViewModel
│   ├── PlanReviewStepViewModel
│   │   └── PlanActionRowViewModel
│   └── SubmitStepViewModel
├── ProfileListViewModel
│   └── ProfileEditorViewModel
└── ReportsListViewModel
```

Each ViewModel:

- Uses CommunityToolkit.Mvvm: `ObservableObject`, `[ObservableProperty]`, `RelayCommand`.
- Performs no file I/O directly.
- Holds at most ephemeral cached state; the job/profile/report source of truth lives behind `IMasterControlClient` / `IProfileRepository`.

## 6. Tests posture

- `AegisSync.Presentation.Tests` (new project, `net10.0`): ViewModel behaviour tests
  against `FakeMasterControlClient` + `InMemoryProfileRepository`. No WPF dependency, no real HTTP, no real master service.
  ViewModels are asserted at observable-state and command-outcome granularity, not internal property-change order
  (per UI-SCOPE-003 + plan §16).
- `AegisSync.Service.Tests`: HTTP contract round-trips against an in-process master host.
- `AegisSync.Presentation.Wpf`: no unit tests. Manual smoke per the plan.

## 7. Composition

```text
AegisSync.Presentation.Wpf (WinExe, net10.0-windows)
  ↓
AegisSync.Presentation (net10.0)
  ↓
AegisSync.Application + AegisSync.Domain
  ↑                       ↑
AegisSync.Infrastructure (HttpMasterControlClient, JsonProfileRepository, ...)
```

The Wpf executable wires DI: `IMasterControlClient` → `HttpMasterControlClient`, `IProfileRepository` → `JsonProfileRepository`,
all ViewModels as transient (except `MainWindowViewModel` singleton).

## 8. Open items (resolved during 8a–8c)

- HTTP port default — the master service still requires explicit `--http-port`; the WPF client defaults to `http://127.0.0.1:9444`
  and accepts `--master-url`.
- WPF window initial size + minimum size — implemented in `AegisSync.Presentation.Wpf`.
- Selection-state behaviour when a job disappears from `/jobs` (e.g. external cleanup) — the details panel shows no current status
  after refresh.

## 9. Cross-references

- `docs/AegisSync-ImplementationPlan.md` — Phase 8.
- `docs/AegisSync-UIConcept.md` — visual model and screen flows.
- `docs/AegisSync-UIBehaviour.md` — numbered UI rules.
- `.agents/standards/ui-mechanics.md` — MVVM standards.
- `.agents/context/decisions.md` — ADR-014, ADR-015, ADR-016.
