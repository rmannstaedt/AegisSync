# Implementation Plan: Orchestrator + Two Endpoint Topology Refactor

Status: Completed
Created: 2026-06-04
Last updated: 2026-06-04
Owner/context: AegisSync whole-solution runtime topology, service roles, endpoint symmetry, preparation, execution, recovery, UI control, and documentation alignment
Plan file: `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`

Related docs:
- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-ResumeRecoveryDesign.md`
- `docs/AegisSync-CliReference.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/AegisSync-QualityRequirements.md`
- `docs/AegisSync-SafetyRequirements.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/standards/persistence-and-artifacts.md`
- `.agents/standards/ui-mechanics.md`

Related skills:
- `refactor-planning`
- `architecture-review`
- `code-review`
- `documentation-refresh`
- `plan-runner`

## Refactor Verdict

Justified.

The current runtime role named `master` combines two different responsibilities:

- a FIREBIRD-local filesystem worker that can scan, hash, stage, and read local files;
- an orchestration/control role that owns policy, plan generation, approvals, safety gates, durable job state, progress aggregation, recovery, reports, and the UI-facing control surface.

The endpoint role already models the second machine as a local filesystem worker. The cleaner long-term topology is therefore:

```text
WPF
  controls and observes only
        |
        v
Orchestrator
  owns policy, planning, job state, progress aggregation, approvals, safety gates, reports
        |
        +--> FIREBIRD Endpoint
        |      local preflight probes, stats, enumerate, hash, source staging/transfer work
        |
        +--> AEGIS Endpoint
               local preflight probes, stats, enumerate, hash, destination staging, verification, finalization
```

The refactor is broad enough to need a separate implementation plan. It is not a small extension of
`2026-06-03-master-endpoint-preparation-parallelization-plan.md`, which still treats FIREBIRD as a special master that performs local
source preparation directly. This plan supersedes that plan after its Stage 1 characterization work.

## Goal

Refactor the whole solution to a clean role split:

- **Orchestrator**: one policy/control component that owns named jobs, profiles, preflight coordination, run-level preparation,
  manifest import, compare/plan generation, plan review state, suspicious-plan and destination-space gates, execution scheduling,
  durable job state, recovery/reconciliation, progress/ETA aggregation, reports, setup cleanup, runtime configuration, and the
  loopback UI control surface.
- **Endpoint**: one symmetric worker role, instantiated once for FIREBIRD-local roots and once for AEGIS-local roots, that owns
  only endpoint-local capabilities: safe local path validation, optional restricted-path enforcement, file stats, ordered enumeration,
  hashing, source-read/staging work when assigned, destination-volume staging, local verification, finalization, endpoint operation
  state, and endpoint result/progress artifacts.
- **Presentation**: WPF continues to control and observe the orchestrator. It does not perform backend work and does not directly
  command endpoint workers.

The user-visible outcome should be the same product, but with the runtime topology expressed honestly:

```text
UI -> Orchestrator -> Endpoint(FIREBIRD)
                  -> Endpoint(AEGIS)
```

The first major product benefit is endpoint-symmetric preparation: both LEFT and RIGHT roots are scanned/hashed by the endpoint that
owns those roots, and the orchestrator consumes imported manifests. The longer-term benefit is endpoint-symmetric execution: the
orchestrator coordinates transfer and verification while endpoints perform local file I/O.

## Non-goals

- Do not implement arbitrary remote command execution.
- Do not add endpoint HTTP/HTTPS APIs as the default endpoint transport.
- Do not make WPF perform file I/O, hashing, transfer, endpoint finalization, durable job execution, or policy decisions.
- Do not weaken trusted-pair authorization, endpoint identity checks, HMAC/signature validation, optional restricted-path policy, or
  ready-marker safety.
- Do not change sync semantics, compare semantics, action approval semantics, suspicious-plan semantics, destination-space proof, or
  verification requirements except where explicitly staged and reviewed.
- Do not add two-way sync, mirror cleanup, right-to-left execution, quarantine, rename-incoming, delete actions, database catalogs,
  compression, deduplication, or block-level transfer as part of this topology refactor.
- Do not require endpoint services to expose open network ports.
- Do not require all endpoint paths or file contents to be visible to the orchestrator.
- Do not remove current master-role compatibility until replacement surfaces are implemented, tested, and documented.

## Durable Decisions Already Accepted

- Use file-based endpoint job/result/progress artifacts by default. Avoid endpoint HTTP/HTTPS because it adds firewall, TLS/certificate,
  discovery, and remote API surface complexity.
- Keep current `master` command/config/control names as temporary compatibility aliases while introducing `orchestrator` names. Do not
  remove old public names inside this topology refactor unless a later explicit cleanup plan says to.
- Start the FIREBIRD endpoint as a local adapter behind the endpoint contract for the first migration path, then add support for a
  separate FIREBIRD endpoint process after the contract is stable.
- Require symmetric trusted-orchestrator authorization for durable endpoint protocol work. The temporary in-process/local FIREBIRD
  adapter may use an internal trusted identity while it is not an externally addressable endpoint process.
- Use the source-endpoint-push execution model: the source endpoint reads the source file, writes to the destination endpoint staging
  share, and computes source hash/stability proof; the destination endpoint verifies and finalizes locally; the orchestrator
  coordinates durable state and progress.
- Treat "endpoint-local preparation unavailable" as an explicit unavailable/unsafe/unsupported/failed condition, not as "late." Slow
  endpoint progress is still running and should be waited on with progress/cancellation.
- Distinguish endpoint failure categories:
  - no valid endpoint response / endpoint unavailable;
  - endpoint responded with explicit failure;
  - invalid or untrusted response, which fails closed.
- Import/copy endpoint-produced manifests into orchestrator scratch after validation so compare/plan generation can consume local
  manifest paths while endpoint originals remain audit artifacts.
- Effective system speed for preparation is wall-clock throughput including producer/queue wait time, not raw hash-loop speed.
- Normal concurrent preparation should not display a single current filename except in errors/failures.

## Assumptions

- The current code still has an `AegisSync.Service` host with `master` and `endpoint` roles.
- The current WPF control client still talks to a loopback HTTP channel named around "master."
- The current master role owns wizard scan/preflight/plan tasks, file-based submit processing, destination-space gates, suspicious-plan
  gates, job recovery, staged transfer, endpoint result polling, reports, setup cleanup, and runtime configuration.
- The current endpoint role owns ready-marker processing, trusted-master authorization, optional restricted-path enforcement, local
  verification/finalization, endpoint recovery, failed payloads, and endpoint result artifacts.
- Current endpoint communication is file-based through endpoint job/staging/result folders and should remain inspectable.
- The current plan-review UI and job hub should remain behaviorally stable while runtime roles are renamed and refactored behind the
  Application/service contracts.
- `2026-06-03-master-endpoint-preparation-parallelization-plan.md` Stage 1 characterization tests are useful and should be kept, but
  the rest of that plan is architecturally superseded by this topology plan.
- The previous live-progress projection plan is also superseded as a standalone active plan. Its progress-projection ideas remain useful
  design input for this plan's progress, execution, and recovery stages.

Before continuing this plan, verify these assumptions against the current code, tests, active plans, docs, and git status.

## Current Problem

The name `master` currently means both "orchestrator" and "FIREBIRD-local worker." That was acceptable for the initial topology, but it
now obscures ownership:

- endpoint-local destination preparation is planned, but FIREBIRD-local source preparation is still modeled as special master work;
- execution code treats the master as the file-transfer actor, even though file I/O is really endpoint-local work;
- UI control, job policy, local scan/hash, transfer, endpoint coordination, and recovery converge in master-named services;
- progress/ETA and preparation ownership are drifting toward Application/master code, but the actual desired topology is
  Application/orchestrator code delegating to endpoint workers;
- future right-to-left, two-way, and multi-endpoint work will be harder if "master" remains special.

The goal is not to rename symbols for aesthetics. The goal is to remove a false asymmetry that will otherwise distort preparation,
execution, recovery, tests, docs, and future feature work.

## Desired End State

### Runtime roles

```text
Orchestrator service
  - loopback HTTP control channel for WPF
  - profiles/job definitions/runtime configuration
  - run-level preparation director
  - manifest import/validation
  - compare and plan generation
  - plan review persistence
  - suspicious-plan and destination-space gates
  - execution scheduling and durable job state
  - endpoint request submission and result import
  - recovery/reconciliation
  - progress/ETA aggregation
  - reports and setup cleanup

Endpoint service: FIREBIRD
  - trusted orchestrator authorization
  - optional restricted roots
  - local stats/enumeration/hashing for LEFT roots
  - source file stability proof and source-read/staging work when assigned
  - endpoint-local progress/result artifacts

Endpoint service: AEGIS
  - trusted orchestrator authorization
  - optional restricted roots
  - local stats/enumeration/hashing for RIGHT roots
  - destination-volume staging validation
  - local staged-payload verification
  - finalization into destination paths
  - failed/abandoned payload handling
  - endpoint-local progress/result artifacts
```

### Communication

- WPF communicates only with the orchestrator through loopback HTTP.
- The orchestrator communicates with endpoints through file-based job/result/progress artifacts.
- Endpoints communicate their outcomes through durable artifacts, not through arbitrary callbacks.
- Endpoint jobs are safe operation requests, not arbitrary commands.

### Preparation

1. WPF asks the orchestrator to prepare a named job.
2. The orchestrator submits preparation work to the FIREBIRD endpoint for all LEFT roots and the AEGIS endpoint for all RIGHT roots.
3. Each endpoint runs local stats, ordered path enumeration, and ordered hashing through bounded streaming queues.
4. Endpoints write progress, manifests, and result artifacts.
5. The orchestrator validates endpoint results, imports manifests into orchestrator scratch, aggregates progress, and builds per-pair
   plans plus one combined review plan.
6. WPF displays one run-level preparation snapshot.

### Execution

The selected target execution model is endpoint-symmetric source push:

```text
source endpoint reads source file and writes to destination endpoint staging share
destination endpoint verifies staged payload locally and finalizes
orchestrator coordinates, persists state, and aggregates progress/results
```

This preserves the current SMB/file-based operational style, avoids endpoint HTTP, and lets the endpoint that owns the source prove
source stability while the endpoint that owns the destination proves received content/finalization. If implementation evidence shows this
model cannot satisfy destination-space proof, trust, or permission constraints, the runner must stop and surface that as a material
deviation.

## Correct Ownership / Boundary

- Domain: endpoint identities, side identities, safe state names, operation kinds, progress/result concepts, action/job state, manifests,
  plans, and value objects. Domain does not know about filesystem, JSON, HTTP, SMB, WPF, Windows services, or host roles.
- Application: orchestrator workflow policy, endpoint work contracts, preparation orchestration, progress aggregation semantics,
  manifest import policy, compare/plan/safety gates, execution scheduling, cancellation, recovery/reconciliation, and report models.
- Infrastructure: filesystem enumeration/copy/hash, JSON/JSONL artifact persistence, endpoint job folder implementation, HTTP clients,
  report writers, setup cleanup filesystem mechanics, OS abstractions.
- Service host: role parsing, DI composition, hosted-service lifetimes, HTTP endpoint mapping, local console/Windows-service execution.
- Endpoint service: endpoint-local safe operations only. It verifies authorization and path policy before local I/O and writes truthful
  result/progress artifacts. It does not decide sync policy.
- Presentation: UI state, commands, display text, plan-review projection, and interaction mechanics. It observes orchestrator snapshots.

## Behavior-Preserving Boundary

Must remain unchanged until a stage explicitly says otherwise:

- WPF still requires preparation, combined plan review, approval, and `Run` before execution.
- Existing named jobs, profile JSON, manifests, plans, reports, action approvals, and job status semantics remain compatible.
- Existing current master/endpoint CLI and service workflows remain available through compatibility aliases until the plan reaches the
  documented migration stage.
- Fast compare remains size plus modified timestamp.
- Checksum compare remains content checksum.
- Copy completion alone is not success.
- Default verification remains checksum verification of modified/new files.
- Destination-space proof and suspicious-plan gates remain Application/orchestrator-owned hard gates.
- Endpoint services do not support arbitrary remote command execution.
- Endpoint operations require trusted-orchestrator authorization before endpoint-local I/O.
- Optional restricted-path policy remains available and fail-closed.
- Ready markers are still written only after staged payload copy is complete and closed.
- Finalization is still blocked until destination-local hash verification succeeds.
- Failed/abandoned artifacts remain durable and inspectable.
- Setup cleanup remains previewed, conservative, and source/destination folders are not cleanup targets.

Intentional behavior changes:

- `master` becomes a compatibility term, not the durable architecture term.
- The orchestrator delegates both LEFT and RIGHT preparation to endpoint workers.
- WPF observes orchestrator-owned run-level preparation and execution snapshots.
- Execution should eventually be coordinated by the orchestrator but performed as endpoint-local work.

## Affected Areas

Likely affected source and test areas:

- `src/AegisSync.Domain/`
  - endpoint identity/role concepts if new value objects are needed.
- `src/AegisSync.Application/Ports/`
  - `IMasterControlClient` eventually becomes `IOrchestratorControlClient` or equivalent.
  - endpoint work client/store contracts.
  - endpoint artifact readers/writers.
- `src/AegisSync.Application/Services/`
  - `WizardTaskService`
  - `WizardEngineService`
  - `ScanService`
  - `PreflightService`
  - `MasterPlanSubmissionService`
  - `MasterStagingService`
  - `MasterJobRecoveryService`
  - `MasterJobReconciliationService`
  - `StagedTransferExecutor`
  - `ResumableStagedExecutor`
  - `EndpointService`
  - `EndpointRunner`
  - `EndpointRecoveryService`
  - new orchestrator services:
    - `RunPreparationDirector`
    - `EndpointWorkCoordinator`
    - `EndpointManifestImportService`
    - `RunExecutionOrchestrator`
    - `OrchestratorJobRecoveryService`
- `src/AegisSync.Infrastructure/`
  - endpoint artifact persistence.
  - HTTP control client rename/adapter.
  - filesystem endpoint work clients.
  - JSON/JSONL endpoint progress/result formats.
- `src/AegisSync.Service/`
  - `Program.cs`
  - `Roles/MasterHostedService.cs`
  - `Roles/EndpointHostedService.cs`
  - `Http/Master*.cs`
  - service config and role parsing.
- `src/AegisSync.Service.Endpoint/`
  - launch helper naming and role arguments.
- `src/AegisSync.Presentation/`
  - control client abstraction usage.
  - run/preparation status wording.
- `src/AegisSync.Presentation.Wpf/`
  - composition root and command-line option names if needed.
- `src/AegisSync.Cli/`
  - role commands and compatibility aliases.
- Tests:
  - `tests/AegisSync.Application.Tests/`
  - `tests/AegisSync.Infrastructure.Tests/`
  - `tests/AegisSync.Service.Tests/`
  - `tests/AegisSync.Presentation.Tests/`
  - `tests/AegisSync.Presentation.Wpf.Tests/`
  - `tests/AegisSync.Cli.Tests/`
- Documentation/context:
  - `README.md`
  - `docs/PROJECT-GUIDE.md`
  - `docs/AegisSync-SystemArchitecture.md`
  - `docs/AegisSync-Design.md`
  - `docs/AegisSync-Requirements.md`
  - `docs/AegisSync-CliReference.md`
  - `docs/AegisSync-Performance-Evaluation-Design.md`
  - `.agents/context/architecture.md`
  - `.agents/context/decisions.md`
  - `.agents/context/progress.md`
  - `.agents/context/HANDOFF.md`
  - this plan.

## Active Plan Interaction

- `2026-06-03-master-endpoint-preparation-parallelization-plan.md`:
  - Keep Stage 1 characterization changes.
  - Remaining stages are superseded by this plan.
  - Bookkeeping completed on 2026-06-04: moved to `.agents/implementation-plans/superseded/`.
- `2026-05-31-live-progress-projection-plan.md`:
  - Superseded as a standalone active plan on 2026-06-04.
  - Fold any remaining useful projection tests or decisions into the orchestrator progress stages.

Do not run this plan and the older superseded plans concurrently. `.agents/implementation-plans/active/` should contain this plan only until
the user explicitly introduces another active plan.

## Final User Test Instructions

Prerequisites/setup after implementation:

- Build and test the solution.
- Start the orchestrator service on FIREBIRD with a loopback UI control port and configured endpoint job roots.
- Start a FIREBIRD endpoint service for local source roots.
- Start an AEGIS endpoint service for destination roots.
- Ensure both endpoints are paired/trusted with the orchestrator.
- Configure a named job with at least two enabled folder pairs, with LEFT roots assigned to the FIREBIRD endpoint and RIGHT roots assigned
  to the AEGIS endpoint.

User actions:

1. Open WPF against the orchestrator loopback URL.
2. Select the named job and choose `Run`.
3. Observe Stage 1 preparation.
4. Confirm preparation is one run-level stage across all folder pairs.
5. Confirm FIREBIRD and AEGIS endpoint preparation artifacts are produced.
6. Review the combined plan.
7. Approve and run a small safe copy plan.
8. Observe execution progress and final report.

Expected success result:

- The UI identifies the backend as the orchestrator or neutral service, not as a special master executor.
- Both endpoint services produce local preparation manifests/results.
- The orchestrator imports endpoint manifests and builds the combined plan.
- Destination files are modified only after reviewed execution.
- Destination finalization happens only after destination-local verification.
- Reports and job artifacts remain inspectable and connect orchestrator job state to endpoint work artifacts.

Expected failure/safety result:

- If either endpoint is untrusted, unavailable, explicitly failed, or returns invalid artifacts, preparation or execution fails visibly.
- Slow endpoint work is reported as running/waiting, not treated as unavailable.
- Malformed endpoint artifacts fail closed.
- No endpoint performs local I/O before authorization and path policy pass.

Artifacts/logs to inspect:

- Orchestrator job folders, imported manifests, plans, action events, progress snapshots, reports.
- FIREBIRD endpoint job/result/progress artifacts.
- AEGIS endpoint job/result/progress artifacts.
- Endpoint failed/abandoned folders for negative tests.

Cleanup:

- Use WPF `Clear setup` after implementation supports the new orchestrator/endpoint artifact categories.
- Otherwise remove only temporary test roots created for this topology test.

Post-completion user test: mandatory.

## Runner State

Next stage: None - plan completed.
Last runner update: 2026-06-04 / Stage 15 completed integrated verification, documentation refresh,
manual-test instructions, plan closure bookkeeping, and moved the plan to `completed/`.

Stage 1 status: Completed
Stage 2 status: Completed
Stage 3 status: Completed
Stage 4 status: Completed
Stage 5 status: Completed
Stage 6 status: Completed
Stage 7 status: Completed
Stage 8 status: Completed
Stage 9 status: Completed
Stage 10 status: Completed
Stage 11 status: Completed
Stage 12 status: Completed
Stage 13 status: Completed
Stage 14 status: Completed
Stage 15 status: Completed

Notes:

- This is a topology refactor for the whole solution. It should be run with `plan-runner`, one stage at a time.
- No unresolved upfront decisions remain. The runner should use the durable decisions in this plan as implementation defaults.
- Prefer compatibility aliases during migration. Do not remove current user-facing commands inside this plan; any later cleanup belongs in
  a separate explicit cleanup plan.

## Conditional Stop Points

These are not generic approval gates. The runner should continue automatically after a stage when verification passes, the implementation
matches this plan, and no concrete blocking action exists.

- Stop if implementation evidence contradicts the accepted topology, transfer model, compatibility-alias strategy, or endpoint trust
  model.
- Stop if a stage introduces a new public command/label, durable artifact shape, safety behavior, or endpoint permission requirement not
  covered by this plan.
- Stop if verification fails, cannot be run for a risky stage, or finds unresolved safety, topology, artifact, recovery, or dependency
  direction issues.
- Stop if local/manual topology setup needs real machine-specific paths, credentials, service accounts, or sandbox permissions that the
  runner cannot infer.
- Do not stop for optional review-only summaries when tests pass and the next stage is clear.

## Implementation Stages

### Stage 1 - Decision Gate and Active-Plan Realignment

Stage type: Decision / Planning
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- No
- Reason: Upfront decisions have been resolved in this plan.

Runner may continue automatically after this stage:
- Yes
- Reason: No blocking decision remains; proceed to characterization.

Goal:

Confirm the Orchestrator + two Endpoints refactor is ready for execution with no avoidable upfront user prompts. Confirm active-plan
bookkeeping still leaves only one topology plan executable.

Resolved decisions:

- Durable role names: use `Orchestrator` and `Endpoint`.
- Endpoint transport: use file-based endpoint job/result/progress artifacts by default.
- Old active plan handling: move the old preparation plan and live-progress projection plan to `superseded/`, preserving useful notes.
- Role migration: keep `master` as a temporary CLI/config compatibility alias while introducing `orchestrator`; do not remove the alias
  in this plan.
- Endpoint pairing identity: both FIREBIRD and AEGIS endpoints use trusted-orchestrator authorization for durable endpoint protocol work.
- FIREBIRD endpoint process boundary: start with a local adapter behind the endpoint contract, then support a separate process once the
  contract is stable.
- Execution transfer direction: source endpoint pushes to destination endpoint staging share while computing source proof; destination
  endpoint verifies/finalizes.

Affected files/classes:

- `.agents/implementation-plans/superseded/2026-06-03-master-endpoint-preparation-parallelization-plan.md`
- `.agents/implementation-plans/superseded/2026-05-31-live-progress-projection-plan.md`
- `AegisSync.slnx` if plans are moved between active/superseded.
- This plan.

Concrete implementation steps:

1. Record accepted decisions in this plan.
2. Verify the old preparation plan and live-progress plan are superseded and `AegisSync.slnx` bookkeeping is current.
3. Confirm `.agents/implementation-plans/active/` contains only this plan unless the user explicitly introduced another active plan.
4. Update `.agents/context/decisions.md` only in the later documentation stage unless the user explicitly asks for immediate durable ADR updates.

Behavior that must remain unchanged:

- No source-code behavior changes.
- Existing tests and active changes remain untouched.

Tests to add/update:

- None.

Verification commands or manual checks:

```powershell
git status --short --untracked-files=all
git diff --check
```

Risks:

- Running two topology plans concurrently will create contradictory work.
- Hard renaming too early can break UI, CLI, and test fixtures before the replacement contracts exist.

Rollback point:

- Restore the old active plan status and keep this plan as planning-only if the topology direction is rejected.

Stop/review criteria:

- No stop required unless active-plan bookkeeping has drifted or a new unresolved decision appears.

Documentation impact:

- Durable docs wait until later stages, but the decision log will need updates.

Follow-on actions:

- Stage 2 adds characterization tests around current role behavior.

Completion criteria:

- Accepted topology, transfer, compatibility, endpoint trust, local adapter, and plan-bookkeeping decisions are recorded.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`
  - `.agents/implementation-plans/superseded/2026-06-03-master-endpoint-preparation-parallelization-plan.md`
  - `.agents/implementation-plans/superseded/2026-05-31-live-progress-projection-plan.md`
  - `AegisSync.slnx`
  - `docs/AegisSync-ImplementationPlan.md`
- Implementation summary:
  - Moved older active plans to superseded bookkeeping.
  - Recorded implementation defaults so the runner can proceed with minimal user input.
- Tests added or updated:
- Verification run:
  - `git status --short --untracked-files=all`
  - `git diff --check`
- Verification result:
  - Passed for plan readiness on 2026-06-04. `git diff --check` reported no whitespace errors; Git emitted only the expected
    LF-to-CRLF working-copy warning for this Markdown file. Active-plan inventory contains only this plan, plus the repository template.
- Final user test instructions updated: No.
- Deviations from plan: Stage 1 was completed during planning readiness rather than left as a runner-blocking user decision stage.
- New risks or assumptions: None.
- New open questions: None.
- Next recommended stage: Stage 2 - Characterize Current Master/Endpoint Runtime Behavior.

### Stage 2 - Characterize Current Master/Endpoint Runtime Behavior

Stage type: Verification / Characterization
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- No

Runner may continue automatically after this stage:
- Yes, if characterization tests pass and no stale-plan contradiction appears.

Goal:

Lock down current behavior before renaming or moving ownership.

Affected files/classes:

- `tests/AegisSync.Service.Tests/`
- `tests/AegisSync.Application.Tests/`
- `tests/AegisSync.Presentation.Tests/`
- `tests/AegisSync.Cli.Tests/`
- Existing Stage 1 characterization tests from the superseded preparation plan.

Concrete implementation steps:

1. Add or identify tests proving `master` role currently owns:
   - loopback HTTP control;
   - wizard scan/preflight/plan tasks;
   - file-based submit processing;
   - destination-space and suspicious-plan gates;
   - staged transfer and endpoint result polling;
   - job recovery/reconciliation.
2. Add or identify tests proving `endpoint` role currently owns:
   - ready-marker authorization;
   - optional restricted roots;
   - staged payload verification/finalization;
   - failed/abandoned artifacts;
   - endpoint recovery.
3. Add or identify tests proving WPF currently depends on `IMasterControlClient`.
4. Add or identify tests proving CLI/service role parsing uses `master` and `endpoint`.
5. Record any existing tests that already cover these behaviors in this plan.

Behavior that must remain unchanged:

- No production behavior changes.

Tests to add/update:

- Focused characterization tests only.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
```

Risks:

- Characterization can become brittle if it asserts incidental names rather than behavior.

Rollback point:

- Remove only characterization tests added in this stage.

Stop/review criteria:

- Stop if current behavior differs materially from assumptions.

Documentation impact:

- None yet.

Follow-on actions:

- Stage 3 introduces neutral contracts.

Completion criteria:

- Current topology behavior is protected by tests or recorded as already protected.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `tests/AegisSync.Application.Tests/Services/CurrentTopologyOwnershipCharacterizationTests.cs`
  - `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
  - `tests/AegisSync.Cli.Tests/CurrentTopologyCommandTests.cs`
  - `tests/AegisSync.Presentation.Tests/CurrentTopologyControlClientTests.cs`
  - `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`
- Implementation summary:
  - Added Application characterization tests for current master submission/safety/execution scheduling, wizard preparation workflow,
    staged transfer endpoint-result polling, master recovery/reconciliation, and endpoint marker/recovery/result services.
  - Added Service characterization tests for current `master`/`endpoint` role parsing and host composition.
  - Added CLI characterization tests for current `master` and `endpoint` command surfaces.
  - Added Presentation characterization tests proving current ViewModels depend on `IMasterControlClient`.
  - Existing behavioral coverage identified as part of the stage includes `MasterHttpContractTests`, `MasterEngineHttpContractTests`,
    `MasterRecoveryIntegrationTests`, `EndpointRecoveryIntegrationTests`, `MasterPlanSubmissionServiceTests`,
    `EndpointServiceTests`, `EndpointRecoveryServiceTests`, `StagedTransferExecutorTests`, and existing Presentation ViewModel tests.
- Tests added or updated:
  - Added 4 focused characterization test files.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
- Verification result:
  - Passed. Application: 300 passed. CLI: 9 passed. Presentation: 207 passed. Service: 54 passed.
- Final user test instructions updated: No.
- Deviations from plan: None.
- New risks or assumptions: Some service-host characterization necessarily reads the current top-level `Program.cs` composition because
  that role parsing/composition surface is not currently exposed through a narrow production API.
- New open questions: None.
- Next recommended stage: Stage 3 - Define Neutral Orchestrator and Endpoint Contracts.

### Stage 3 - Define Neutral Orchestrator and Endpoint Contracts

Stage type: Implementation / Contract
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if tests pass and contracts preserve the accepted endpoint-worker boundary; stop only for a new durable artifact,
  safety, or public contract decision not covered by this plan.

Runner may continue automatically after this stage:
- Yes, if verification passes and the contracts do not give endpoints sync-policy authority or arbitrary-command capability.

Goal:

Introduce Application-owned neutral contracts for orchestrator coordination and endpoint work without changing runtime behavior yet.

Affected files/classes:

- `src/AegisSync.Domain/`
- `src/AegisSync.Application/Ports/`
- `src/AegisSync.Application/Services/`
- `tests/AegisSync.Domain.Tests/`
- `tests/AegisSync.Application.Tests/`

Concrete implementation steps:

1. Add neutral role/value concepts only where they express durable meaning:
   - orchestrator identity;
   - endpoint identity;
   - endpoint side/capability;
   - endpoint operation kind/status;
   - endpoint availability/failure classification.
2. Add Application endpoint contracts for:
   - preparation request/progress/result;
   - endpoint manifest result;
   - endpoint operation submission/status/cancel;
   - endpoint artifact validation/import.
3. Add orchestrator-level progress snapshot models for preparation and execution if current DTOs cannot safely represent the state.
4. Keep `master`-named classes alive; adapt them later.
5. Add tests for contract validation, failure classification, and endpoint operation status transitions.

Behavior that must remain unchanged:

- Existing service roles, HTTP endpoints, CLI commands, WPF flow, and artifact formats remain unchanged.

Tests to add/update:

- Domain/Application contract tests.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
```

Risks:

- Adding too many models before behavior lands can create ceremony. Keep contracts narrow and tied to staged work.
- Naming can leak UI wording into Application. Prefer semantic fields over display strings.

Rollback point:

- Remove new contract types if review rejects the abstraction.

Stop/review criteria:

- Stop if contracts imply endpoint policy decisions or arbitrary command execution.

Documentation impact:

- Record contract decisions later in ADR/docs.

Follow-on actions:

- Stage 4 adapts host role composition.

Completion criteria:

- Neutral contracts compile, tests pass, and current behavior remains unchanged.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Domain/Topology/RuntimeTopology.cs`
  - `src/AegisSync.Application/Models/EndpointWorkContracts.cs`
  - `src/AegisSync.Application/Ports/IEndpointWorkClient.cs`
  - `src/AegisSync.Application/Ports/IEndpointManifestImporter.cs`
  - `tests/AegisSync.Domain.Tests/Topology/RuntimeTopologyContractsTests.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointWorkContractTests.cs`
  - this plan
- Implementation summary:
  - Added neutral orchestrator/endpoint identity values, endpoint side/capability values, safe endpoint operation kinds, operation
    status transition rules, endpoint availability states, and endpoint failure classifications.
  - Added Application endpoint preparation/progress/result, endpoint manifest result/import result, operation submission/status
    snapshots, and narrow endpoint work/import ports.
  - Kept existing `master`-named services, host roles, UI control clients, CLI commands, durable artifacts, and runtime behavior intact.
- Tests added or updated:
  - Added Domain contract tests for safe artifact identity parsing, endpoint operation kinds, status transitions, and fail-closed
    availability classification.
  - Added Application contract tests for preparation request validation, enumerate/hash semantics, status snapshot transitions, safe
    endpoint work client methods, and manifest import linkage.
- Verification run:
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
- Verification result:
  - Domain tests passed: 75 passed, 0 failed, 0 skipped.
  - Application tests passed: 305 passed, 0 failed, 0 skipped.
- Final user test instructions updated: No.
- Deviations from plan: None.
- New risks or assumptions:
  - The new contracts are intentionally unused until later stages adapt host composition and workflow behavior.
  - Do not expand endpoint operation kinds beyond safe, enumerated work requests without a later explicit safety review.
- New open questions: None.
- Next recommended stage: Stage 4 - Introduce Orchestrator Host Role with Master Compatibility Alias.

### Stage 4 - Introduce Orchestrator Host Role with Master Compatibility Alias

Stage type: Implementation / Migration
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop only if implementation needs public names outside the accepted `orchestrator`, `endpoint`, and temporary `master`
  compatibility terms.

Runner may continue automatically after this stage:
- Yes, if compatibility tests pass and user-visible behavior is unchanged.

Goal:

Make the service host understand `orchestrator` as the durable role while preserving `master` as a compatibility alias.

Affected files/classes:

- `src/AegisSync.Service/Program.cs`
- `src/AegisSync.Service/Roles/MasterHostedService.cs`
- new or renamed role option classes if useful.
- `tests/AegisSync.Service.Tests/`
- `tests/AegisSync.Cli.Tests/` if role help/commands are tested.

Concrete implementation steps:

1. Add `orchestrator` role parsing.
2. Route `master` and `orchestrator` to the same existing composition path initially.
3. Introduce `OrchestratorServiceOptions` and `OrchestratorHostedService` as wrappers or aliases where safe.
4. Keep current master-named internals until behavior migrates.
5. Update health response to expose neutral role metadata while preserving compatibility fields if current clients need them.
6. Add tests for `--role orchestrator`, `--role master`, and configuration-file role parsing.

Behavior that must remain unchanged:

- Existing `--role master` workflows still work.
- Existing WPF client still connects.
- Existing endpoint role still works.

Tests to add/update:

- Service host role parsing and health contract tests.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
```

Risks:

- Health/status contract changes can break WPF or tests.
- Premature renames can create noisy diffs.

Rollback point:

- Remove `orchestrator` alias and keep `master` role.

Stop/review criteria:

- Stop if user-facing role labels require names outside the accepted terminology.

Documentation impact:

- CLI/service docs update later.

Follow-on actions:

- Stage 5 updates UI/control naming behind compatibility.

Completion criteria:

- `orchestrator` and `master` roles both start the existing orchestrator/master behavior.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Service/Program.cs`
  - `src/AegisSync.Service/Roles/OrchestratorHostedService.cs`
  - `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
  - `src/AegisSync.Application/Ports/IMasterControlClient.cs`
  - `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
  - `tests/AegisSync.Service.Tests/MasterHttpContractTests.cs`
  - `tests/AegisSync.Service.Tests/MasterHttpHostFixture.cs`
  - this plan
- Implementation summary:
  - Added `orchestrator` as a service-host role alias that routes through the existing master composition path.
  - Kept `master` as a compatibility role and left endpoint role behavior unchanged.
  - Added `OrchestratorServiceOptions` and `OrchestratorHostedService` as a wrapper around the current `MasterHostedService`.
  - Added `MasterHealth.TopologyRole` so health can report neutral topology metadata while preserving `Role = "master"` for current
    clients.
- Tests added or updated:
  - Updated service topology characterization to require `orchestrator`, `master`, and `endpoint` role support.
  - Added explicit service-config parsing coverage for `role = "orchestrator"`.
  - Updated the health contract test to assert additive `TopologyRole = "orchestrator"`.
- Verification run:
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false`
- Verification result:
  - Service tests passed: 55 passed, 0 failed, 0 skipped.
  - CLI tests passed: 9 passed, 0 failed, 0 skipped.
- Final user test instructions updated: No.
- Deviations from plan: None.
- New risks or assumptions:
  - Console output and many internal class names still say `master`; later stages intentionally migrate those boundaries gradually.
  - `MasterHealth.Role` remains `master` for WPF/client compatibility until Stage 5 updates the UI control boundary.
- New open questions: None.
- Next recommended stage: Stage 5 - Rename UI Control Boundary to Orchestrator Without Breaking WPF.

### Stage 5 - Rename UI Control Boundary to Orchestrator Without Breaking WPF

Stage type: Implementation / Presentation Boundary
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if old and new launch/control names remain compatible; stop only for unexpected public wording or alias removal.

Runner may continue automatically after this stage:
- Yes, if compatibility tests pass and user-visible behavior remains stable.

Goal:

Move Presentation and Infrastructure control-boundary names from master-oriented terminology toward orchestrator terminology while preserving existing HTTP routes and WPF behavior.

Affected files/classes:

- `src/AegisSync.Application/Ports/IMasterControlClient.cs`
- `src/AegisSync.Infrastructure/Control/HttpMasterControlClient.cs`
- `src/AegisSync.Presentation/`
- `src/AegisSync.Presentation.Wpf/`
- `tests/AegisSync.Presentation.Tests/Fakes/FakeMasterControlClient.cs`
- `tests/AegisSync.Service.Tests/MasterHttp*`

Concrete implementation steps:

1. Introduce `IOrchestratorControlClient` as the preferred Application port.
2. Keep `IMasterControlClient` as a compatibility alias or adapter until all callers migrate.
3. Introduce `HttpOrchestratorControlClient` while keeping route compatibility.
4. Rename fake test clients incrementally or provide adapter fakes.
5. Keep WPF command-line option `--master-url` as an alias while adding `--orchestrator-url` if needed.
6. Update tests to prove old and new names work during migration.

Behavior that must remain unchanged:

- WPF UI behavior remains unchanged.
- Existing `--master-url` launches still work.
- Existing HTTP endpoints remain compatible.

Tests to add/update:

- Presentation tests for new control client abstraction.
- WPF composition/argument tests if available.
- Service HTTP contract tests remain green.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Risks:

- Broad rename churn can obscure behavior changes. Use adapters first, then cleanup later.

Rollback point:

- Keep `IMasterControlClient` and remove neutral aliases.

Stop/review criteria:

- Stop if labels or command-line aliases require new public terminology or removal of existing compatibility aliases.

Documentation impact:

- CLI/WPF docs update later.

Follow-on actions:

- Stage 6 defines endpoint artifact protocol.

Completion criteria:

- Presentation depends on a neutral orchestrator control port or has a clear adapter path, and WPF behavior remains unchanged.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Application/Ports/IMasterControlClient.cs`
  - `src/AegisSync.Infrastructure/Control/HttpMasterControlClient.cs`
  - `src/AegisSync.Presentation/ViewModels/ServiceStatusViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/JobsListViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/WizardTasksViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/ProfilesViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/ProfileEditorViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/ReportsListViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/SettingsViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
  - `src/AegisSync.Presentation.Wpf/App.xaml.cs`
  - `tests/AegisSync.Presentation.Tests/CurrentTopologyControlClientTests.cs`
  - `tests/AegisSync.Presentation.Tests/Fakes/FakeMasterControlClient.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/WpfCompositionSourceTests.cs`
  - `tests/AegisSync.Service.Tests/MasterHttpContractTests.cs`
  - this plan
- Implementation summary:
  - Introduced `IOrchestratorControlClient` as the preferred Application port for UI/orchestrator control.
  - Kept `IMasterControlClient` as a compatibility subinterface so existing fakes and legacy callers continue to work.
  - Added `HttpOrchestratorControlClient` as the preferred Infrastructure client name while keeping `HttpMasterControlClient` and the
    existing HTTP route surface.
  - Migrated Presentation view-model constructor dependencies to `IOrchestratorControlClient`.
  - Added WPF `--orchestrator-url` parsing while preserving `--master-url` as an alias and registering both control interfaces to the
    same HTTP client instance.
- Tests added or updated:
  - Updated the Presentation topology test to require `IOrchestratorControlClient` constructor dependencies.
  - Added compatibility assertion that `IMasterControlClient` remains assignable through the new neutral port.
  - Added WPF source-level composition coverage for `--orchestrator-url`, `--master-url`, and the new HTTP client registration.
  - Added service HTTP coverage that reads health through `HttpOrchestratorControlClient`.
- Verification run:
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1`
- Verification result:
  - Presentation tests passed: 208 passed, 0 failed, 0 skipped.
  - Service tests passed: 56 passed, 0 failed, 0 skipped.
  - WPF test project passed: 2 passed, 0 failed, 2 skipped. The skipped tests are UI automation tests gated by `AEGISSYNC_RUN_UI_TESTS`.
- Final user test instructions updated: No.
- Deviations from plan: None.
- New risks or assumptions:
  - UI property names and some display text still use `Master` wording intentionally; later stages/documentation will migrate wording
    only where it does not break compatibility or introduce churn.
  - The old HTTP route surface remains master-named until a later route-compatibility stage explicitly adds orchestrator route aliases.
- New open questions: None.
- Next recommended stage: Stage 6 - Define File-Based Endpoint Work Protocol v1.

### Stage 6 - Define File-Based Endpoint Work Protocol v1

Stage type: Implementation / Durable Artifact Contract
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if schema, trust, failure, and cleanup semantics match the accepted file-based fail-closed protocol.

Runner may continue automatically after this stage:
- Yes, if artifact tests pass and the endpoint protocol remains constrained to enumerated safe operation kinds.

Goal:

Generalize the current ready-marker/result folder model into a safe endpoint work protocol that can represent preparation, source-transfer, destination-verification/finalization, deep verification, status/progress, cancellation, failure, and abandonment.

Affected files/classes:

- `src/AegisSync.Domain/`
- `src/AegisSync.Application/Services/EndpointJobLayout.cs`
- `src/AegisSync.Application/Services/ReadyMarkerTrust.cs`
- `src/AegisSync.Application/Services/EndpointService.cs`
- `src/AegisSync.Application/Services/EndpointRecoveryService.cs`
- `src/AegisSync.Infrastructure/Endpoint/`
- `tests/AegisSync.Application.Tests/`
- `tests/AegisSync.Infrastructure.Tests/`
- `tests/AegisSync.Service.Tests/`

Concrete implementation steps:

1. Define endpoint work request/result/progress schemas with schema versions.
2. Preserve current ready-marker execution as a supported work type or compatibility sub-protocol.
3. Rename trust concepts from trusted master to trusted orchestrator in new artifacts while retaining old field compatibility where needed.
4. Define file-based progress heartbeat/state artifacts that do not use time-based stale decisions for safety.
5. Define explicit failure categories:
   - unavailable/no valid response;
   - explicit endpoint failure;
   - invalid/untrusted response;
   - cancelled;
   - abandoned/recovered.
6. Define cleanup ownership markers for orchestrator/endpoint work artifacts.
7. Add artifact reader/writer tests, malformed artifact tests, signature tests, and compatibility tests.

Behavior that must remain unchanged:

- Existing ready markers and endpoint results remain readable.
- Current staged execution still works.
- Endpoint authorization remains fail-closed.

Tests to add/update:

- Artifact round-trip tests.
- Malformed/unsigned/wrong-identity rejection tests.
- Backward compatibility tests for current ready-marker artifacts.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Risks:

- Durable format changes can break real artifacts. Keep versioned compatibility.
- Endpoint work requests can accidentally become arbitrary command execution. Restrict operation kinds and fields.

Rollback point:

- Keep current ready-marker protocol and defer generalized endpoint work.

Stop/review criteria:

- Stop if schema, signature, or failure semantics are unclear.

Documentation impact:

- Requires later architecture and safety docs.

Follow-on actions:

- Stage 7 implements a FIREBIRD endpoint adapter.

Completion criteria:

- Endpoint work protocol v1 is defined, tested, and compatible with current staged execution.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Domain/Endpoint/EndpointWorkProtocol.cs`
  - `src/AegisSync.Domain/Topology/RuntimeTopology.cs`
  - `src/AegisSync.Application/Services/EndpointJobLayout.cs`
  - `src/AegisSync.Application/Services/EndpointWorkTrust.cs`
  - `src/AegisSync.Infrastructure/Endpoint/HmacEndpointWorkTrustService.cs`
  - `src/AegisSync.Infrastructure/Endpoint/JsonEndpointWorkArtifactStore.cs`
  - `tests/AegisSync.Domain.Tests/Endpoint/EndpointWorkProtocolContractsTests.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointJobLayoutTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Endpoint/EndpointWorkArtifactStoreTests.cs`
  - this plan
- Implementation summary:
  - Added endpoint work request/progress/result/ownership marker schemas with `schemaVersion = "1"`.
  - Added validation that keeps endpoint work constrained to enumerated operation/status/failure values and operation-specific fields.
  - Added operation-scoped endpoint work file/path helpers under the existing incoming/working/completed/failed/abandoned layout.
  - Added orchestrator-named endpoint work HMAC authorization and canonicalization.
  - Added JSON artifact store support for request, progress, result, and ownership marker artifacts using temporary-file writes followed
    by atomic rename.
  - Preserved the current ready-marker/result protocol unchanged and covered it as a compatibility sub-protocol.
- Tests added or updated:
  - Added Domain endpoint work protocol validation tests.
  - Added Application endpoint work layout tests.
  - Added Infrastructure endpoint work artifact round-trip, schema rejection, HMAC trust rejection, and ready-marker compatibility tests.
- Verification run:
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
- Verification result:
  - Domain tests passed: 81 passed, 0 failed, 0 skipped.
  - Application tests passed: 307 passed, 0 failed, 0 skipped.
  - Infrastructure tests passed: 108 passed, 0 failed, 1 skipped. The skipped test is the existing large representative performance test.
  - Service tests passed: 56 passed, 0 failed, 0 skipped.
- Final user test instructions updated: No.
- Deviations from plan: None.
- New risks or assumptions:
  - The v1 protocol is defined and tested but not yet consumed by endpoint workers; Stage 7 starts adapting behavior behind the endpoint
    contract.
  - New work-request authorization is orchestrator-named; existing ready-marker authorization remains master-named for compatibility.
- New open questions: None.
- Next recommended stage: Stage 7 - Implement FIREBIRD Endpoint Worker Behind the Endpoint Contract.

### Stage 7 - Implement FIREBIRD Endpoint Worker Behind the Endpoint Contract

Stage type: Implementation
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue with the accepted local-adapter-first migration; stop only if local endpoint authorization or process boundary
  semantics cannot satisfy the endpoint contract.

Runner may continue automatically after this stage:
- Yes, if tests pass and behavior remains compatible.

Goal:

Make FIREBIRD-local filesystem work available through the same endpoint worker contract used by AEGIS, without changing user-visible behavior yet.

Affected files/classes:

- `src/AegisSync.Application/Ports/`
- `src/AegisSync.Application/Services/ScanService.cs`
- `src/AegisSync.Application/Services/WizardEngineService.cs`
- `src/AegisSync.Infrastructure/FileSystem/FileSystemReader.cs`
- `src/AegisSync.Infrastructure/Hashing/StreamingSha256HashCalculator.cs`
- `src/AegisSync.Service/Program.cs`
- `tests/AegisSync.Application.Tests/`
- `tests/AegisSync.Infrastructure.Tests/`
- `tests/AegisSync.Service.Tests/`

Concrete implementation steps:

1. Implement a local endpoint worker adapter for FIREBIRD local roots.
2. Support file stats, ordered enumeration, hashing, and manifest writing through endpoint preparation contracts.
3. Preserve deterministic root and file ordering.
4. Ensure local endpoint work still uses cancellation tokens and streaming file operations.
5. Add tests that compare direct scan results and FIREBIRD endpoint-worker scan results for the same root.
6. Keep current wizard/master scan route operational for compatibility.

Behavior that must remain unchanged:

- Current WPF prepare flow still works.
- Current scan CLI/HTTP behavior still works.

Tests to add/update:

- Endpoint-worker local preparation tests.
- Compatibility tests against current `ScanService`.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Risks:

- Local adapter can become a hidden master-only path if it does not use the same endpoint contract.

Rollback point:

- Keep direct `ScanService` calls and remove the local endpoint adapter.

Stop/review criteria:

- Stop if local endpoint authorization or process isolation contradicts the accepted topology.

Documentation impact:

- Document later as migration detail.

Follow-on actions:

- Stage 8 implements endpoint-symmetric preparation.

Completion criteria:

- FIREBIRD local preparation can be performed through endpoint worker contracts while current behavior remains compatible.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Application/Ports/IEndpointPreparationWorker.cs`
  - `src/AegisSync.Application/Services/LocalEndpointPreparationWorker.cs`
  - `src/AegisSync.Service/Program.cs`
  - `tests/AegisSync.Application.Tests/Services/LocalEndpointPreparationWorkerTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/ScanServiceIntegrationTests.cs`
  - `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
  - this plan
- Implementation summary:
  - Added `IEndpointPreparationWorker` and `LocalEndpointPreparationWorker`.
  - Implemented FIREBIRD-local preparation as an endpoint-contract wrapper over existing `ScanService`, preserving streaming
    enumeration, hashing, manifest writing, deterministic entry order, and cancellation behavior.
  - Mapped scan progress into endpoint preparation progress snapshots.
  - Registered the local endpoint preparation worker in the orchestrator/master service composition path.
  - Kept current wizard/master scan route and `ScanService` behavior intact.
- Tests added or updated:
  - Added Application tests comparing local endpoint worker output to direct `ScanService` output, progress mapping, and cancellation.
  - Added Infrastructure real-directory integration coverage comparing endpoint-worker preparation to direct scanning with
    `FileSystemReader`, `StreamingSha256HashCalculator`, and JSONL manifests.
  - Updated service topology characterization to require the local endpoint worker registration.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
- Verification result:
  - Application tests passed: 310 passed, 0 failed, 0 skipped.
  - Infrastructure tests passed: 109 passed, 0 failed, 1 skipped. The skipped test is the existing large representative performance test.
  - Service tests passed: 56 passed, 0 failed, 0 skipped.
- Final user test instructions updated: No.
- Deviations from plan: None.
- New risks or assumptions:
  - The local worker is registered but current wizard preparation still calls the existing scan route until Stage 8 moves run-level
    preparation behind the orchestrator/endpoint preparation director.
  - The adapter uses an internal trusted/local process boundary for FIREBIRD as accepted in the plan; separate FIREBIRD endpoint process
    support remains later work.
- New open questions: None.
- Next recommended stage: Stage 8 - Implement Endpoint-Symmetric Run-Level Preparation.

### Stage 8 - Implement Endpoint-Symmetric Run-Level Preparation

Stage type: Implementation / Verification
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if endpoint-local preparation is fail-closed, inspectable, and behaviorally compatible with plan review.

Runner may continue automatically after this stage:
- Yes, if preparation tests pass and no endpoint trust/artifact issue remains unresolved.

Goal:

Implement run-level preparation where the orchestrator delegates LEFT preparation to the FIREBIRD endpoint and RIGHT preparation to the AEGIS endpoint, imports manifests, builds plans, and exposes a UI-neutral run-level progress snapshot.

Affected files/classes:

- `src/AegisSync.Application/Services/`
  - new `RunPreparationDirector`
  - `WizardTaskService`
  - `WizardEngineService`
  - `PreflightService`
  - compare/plan services.
- `src/AegisSync.Service/Http/`
- `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- Tests across Application, Service, Presentation.

Concrete implementation steps:

1. Create an Application-owned `RunPreparationDirector`.
2. Submit one preparation request per endpoint per run containing all relevant roots.
3. Track endpoint stats, producer completion, hash consumer completion, manifest durability, errors, and cancellation.
4. Import endpoint manifests into orchestrator scratch after validation.
5. Build per-pair plans and one combined review plan from imported manifests.
6. Expose preparation snapshots through the orchestrator control channel.
7. Update WPF to observe preparation snapshots instead of driving pair-serial scan/preflight/plan loops.
8. Preserve current review UI and approval mapping.
9. Add tests for:
   - both endpoints participate;
   - slow endpoint is reported as running, not unavailable;
   - endpoint unavailable fails visibly;
   - explicit endpoint failure fails visibly;
   - invalid endpoint result fails closed;
   - no pair 2 visual phase;
   - no progress rollback.

Behavior that must remain unchanged:

- Plan review remains combined.
- Per-pair manifests and plan artifacts remain inspectable.
- Destination files are not modified during preparation.

Tests to add/update:

- Application preparation director tests.
- Service endpoint-preparation contract tests.
- Presentation run-level preparation tests.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
```

Risks:

- WPF state assumptions may still depend on pair-loop orchestration.
- Endpoint progress artifacts can be over-polled or under-specified.

Rollback point:

- Keep old wizard pair-serial preparation route as a temporary fallback until run-level preparation passes.

Stop/review criteria:

- Stop if endpoint preparation cannot be made fail-closed and inspectable.

Documentation impact:

- Architecture/progress docs must update later.

Follow-on actions:

- Stage 9 adapts execution scheduling contracts.

Completion criteria:

- A multi-pair job prepares through two endpoint workers and reaches combined plan review.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Application/Models/EndpointWorkContracts.cs`
  - `src/AegisSync.Application/Ports/IEndpointPreparationWorker.cs`
  - `src/AegisSync.Application/Ports/IMasterControlClient.cs`
  - `src/AegisSync.Application/Services/EndpointManifestImporter.cs`
  - `src/AegisSync.Application/Services/LocalEndpointPreparationWorker.cs`
  - `src/AegisSync.Application/Services/RunPreparationDirector.cs`
  - `src/AegisSync.Application/Services/WizardTaskService.cs`
  - `src/AegisSync.Infrastructure/Control/HttpMasterControlClient.cs`
  - `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
  - `src/AegisSync.Service/Http/MasterEngineEndpoints.cs`
  - `src/AegisSync.Service/Program.cs`
  - `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
  - `tests/AegisSync.Presentation.Tests/Fakes/FakeMasterControlClient.cs`
  - `tests/AegisSync.Presentation.Tests/NewJobWizardViewModelTests.cs`
  - `tests/AegisSync.Service.Tests/MasterEngineHttpContractTests.cs`
  - `tests/AegisSync.Service.Tests/MasterHttpHostFixture.cs`
  - this plan
- Implementation summary:
  - Added run-level endpoint preparation contracts and snapshots.
  - Added `RunPreparationDirector`, which runs one profile-level preflight, submits one LEFT endpoint request and one RIGHT endpoint
    request per run, imports endpoint manifests after validation, builds per-pair plan artifacts in original folder-pair order, and
    reports run-level endpoint progress snapshots.
  - Added `LocalEndpointRunPreparationWorker` over the existing single-root local endpoint worker, preserving the local-adapter-first
    migration path.
  - Added `EndpointManifestImporter`, which reads and rewrites endpoint manifests through manifest ports before compare/plan generation.
  - Added `RunPreparation` wizard tasks, HTTP/control-client methods, and WPF ViewModel integration so Presentation requests one
    run-level preparation instead of driving pair-serial scan/preflight/plan loops.
  - Preserved combined plan review, plan approval mapping, submit-group behavior, and old scan/plan/preflight control-client methods
    as compatibility surfaces.
- Tests added or updated:
  - Added Application `RunPreparationDirectorTests` for two-endpoint participation, slow endpoint running status, explicit endpoint
    failure, and invalid manifest fail-closed behavior.
  - Added Service HTTP contract coverage for run-level preparation through the orchestrator task/control channel.
  - Updated Presentation tests and fakes for run-level preparation requests while preserving combined review and submit behavior.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
- Verification result:
  - Application tests passed: 314 passed, 0 failed, 0 skipped.
  - Service tests passed: 57 passed, 0 failed, 0 skipped.
  - Presentation tests passed: 208 passed, 0 failed, 0 skipped.
- Final user test instructions updated: No.
- Deviations from plan:
  - Endpoint manifests are imported by validated read/rewrite through the manifest ports rather than by raw file copy. This keeps the
    imported scratch artifacts inspectable and fails closed on malformed or mismatched endpoint results.
  - The accepted local-adapter-first migration still uses in-process endpoint workers for run-level preparation; separate FIREBIRD/AEGIS
    endpoint processes remain for later stages.
- New risks or assumptions:
  - The run-level preparation control contract is new and remains under the existing wizard-task cleanup/polling model.
  - The old scan/plan/preflight methods remain available for compatibility and narrow tooling, but WPF now uses `PrepareRunAsync` for
    prepared runs.
- New open questions: None.
- Next recommended stage: Stage 9 - Define Endpoint-Symmetric Execution Contract.

### Stage 9 - Define Endpoint-Symmetric Execution Contract

Stage type: Implementation / Contract
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if the contract implements the accepted source-endpoint-push model and preserves destination-space, source-proof,
  ready-marker, verification, and finalization invariants.

Runner may continue automatically after this stage:
- Yes, if execution contract tests pass and current execution remains compatible.

Goal:

Define the execution contract for orchestrator-coordinated, endpoint-performed copy/verify/finalize work while preserving plan-before-execution, destination-space proof, suspicious-plan gates, source stability proof, and endpoint-local finalization.

Selected transfer model:

- Source endpoint pushes bytes to the destination endpoint staging share while computing source hash/stability proof.
- Destination endpoint verifies the staged payload locally and finalizes.
- Orchestrator coordinates durable state, cancellation, progress, and result import.

Affected files/classes:

- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
- `src/AegisSync.Application/Services/MasterStagingService.cs`
- `src/AegisSync.Application/Services/MasterPlanSubmissionService.cs`
- endpoint work contracts from Stage 6.
- tests across Application and Service.

Concrete implementation steps:

1. Define endpoint execution work types:
   - source proof / source-read stability;
   - stage payload to destination staging;
   - destination verify staged payload;
   - destination finalize;
   - cancellation/failure.
2. Define orchestrator job state transitions for endpoint-performed work.
3. Preserve destination-space proof before execution dispatch.
4. Preserve plan checksum proof and source metadata/checksum proof before staging.
5. Preserve ready-marker/finalization semantics or replace them with an equivalent versioned endpoint work marker.
6. Add tests for contract validation and state transitions without changing production copy behavior yet.

Behavior that must remain unchanged:

- Current sequential staged execution still works.
- Current endpoint ready-marker finalization still works.

Tests to add/update:

- Application execution contract tests.
- Failure-state and cancellation-state tests.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Risks:

- Execution contracts can accidentally let endpoints decide policy. Keep endpoints as workers only.
- Transfer permissions can become unclear between source and destination shares.

Rollback point:

- Keep existing `StagedTransferExecutor` as the only execution path.

Stop/review criteria:

- Stop if transfer direction or destination-space proof integration is unresolved.

Documentation impact:

- Execution topology docs must update later.

Follow-on actions:

- Stage 10 implements execution migration.

Completion criteria:

- Endpoint-symmetric execution contract is defined and tested without breaking current execution.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Application/Models/EndpointExecutionContracts.cs`
  - `src/AegisSync.Application/Ports/IEndpointExecutionWorkClient.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointExecutionContractTests.cs`
  - `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`
- Implementation summary:
  - Defined a source endpoint push request that carries source metadata/checksum proof plus explicit dispatch preconditions for
    destination-space proof and plan-safety proof.
  - Defined a destination verify/finalize request as the ready-marker-equivalent destination work contract, requiring staged payload,
    final destination, checksum, checksum algorithm, expected size, and finalization mode.
  - Added endpoint execution status transitions and projection back into existing orchestrator `ActionState` values.
  - Added a narrow `IEndpointExecutionWorkClient` for source push, destination verify/finalize, status, and cancellation only; no generic
    command surface was introduced.
  - Preserved the current `StagedTransferExecutor` and endpoint ready-marker runtime path; Stage 9 is contract-first and does not migrate
    production copy behavior yet.
- Tests added or updated:
  - Added Application execution contract tests for source-push validation, dispatch preconditions, source proof validation,
    destination verify/finalize validation, state transitions, action-state projection, and safe endpoint execution client surface.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
- Verification result:
  - Passed. Application: 321 passed, 0 failed.
  - Passed. Service: 57 passed, 0 failed.
- Final user test instructions updated: No.
- Deviations from plan: None.
- New risks or assumptions:
  - `Cancelled` currently projects to existing `ActionState.Failed` because the current action-state model does not expose a separate
    cancellation action state for per-action endpoint execution. Stage 10 or Stage 12 may refine cancellation reporting if needed.
  - Destination-space proof is represented as an explicit dispatch precondition in the contract; Stage 10 must wire that precondition to
    the existing orchestrator-owned destination-space gate before endpoint execution dispatch.
- New open questions: None.
- Next recommended stage: Stage 10 - Migrate Execution to Orchestrator-Coordinated Endpoint Work.

### Stage 10 - Migrate Execution to Orchestrator-Coordinated Endpoint Work

Stage type: Implementation / Verification
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if all safety checklist items are satisfied and execution remains fail-closed and inspectable.

Runner may continue automatically after this stage:
- Yes, if execution migration tests pass and no safety checklist item remains unresolved.

Goal:

Move copy/update execution from master-as-transfer-actor to orchestrator-coordinated endpoint work, preserving all safety invariants.

Affected files/classes:

- Execution services and endpoint services named in Stage 9.
- `src/AegisSync.Service/Roles/`
- `src/AegisSync.Service/Program.cs`
- Service and Application tests.

Concrete implementation steps:

1. Keep existing sequential execution as compatibility baseline.
2. Implement endpoint-symmetric execution behind an opt-in or feature flag if needed.
3. Have the orchestrator create durable job/action events for endpoint dispatch, source staging/proof, destination verification, finalization, and failures.
4. Have source endpoint perform source-local read/hash/stability proof and stage payload according to the chosen transfer model.
5. Have destination endpoint verify and finalize locally.
6. Have the orchestrator reconcile endpoint result artifacts into job state.
7. Add failure tests for:
   - source changed during read;
   - endpoint unavailable;
   - explicit endpoint failure;
   - invalid endpoint result;
   - destination verification mismatch;
   - finalization failure;
   - cancellation.
8. Preserve current reports and user-visible job status semantics.

Behavior that must remain unchanged:

- Execution requires reviewed/approved plans.
- Destination-space proof remains hard gate.
- Suspicious-plan guard remains hard/escalation gate.
- Finalization requires destination-local checksum success.

Tests to add/update:

- Application execution workflow tests.
- Service integration tests.
- Report/recovery tests for new event sequence.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Risks:

- Highest-risk stage in the plan.
- Incorrect transfer ownership could weaken source proof, destination finalization, or recovery.

Rollback point:

- Disable endpoint-symmetric execution and keep old staged executor.

Stop/review criteria:

- Stop if any safety checklist item is unresolved.

Documentation impact:

- Major architecture docs update required later.

Follow-on actions:

- Stage 11 updates progress/ETA and setup cleanup for new topology.

Completion criteria:

- A reviewed plan can execute through orchestrator-coordinated endpoint work with truthful artifacts and passing tests.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Application/Models/EndpointExecutionContracts.cs`
  - `src/AegisSync.Application/Ports/IStagedPlanExecutor.cs`
  - `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
  - `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutorOptions.cs`
  - `src/AegisSync.Application/Services/LocalEndpointExecutionWorkClient.cs`
  - `src/AegisSync.Application/Services/MasterPlanSubmissionService.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointCoordinatedStagedExecutorTests.cs`
  - `tests/AegisSync.Application.Tests/Services/MasterPlanSubmissionServiceTests.cs`
  - `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`
- Implementation summary:
  - Added `IEndpointPreconditionedStagedPlanExecutor`, preserving the existing `IStagedPlanExecutor` compatibility entry point while
    allowing endpoint execution to require explicit dispatch preconditions.
  - Added `EndpointCoordinatedStagedExecutor`, which coordinates source endpoint push, destination endpoint verify/finalize, failure
    mapping, cancellation propagation, and action event projection through the existing action states.
  - Added `LocalEndpointExecutionWorkClient` as the local adapter migration path for endpoint execution work. It performs source
    metadata proof, source copy/hash/staging, destination staged-payload hash verification, destination precondition checks, and
    finalization through existing Application ports.
  - Extended endpoint execution snapshots with staged-path, final destination, checksum, algorithm, and final-size proof fields, and
    allowed destination-only execution operations to start at `DestinationVerifying`.
  - Updated `MasterPlanSubmissionService` so endpoint-preconditioned executors receive dispatch proof only after suspicious-plan and
    destination-space gates have passed.
  - Kept the existing sequential `StagedTransferExecutor` as the default runtime compatibility path. The new endpoint-coordinated
    executor is opt-in/contract-ready and tested through Application paths; public service/CLI launch migration remains in later stages.
- Tests added or updated:
  - Added endpoint-coordinated executor tests for successful endpoint work finalization, missing dispatch proof fail-closed behavior,
    source checksum mismatch before destination work, and destination verification mismatch.
  - Added submission-service proof-wiring test to ensure endpoint-preconditioned executors receive safety/destination-space proof after
    existing gates pass.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `git diff --check`
- Verification result:
  - Passed. Application: 326 passed, 0 failed.
  - Passed. Service: 57 passed, 0 failed.
  - Passed. `git diff --check` reported no whitespace errors; Git emitted only expected LF-to-CRLF working-copy warnings.
- Final user test instructions updated: No.
- Deviations from plan:
  - Endpoint-coordinated execution was implemented as an opt-in executor behind the existing staged executor contract rather than being
    made the default service-host execution path in this stage. This preserves the compatibility baseline while Stage 11-13 update
    progress, recovery/cancellation, and public launch surfaces.
- New risks or assumptions:
  - The local endpoint execution adapter is suitable for contract and migration testing. Full durable file-based endpoint work processing
    and restart recovery still need Stage 12 coverage before this path should become the default production path.
  - Per-action `Cancelled` still projects through existing cancellation handling because `ActionState` has no separate cancelled value.
- New open questions: None.
- Next recommended stage: Stage 11 - Update Progress, ETA, Reports, and Setup Cleanup.

### Stage 11 - Update Progress, ETA, Reports, and Setup Cleanup

Stage type: Implementation / Verification
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if progress/report/cleanup wording stays within accepted Orchestrator/Endpoint terminology and existing UI tone.

Runner may continue automatically after this stage:
- Yes, if wording remains consistent with prior UI direction and tests pass.

Goal:

Align progress/ETA/report/cleanup surfaces with the orchestrator + endpoint topology.

Affected files/classes:

- Application progress snapshot services.
- Report builder/writers.
- Setup cleanup services.
- WPF ViewModels/views.
- Tests across Application, Presentation, Service.

Concrete implementation steps:

1. Aggregate progress from FIREBIRD and AEGIS endpoint work into orchestrator snapshots.
2. Keep ETA cautious and model-specific.
3. Update reports to identify orchestrator and endpoint workers without overexposing internal IDs in primary UI text.
4. Update setup cleanup preview to include orchestrator artifacts and both endpoint artifact roots.
5. Preserve `Clear setup` source/destination safety.
6. Add tests for progress aggregation, report metadata, cleanup preview, and UI formatting.

Behavior that must remain unchanged:

- WPF displays, but does not calculate, progress/ETA.
- Reports remain inspectable Markdown/JSON.
- Cleanup remains previewed and conservative.

Tests to add/update:

- Application progress tests.
- Report writer tests.
- Setup cleanup tests.
- Presentation formatting tests.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Risks:

- Progress can become noisy if endpoint details leak directly to WPF.
- Cleanup can become unsafe if new endpoint roots are not marker-proven.

Rollback point:

- Keep old progress/report fields while adding neutral endpoint metadata.

Stop/review criteria:

- Stop if progress wording or cleanup categories introduce new user-facing concepts or cleanup targets not covered by this plan.

Documentation impact:

- UI behavior and artifact docs update later.

Follow-on actions:

- Stage 12 updates recovery/cancellation.

Completion criteria:

- Orchestrator snapshots, reports, and setup cleanup reflect the new topology without weakening existing behavior.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Application/Models/JobStatusSnapshot.cs`
  - `src/AegisSync.Application/Ports/IMasterControlClient.cs`
  - `src/AegisSync.Application/Services/JobStatusService.cs`
  - `src/AegisSync.Application/Services/ReportBuilder.cs`
  - `src/AegisSync.Domain/Reports/RunReport.cs`
  - `src/AegisSync.Infrastructure/Reports/JsonReportWriter.cs`
  - `src/AegisSync.Infrastructure/Reports/MarkdownReportWriter.cs`
  - `src/AegisSync.Presentation/ViewModels/JobDetailsViewModel.cs`
  - `src/AegisSync.Presentation/ViewModels/SettingsViewModel.cs`
  - `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
  - `tests/AegisSync.Application.Tests/Services/JobStatusServiceTests.cs`
  - `tests/AegisSync.Application.Tests/Services/ReportBuilderTests.cs`
  - `tests/AegisSync.Domain.Tests/Reports/RunReportTests.cs`
  - `tests/AegisSync.Infrastructure.Tests/Reports/ReportWriterTests.cs`
  - `tests/AegisSync.Presentation.Tests/JobDetailsViewModelTests.cs`
  - `tests/AegisSync.Presentation.Tests/SettingsViewModelTests.cs`
  - `tests/AegisSync.Service.Tests/MasterHttpContractTests.cs`
- Implementation summary:
  - Added an additive `Finalizing` count to orchestrator job status DTOs and snapshots so endpoint-local finalization appears as
    active work rather than pending work.
  - Updated WPF job-details projections and grouped-run aggregation to include finalization in active action counts and detailed
    pipeline text.
  - Bumped run report schema to `6` and added report-level topology metadata for coordinator role, execution model, source endpoint
    workers, and destination endpoint workers.
  - Updated Markdown/JSON report writers to render the new topology metadata while keeping endpoint details out of primary UI text.
  - Updated setup cleanup help text from master wording to orchestrator/endpoint wording without adding new cleanup targets or
    weakening marker-proven cleanup behavior.
- Tests added or updated:
  - Application status snapshot test now verifies `Finalizing`.
  - New Application report-builder test verifies endpoint-coordinated topology metadata.
  - Domain report test verifies schema version `6` and optional topology.
  - Infrastructure report writer tests verify Markdown/JSON topology metadata.
  - Presentation job details tests verify single-run and grouped-run finalizing activity.
  - Presentation setup cleanup tests verify orchestrator/endpoint wording.
  - Service HTTP contract test verifies `Finalizing` is exposed by `/jobs/{runId}`.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `git diff --check`
- Verification result:
  - Application: 327 passed.
  - Domain: 81 passed.
  - Infrastructure: 109 passed, 1 existing performance test skipped.
  - Presentation: 210 passed.
  - Service: 58 passed.
  - `git diff --check` passed with LF-to-CRLF warnings only.
- Final user test instructions updated: Not yet; final instructions remain pending until implementation stages complete.
- Deviations from plan:
  - Report schema was bumped from `5` to `6` because topology metadata is a durable report artifact shape change.
  - Cleanup change was limited to preview/help wording because existing cleanup targets already cover orchestrator job artifacts and
    endpoint artifact roots conservatively.
- New risks or assumptions:
  - `Finalizing` was added as an optional field at the end of `JobStatusDto` to preserve existing call sites and compatibility.
  - Reports now always receive topology metadata from `ReportBuilder`; manually constructed reports may leave topology null.
- New open questions: None.
- Next recommended stage: Stage 12 - Refactor Recovery, Reconciliation, Cancellation, and Pause/Resume.

### Stage 12 - Refactor Recovery, Reconciliation, Cancellation, and Pause/Resume

Stage type: Implementation / Verification
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if recovery/cancellation tests pass and durable state remains explicit, non-time-based, and fail-closed.

Runner may continue automatically after this stage:
- Yes, if no recovery path relies on file age/time thresholds and no endpoint work can be orphaned without durable state.

Goal:

Make restart recovery, reconciliation, cancellation, pause/resume, failed/abandoned artifacts, and no-time-based state rules work across orchestrator plus two endpoints.

Affected files/classes:

- `MasterJobRecoveryService` -> orchestrator equivalent.
- `MasterJobReconciliationService` -> orchestrator equivalent.
- `EndpointRecoveryService`
- `EndpointRunner`
- job/action event models.
- endpoint operation registry/artifacts.
- tests across Application and Service.

Concrete implementation steps:

1. Rename and adapt recovery/reconciliation services to orchestrator terminology.
2. Reconcile endpoint results from both FIREBIRD and AEGIS endpoint roots.
3. Preserve no-time-based stale classification.
4. Ensure cancellation propagates to endpoint work requests and is recorded durably.
5. Ensure pause/resume remains orchestrator-owned and does not require endpoints to decide policy.
6. Add restart recovery tests for:
   - orchestrator restart;
   - FIREBIRD endpoint restart;
   - AEGIS endpoint restart;
   - endpoint completed result missed by orchestrator;
   - abandoned work;
   - invalid/untrusted artifacts.

Behavior that must remain unchanged:

- Job-level resume remains supported.
- Interrupted file transfers may be redone from the beginning.
- Terminal states remain `Completed`, `Failed`, and `Cancelled`.

Tests to add/update:

- Application recovery tests.
- Service recovery integration tests.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Risks:

- Recovery can synthesize false success if endpoint artifacts are not validated correctly.
- Cancellation can leave orphaned endpoint work if not represented explicitly.

Rollback point:

- Keep old recovery path for old staged executor until new recovery tests pass.

Stop/review criteria:

- Stop if any recovery path relies on file age/time thresholds.

Documentation impact:

- Resume/recovery design docs update later.

Follow-on actions:

- Stage 13 migrates CLI/service UX.

Completion criteria:

- Restart/cancellation/reconciliation are truthful across orchestrator and two endpoints.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Application/Services/EndpointCoordinatedStagedExecutor.cs`
  - `src/AegisSync.Application/Services/MasterJobReconciliationService.cs`
  - `src/AegisSync.Application/Services/MasterJobRecoveryService.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointCoordinatedStagedExecutorTests.cs`
  - `tests/AegisSync.Application.Tests/Services/MasterJobReconciliationServiceTests.cs`
  - `tests/AegisSync.Application.Tests/Services/MasterJobRecoveryServiceTests.cs`
- Implementation summary:
  - Introduced `OrchestratorJobReconciliationService` and `OrchestratorJobRecoveryService` as the neutral topology services while
    retaining `MasterJobReconciliationService` and `MasterJobRecoveryService` as compatibility aliases.
  - Added multi-root reconciliation so the orchestrator can reconcile completed, failed, and abandoned endpoint evidence from both
    endpoint artifact roots.
  - Preserved fail-closed reconciliation priority across roots: abandoned evidence wins over failed evidence, which wins over completed
    evidence.
  - Preserved existing single-root recovery and execution compatibility by routing old calls through one-root overloads.
  - Added endpoint cancellation propagation while waiting for endpoint-coordinated source or destination work, and recorded a durable
    action event that endpoint cancellation was requested.
- Tests added or updated:
  - Added Application tests for completed endpoint results from a second endpoint root.
  - Added Application tests proving abandoned evidence in any endpoint root wins over completed evidence elsewhere.
  - Added Application recovery test using the orchestrator-named recovery service across two endpoint roots.
  - Added endpoint-coordinated executor cancellation test proving endpoint cancel is requested and a durable cancellation event is logged.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `git diff --check`
- Verification result:
  - Application: 331 passed.
  - Service: 58 passed.
  - `git diff --check` passed with LF-to-CRLF warnings only.
- Final user test instructions updated: Not yet; final instructions remain pending until implementation stages complete.
- Deviations from plan:
  - Kept file names and master-named compatibility classes in place while adding orchestrator-named services; this follows the plan's
    compatibility-alias strategy and avoids broad churn before Stage 13 public-surface migration.
  - Existing endpoint recovery tests already cover endpoint restart, invalid artifact, untrusted artifact, and no-time-based recovery
    table behavior; Stage 12 added the missing two-endpoint/orchestrator reconciliation and cancellation coverage.
- New risks or assumptions:
  - The old service host still composes the master compatibility aliases until Stage 13 migrates launch/CLI/service public surfaces.
  - Endpoint cancellation is requested best-effort if the orchestrator token is cancelled while waiting for endpoint status; user
    cancellation continues to propagate even if the endpoint cancel request cannot be delivered.
- New open questions: None.
- Next recommended stage: Stage 13 - Migrate CLI, Service Launch, and Compatibility Aliases.

### Stage 13 - Migrate CLI, Service Launch, and Compatibility Aliases

Stage type: Implementation / Public Surface
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if `orchestrator` names are added while `master` compatibility aliases remain intact.

Runner may continue automatically after this stage:
- Yes, if CLI/service/WPF compatibility tests pass and no existing public command is removed.

Goal:

Expose the orchestrator/two-endpoint topology through CLI, service-host commands, launch profiles, and WPF command-line options while retaining approved compatibility aliases.

Affected files/classes:

- `src/AegisSync.Service/Program.cs`
- `src/AegisSync.Service.Endpoint/`
- `src/AegisSync.Cli/`
- `src/AegisSync.Presentation.Wpf/`
- `AegisSync.slnLaunch`
- tests across CLI, Service, WPF.

Concrete implementation steps:

1. Add or finalize `--role orchestrator`.
2. Keep `--role master` as a temporary compatibility alias.
3. Add endpoint launch profiles for FIREBIRD and AEGIS roles as needed.
4. Add WPF `--orchestrator-url` while retaining `--master-url` as a compatibility alias.
5. Rename CLI helper commands from `master ...` to `orchestrator ...` where needed, with `master ...` aliases retained.
6. Update tests for help text, parsing, launch profiles, and compatibility.

Behavior that must remain unchanged:

- Existing documented commands continue during the compatibility window.
- WPF can still connect through existing arguments.

Tests to add/update:

- CLI parser tests.
- Service parser tests.
- WPF argument/composition tests if available.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
```

Risks:

- Public command churn can confuse users if docs lag.
- WPF tests may require temp output due locked app binaries.

Rollback point:

- Keep aliases and defer removing old names.

Stop/review criteria:

- Stop if implementation would remove existing public command names or require new names beyond accepted Orchestrator/Endpoint terminology.

Documentation impact:

- CLI and project guide docs must update.

Follow-on actions:

- Stage 14 review.

Completion criteria:

- Public startup/control surfaces support the new topology and compatibility strategy.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `AegisSync.slnLaunch`
  - `src/AegisSync.Cli/Program.cs`
  - `src/AegisSync.Cli/Commands/OrchestratorCommand.cs`
  - `src/AegisSync.Cli/Commands/MasterCommand.cs`
  - `src/AegisSync.Cli/Commands/MasterStageFileCommand.cs`
  - `src/AegisSync.Cli/Commands/MasterReadResultCommand.cs`
  - `src/AegisSync.Service/Program.cs`
  - `src/AegisSync.Service/Roles/MasterHostedService.cs`
  - `src/AegisSync.Service/Properties/launchSettings.json`
  - `src/AegisSync.Service.Endpoint/AegisSync.Service.Endpoint.csproj`
  - `src/AegisSync.Service.Endpoint/Properties/launchSettings.json`
  - `src/AegisSync.Presentation.Wpf/Properties/launchSettings.json`
  - `tests/AegisSync.Cli.Tests/CurrentTopologyCommandTests.cs`
  - `tests/AegisSync.Service.Tests/CurrentServiceTopologyCharacterizationTests.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/AegisSyncProcessHarness.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/WpfCompositionSourceTests.cs`
  - `tests/AegisSync.Presentation.Wpf.Tests/WpfSmokeTests.cs`
- Implementation summary:
  - Added `orchestrator` CLI helper command namespace for the staging/result helper commands.
  - Kept `master` CLI helper command namespace as a compatibility alias over the same subcommands.
  - Added preferred `AegisSync.Orchestrator` service launch profile while retaining `AegisSync.Master`.
  - Added FIREBIRD and AEGIS endpoint launch profiles through the Visual Studio endpoint helper project.
  - Updated the full-stack `.slnLaunch` profile to start orchestrator + FIREBIRD endpoint + AEGIS endpoint + WPF.
  - Updated WPF launch settings and smoke harness to use `--orchestrator-url`, while retaining `--master-url` source coverage.
  - Migrated service-host recovery composition to the orchestrator-named recovery service while keeping the existing master-hosted-service
    compatibility wrapper.
  - Made the WPF smoke-test harness prefer executables from the test output directory so the planned temporary-output verification command
    works without relying on repo-local locked binaries.
- Tests added or updated:
  - CLI topology command tests now require the preferred `orchestrator` command and retained `master` compatibility command.
  - Service topology tests now check orchestrator/master parser compatibility, orchestrator launch profile, master compatibility profile,
    FIREBIRD/AEGIS endpoint launch profiles, `.slnLaunch`, and orchestrator recovery DI.
  - WPF composition tests now check the preferred launch setting and retained `--master-url` support.
  - WPF smoke harness now runs the service through `--role orchestrator` and WPF through `--orchestrator-url`.
- Verification run:
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false`
  - `dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `git diff --check`
- Verification result:
  - CLI: 10 passed.
  - Service: 59 passed.
  - WPF: 5 passed with opt-in UI tests enabled and temporary output directory.
  - `git diff --check` passed with LF-to-CRLF warnings only.
- Final user test instructions updated: Not yet; final instructions remain pending until implementation/review/documentation stages complete.
- Deviations from plan:
  - Kept the `MasterHostedService` class name as a compatibility wrapper and changed its recovery dependency to the orchestrator-named
    service rather than renaming the hosted-service class in this stage.
  - Kept master-named HTTP endpoint classes/routes for compatibility; public launch and command surfaces now expose orchestrator names.
- New risks or assumptions:
  - CLI and project guide documentation still lag the public-surface migration and must be updated in the planned documentation stage.
  - `master` compatibility names remain intentionally present; removal should be a later explicit deprecation/removal plan.
- New open questions: None.
- Next recommended stage: Stage 14 - Code Review and Architecture Review.

### Stage 14 - Code Review and Architecture Review

Stage type: Review
Status: Completed

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Continue if code-review and architecture-review find no unresolved high-severity safety, topology, artifact, or recovery issues.

Runner may continue automatically after this stage:
- Yes, if review findings are resolved or safely deferred by the runner without changing accepted behavior.

Goal:

Review the implemented topology for safety, layering, endpoint trust, runtime boundaries, durable artifacts, recovery, cancellation, progress ownership, and UI boundaries.

Affected files/classes:

- All files changed by Stages 1-13.

Concrete implementation steps:

1. Use `.agents/skills/code-review/SKILL.md`.
2. Use `.agents/skills/architecture-review/SKILL.md`.
3. Check dependency direction.
4. Check orchestrator owns policy and endpoints own local work only.
5. Check endpoint operations are not arbitrary remote commands.
6. Check trust/pairing and optional restricted-path policy are enforced before endpoint I/O.
7. Check progress/ETA remains Application/orchestrator-owned.
8. Check WPF only observes/controls.
9. Check all durable artifacts are versioned, inspectable, validated, and fail-closed.
10. Resolve accepted findings or record explicit deferrals.

Behavior that must remain unchanged:

- Review-only unless fixes are accepted.

Tests to add/update:

- Tests for accepted findings.

Verification commands or manual checks:

```powershell
dotnet test AegisSync.slnx -nodeReuse:false
```

Risks:

- Review may uncover that an endpoint contract is too broad or that execution migration should be split further.

Rollback point:

- Disable new endpoint-symmetric execution while preserving preparation and compatibility.

Stop/review criteria:

- Stop if unresolved high-severity safety, topology, artifact, or recovery findings remain.

Documentation impact:

- Review findings drive Stage 15.

Follow-on actions:

- Stage 15 integrated verification and documentation refresh.

Completion criteria:

- No unresolved high-severity architecture or code-review findings remain.

Runner completion/update:
- Completed on: 2026-06-04
- Files changed:
  - `src/AegisSync.Application/Models/EndpointWorkContracts.cs`
  - `src/AegisSync.Application/Services/EndpointManifestImporter.cs`
  - `src/AegisSync.Application/Services/LocalEndpointPreparationWorker.cs`
  - `src/AegisSync.Application/Services/ScanService.cs`
  - `tests/AegisSync.Application.Tests/Services/EndpointManifestImporterTests.cs`
  - `tests/AegisSync.Application.Tests/Services/LocalEndpointPreparationWorkerTests.cs`
  - `tests/AegisSync.Application.Tests/Services/RunPreparationDirectorTests.cs`
  - this plan
- Implementation summary:
  - Ran Stage 14 code-review and architecture-review passes across dependency direction, runtime topology, UI/control boundaries,
    endpoint trust/path-policy enforcement, durable artifacts, progress ownership, cancellation/recovery surfaces, and compatibility
    aliases.
  - Found and fixed a preparation bug where `EndpointPreparationRoot.AllowMissingAsEmpty` was set for missing RIGHT roots but the local
    endpoint preparation worker still scanned the missing root and could produce manifest errors instead of a clean empty manifest.
  - Added `ScanService.WriteEmptyManifestAsync` and routed missing-allowed endpoint roots through it so the local endpoint worker honors
    the run-preparation contract without invoking a failing filesystem enumeration.
  - Found and fixed an endpoint-manifest import contract gap: endpoint result metadata now includes the scanned root path, and
    `EndpointManifestImporter` rejects a manifest whose header root differs from the root assigned by the orchestrator before copying it
    into orchestrator scratch.
  - Architecture review found no unresolved high-severity safety, topology, artifact, recovery, dependency-direction, or UI-boundary
    findings after the fixes.
- Tests added or updated:
  - Added `LocalEndpointPreparationWorkerTests.PrepareAsync_WhenMissingRootIsAllowed_WritesEmptyManifestWithoutScanErrors`.
  - Added `EndpointManifestImporterTests.ImportManifestAsync_WhenManifestRootDiffersFromEndpointResult_FailsClosed`.
  - Updated run-preparation test doubles for the root-bound endpoint manifest result contract.
- Verification run:
  - `dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false`
  - `dotnet test AegisSync.slnx -nodeReuse:false`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `git diff --check`
- Verification result:
  - Application tests passed after fixes: 333 passed, 0 failed, 0 skipped.
  - Full solution tests passed: Domain 81 passed; Application 333 passed; Infrastructure 109 passed, 1 skipped; Presentation 210
    passed; Service 59 passed; WPF 3 passed, 2 skipped by opt-in guard.
  - Opt-in WPF tests passed: 5 passed, 0 failed, 0 skipped.
  - `git diff --check` passed; it reported only LF-to-CRLF normalization warnings.
- Final user test instructions updated: No. Stage 15 owns final user test instruction refresh.
- Deviations from plan:
  - Stage 14 was mostly review, but two accepted review findings were fixed because they were narrow contract/safety issues and the
    stage explicitly allows resolving accepted findings before continuing.
- New risks or assumptions:
  - Master-named classes, HTTP route classes, and compatibility DTO names remain intentionally present as aliases/wrappers. Stage 15 must
    document the current transitional naming accurately instead of implying the compatibility surface has been removed.
  - Run-level preparation currently uses the accepted in-process/local endpoint adapter path. Stage 15 documentation must not overstate
    fully remote file-based preparation until durable endpoint work transport is made the default for that path.
  - Existing preflight still performs orchestrator-local advisory path/free-space checks in the local-adapter migration path; endpoint
    preparation itself is endpoint-delegated and fail-closed, but docs should avoid claiming third-machine orchestrator path invisibility
    is fully implemented.
- New open questions: None.
- Next recommended stage: Stage 15 - Integrated Verification, Documentation Refresh, and Plan Closure.

### Stage 15 - Integrated Verification, Documentation Refresh, and Plan Closure

Stage type: Verification / Documentation / Cleanup
Status: Completed

User input required before this stage:
- Conditional. Ask only if local temporary topology verification cannot be performed without real machine-specific paths, credentials,
  service accounts, or sandbox/process permissions.

Review stop after this stage:
- Conditional
- Reason: Stop only if docs and implementation disagree, integrated topology verification cannot be performed safely, or a blocking
  environment-specific setup/access issue remains.

Runner may continue automatically after this stage:
- Yes, after automated verification and documentation refresh are complete. The final user acceptance test remains mandatory
  post-completion, but it is not a runner-blocking implementation gate.

Goal:

Verify the complete topology and update durable docs/context so the repository source of truth matches the implemented Orchestrator + two Endpoints architecture.

Affected files/classes:

- `README.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-CliReference.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`
- `.agents/standards/service-and-job-design.md` if standards terminology changes.
- Active/superseded implementation plan folders and `AegisSync.slnx`.

Concrete implementation steps:

1. Run full relevant automated verification.
2. Run or document a local three-role topology smoke test:
   - orchestrator;
   - FIREBIRD endpoint;
   - AEGIS endpoint.
3. Inspect orchestrator and endpoint artifacts.
4. Use `.agents/skills/documentation-refresh/SKILL.md`.
5. Update architecture docs and ADR decisions from Master/Endpoint to Orchestrator/Endpoint where implementation now supports it.
6. Update CLI/service startup commands and compatibility notes.
7. Update final user test instructions with exact implemented commands and artifact paths.
8. Confirm superseded-plan bookkeeping still matches `.agents/implementation-plans/superseded/` and `AegisSync.slnx`.
9. Recommend moving this plan to completed after implementation verification and documentation refresh are complete. The final user
   acceptance test remains mandatory post-completion.

Behavior that must remain unchanged:

- Documentation-only unless verification finds defects.

Tests to add/update:

- Regression tests only for defects found during verification.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Domain.Tests\AegisSync.Domain.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS
dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -m:1
rg -n "master service|Master Service|trusted master|IMasterControlClient|HttpMasterControlClient" README.md docs .agents src tests
git diff --check
```

Risks:

- Documentation can overstate topology if compatibility master aliases remain.
- WPF tests can fail due locked output files; use temp output and sequential execution.

Rollback point:

- Revert inaccurate documentation edits or keep docs explicit about transitional compatibility.

Stop/review criteria:

- Stop if docs and implementation disagree.
- Stop if integrated topology cannot be tested and remaining risk is high.

Documentation impact:

- This is the documentation stage.

Follow-on actions:

- Move plan to completed after implementation verification and documentation refresh are complete.

Completion criteria:

- Automated verification passes, docs match implementation, final manual test instructions are concrete, and superseded plans are cleaned up.

Runner completion/update:
- Completed on: 2026-06-04.
- Files changed: documentation and context files for Stage 15, plus this plan closure block.
- Implementation summary:
  - Refreshed repository docs, `.agents/context`, and `.agents/standards` to describe Orchestrator + two Endpoint topology as the preferred architecture.
  - Documented `master`, `--master-url`, and master-named artifact fields as compatibility aliases rather than the durable model.
  - Clarified current transitional truth: endpoint preparation contracts and validated manifest import are implemented; endpoint-symmetric execution contracts exist; the primary service-host submit path still uses the compatibility staged executor.
  - Confirmed older active plans remain in `superseded/` and this is the only active plan before closure.
- Tests added or updated: none in Stage 15; no new defects required regression tests.
- Verification run:
  - Three-role smoke: started FIREBIRD endpoint, AEGIS endpoint, and orchestrator; `/health` returned `TopologyRole=orchestrator`; endpoint and submit/scratch roots were created; processes were stopped.
  - `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -m:1`
  - `dotnet test AegisSync.slnx -nodeReuse:false`
  - `dotnet test tests\AegisSync.Cli.Tests\AegisSync.Cli.Tests.csproj -nodeReuse:false`
  - `$env:AEGISSYNC_RUN_UI_TESTS='1'; dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -nodeReuse:false -p:OutDir=C:\Tmp\AegisSyncWpfTests\ -m:1; Remove-Item Env:\AEGISSYNC_RUN_UI_TESTS`
  - `rg -n "master service|Master Service|trusted master|trusted-master|FIREBIRD master|master role|master/endpoint|Application/master|master sync policy|master facts|master-side|master-owned|master runtime|master submission|master job|through the master service|--master-url|--role master|master stage-file|master read-result|IMasterControlClient|HttpMasterControlClient" README.md docs .agents\context .agents\standards`
  - `git diff --check`
- Verification result:
  - Build passed with 0 warnings/errors.
  - Full solution tests passed: Domain 81, Application 333, Infrastructure 109 with 1 expected skip, Presentation 210, Service 59, WPF guarded 3 with 2 expected opt-in skips.
  - CLI tests passed separately: 10/10.
  - Opt-in WPF automation passed: 5/5.
  - Documentation stale-term scan had only intentional compatibility/historical references.
  - `git diff --check` passed with LF-to-CRLF normalization warnings only.
- Final user test instructions updated:
  1. Build: `dotnet build AegisSync.slnx -p:OutDir=C:\Tmp\AegisSyncBuild\ -nodeReuse:false -m:1`.
  2. Start FIREBIRD endpoint: `AegisSync.Service --role endpoint --console --jobs "C:\Tmp\AegisDemo\FirebirdEndpointJobs" --endpoint-id firebird --pairing-key "<key>"`.
  3. Start AEGIS endpoint: `AegisSync.Service --role endpoint --console --jobs "D:\AegisDemo\AegisEndpointJobs" --endpoint-id aegis --pairing-key "<key>"`.
  4. Start orchestrator: `AegisSync.Service --role orchestrator --console --submit-folder "C:\Tmp\AegisDemo\Submit" --endpoint-jobs "D:\AegisDemo\AegisEndpointJobs" --jobs-root "C:\Tmp\AegisDemo\OrchestratorJobs" --profiles-folder "C:\Tmp\AegisDemo\Profiles" --http-port 9444 --master-id local-orchestrator --endpoint-id aegis --pairing-key "<key>"`.
  5. Start WPF: `AegisSync.Presentation.Wpf --orchestrator-url "http://127.0.0.1:9444"`.
  6. Create a small named job with at least one left-to-right folder pair, prepare/review/run it, and confirm the job report and endpoint result artifacts under the configured orchestrator and endpoint roots.
- Deviations from plan:
  - Documentation stage also refreshed adjacent docs/rule files that contained stale master terminology, not only the minimum listed Stage 15 files.
  - The final grep was scoped to docs/context/standards for terminology accuracy; source/tests intentionally still contain compatibility class names such as `IMasterControlClient`.
- New risks or assumptions:
  - Compatibility names remain intentionally present. Future work should avoid adding new master-specific behavior outside compatibility wrappers.
  - The full real-machine FIREBIRD/AEGIS manual acceptance run remains a user-side post-completion test.
- New open questions: none.
- Next recommended stage: runner complete. Start the next Phase 9.3 execution-integration plan only after user approval.

## Overall Verification Strategy

Automated verification:

- Domain tests for role/identity/status value concepts.
- Application tests for orchestrator contracts, endpoint contracts, preparation, execution, progress, safety gates, cancellation, and recovery.
- Infrastructure tests for endpoint artifact readers/writers, manifest import, JSON/JSONL compatibility, filesystem endpoint workers, and HTTP control client adapters.
- Service tests for orchestrator role parsing, endpoint role parsing, loopback HTTP contracts, endpoint job processing, recovery, and compatibility aliases.
- CLI tests for service/role command names and aliases.
- Presentation tests for orchestrator control abstraction, run-level preparation, progress display, plan review, and retained run details.
- WPF tests for startup/composition and key UI workflows when enabled.

Manual verification:

- Start orchestrator + FIREBIRD endpoint + AEGIS endpoint.
- Prepare a two-folder-pair named job.
- Confirm both endpoints produce local preparation artifacts.
- Confirm orchestrator imports manifests and builds combined review.
- Execute a small approved copy plan.
- Confirm destination-local verification/finalization and final report.
- Run endpoint unavailable, explicit failure, invalid artifact, and cancellation scenarios where practical.

Do not claim verification passed unless it was actually run.

## Risks and Rollback Points

Highest risks:

- Execution transfer ownership can weaken safety if source proof, destination verification, or ready-marker semantics are mishandled.
- Endpoint work contracts can become too broad and resemble arbitrary remote command execution.
- Recovery across orchestrator plus two endpoints can synthesize false success if endpoint artifacts are not validated fail-closed.
- Broad renaming can create noisy diffs and hide behavior changes.
- Documentation may lag transitional compatibility aliases.

Rollback strategy:

- Keep current master/asymmetric execution path until endpoint-symmetric execution passes tests.
- Introduce neutral contracts first, then move behavior behind them.
- Preserve `master` compatibility aliases until the replacement public surfaces are tested and documented.
- Use feature flags or parallel services for execution migration if needed.
- Make each stage independently testable and revertible.

## Documentation Impact

This plan will require a major documentation refresh after implementation:

- System architecture changes from UI + Master + Endpoint to UI + Orchestrator + Endpoint + Endpoint.
- Requirements terminology must distinguish Orchestrator from Endpoint.
- Design docs must state endpoints are symmetric local workers that do not decide sync policy.
- CLI reference must document `orchestrator` role and compatibility aliases.
- Performance design must model two endpoint workers and orchestrator aggregation.
- UI behavior docs must call the backend control surface Orchestrator where appropriate.
- `.agents/context` and standards must be updated to avoid reintroducing master-special assumptions.

## Open Questions

None currently.

The runner should not ask the user to re-approve decisions already recorded below. It should stop only for new material deviations,
failed/incomplete verification, unresolved safety or architecture findings, real environment/access constraints, or implementation evidence
that contradicts the accepted defaults.

## Resolved Decisions

- 2026-06-04: The old master/endpoint preparation plan was moved to `superseded/`; keep its Stage 1 characterization notes as input to
  this plan.
- 2026-06-04: The live-progress projection plan was moved to `superseded/`; carry forward useful progress-projection ideas into this
  plan's progress, execution, and recovery stages.
- 2026-06-04: The durable role names are `Orchestrator` and `Endpoint`.
- 2026-06-04: File-based endpoint job/result/progress artifacts remain the default endpoint transport.
- 2026-06-04: Keep `master` and `--master-url` as temporary compatibility aliases while adding `orchestrator` and
  `--orchestrator-url`; do not remove old public names inside this plan.
- 2026-06-04: Start the FIREBIRD endpoint as a local adapter behind the endpoint contract, then add separate-process support after the
  contract is stable.
- 2026-06-04: Durable endpoint protocol work uses trusted-orchestrator authorization for both FIREBIRD and AEGIS endpoints. The
  temporary in-process FIREBIRD adapter may use an internal trusted identity during migration.
- 2026-06-04: Endpoint-symmetric execution uses the source-endpoint-push model: source endpoint writes to destination endpoint staging
  share while computing source proof; destination endpoint verifies/finalizes; orchestrator coordinates state and progress.

## Completion Log

- 2026-06-04: Created new active refactor plan after user proposed splitting the current Master role into a true Orchestrator plus two symmetric Endpoints.
- 2026-06-04: Updated plan bookkeeping for immediate execution: older active plans moved to `superseded/`, leaving this as the only active plan.
- 2026-06-04: Completed Stage 15 verification/documentation closure and moved this plan to `completed/`.
