# Implementation Plan: Master/Endpoint Preparation Parallelization

Status: Active
Created: 2026-06-03
Last updated: 2026-06-03
Owner/context: AegisSync prepare-run performance, endpoint-local hashing, and FIREBIRD/AEGIS topology alignment
Plan file: `.ai/implementation-plans/active/2026-06-03-master-endpoint-preparation-parallelization-plan.md`

Related docs:
- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- `.ai/standards/architecture-principles.md`
- `.ai/standards/coding-standards.md`
- `.ai/standards/service-and-job-design.md`
- `.ai/standards/persistence-and-artifacts.md`
- `.ai/standards/ui-mechanics.md`

Related skills:
- `refactor-planning`
- `plan-runner`
- `code-review`
- `documentation-refresh`
- `architecture-review`

## Goal

Make prepare-run scan/hash work match the intended FIREBIRD/AEGIS topology:

- source-side scan/hash work should run on the FIREBIRD master side;
- destination-side scan/hash work should run on the AEGIS endpoint side when a trusted endpoint is configured;
- source and destination preparation work should run concurrently where safe;
- WPF Step 1 should show coherent aggregate progress, throughput, and ETA for the concurrent preparation work.

The immediate performance goal is to avoid serially hashing the source tree and then the destination tree when both
sides can be read by different services. For large jobs or very large file counts, the expected elapsed prepare time
should move toward the slower side of the pair rather than the sum of both sides.

## Non-goals

- Do not add general remote command execution.
- Do not make the WPF UI perform file I/O, hashing, transfer, endpoint finalization, or durable job execution.
- Do not weaken endpoint trusted-master authorization or optional restricted-path policy.
- Do not change compare semantics, plan generation semantics, or verification requirements.
- Do not replace the staged transfer endpoint verification/finalization protocol.
- Do not implement Phase 9.3 bounded concurrent staged copy/verify execution in this plan.
- Do not add two-way sync, right-to-left execution, mirror cleanup, quarantine, or rename-incoming behavior.

## Assumptions

- The current master HTTP wizard task surface can start and poll multiple scan tasks concurrently.
- The current endpoint service verifies staged payloads and emits endpoint hash progress, but it does not yet expose a
  general endpoint-local tree scan/hash operation for plan preparation.
- The existing file-based endpoint job/result pattern is the preferred starting point for endpoint-local preparation
  work because it preserves inspectable artifacts and avoids adding an endpoint network API prematurely.
- Destination preparation scan/hash must use the same trusted-master authorization and optional restricted-path checks
  as normal endpoint work before reading destination-side files.
- A destination manifest produced by the endpoint can be consumed by the existing Application comparers as long as the
  manifest schema remains compatible.
- Current WPF prepare-run progress can remain a display/projection concern in Presentation, but the underlying task
  execution and endpoint work remain Application/service responsibilities.

Before continuing from this plan in a later session, verify that these assumptions still match the current code,
tests, documentation, and git status.

## Current Problem

Step 1 prepare-run work currently has two related performance/topology issues:

1. The WPF prepare flow has historically driven source and destination scan/hash work as master HTTP wizard tasks. This
   can be made concurrent inside the current master task model, but it still means the master may hash destination files
   over SMB instead of using endpoint-local hashing.
2. AegisSync's architecture says endpoint services own endpoint-local hashing where possible. For FIREBIRD-to-AEGIS
   jobs, destination tree hashing during plan preparation should be delegated to AEGIS so FIREBIRD does not need to
   read destination file contents across the network only to discover that files match.

This is especially visible in large-file or many-file jobs. If source and destination are identical, the compare plan may
produce no file actions, but Step 1 still has to prove that by scanning and hashing both sides. Running those reads
serially wastes the two-machine topology.

## Refactor Verdict

Justified.

The change is not cosmetic. It aligns runtime behavior with the accepted topology, improves prepare-run performance for
large jobs, and moves destination content hashing toward the endpoint that physically owns the destination files. The
work is cross-layer and safety-sensitive, so it should be staged with characterization tests, explicit endpoint job
contracts, and architecture review before being treated as complete.

## Desired End State

For a trusted FIREBIRD master and AEGIS endpoint:

1. WPF starts a prepare run for a named job.
2. The master service creates concurrent preparation work for each enabled folder pair:
   - FIREBIRD/master scans and hashes the source side.
   - AEGIS/endpoint scans and hashes the destination side when endpoint-local preparation is available and authorized.
3. The endpoint writes an inspectable destination manifest/result artifact.
4. The master reads the endpoint-produced manifest, compares it with the source manifest, and builds the normal reviewable plan.
5. WPF Step 1 displays one coherent aggregate progress view across concurrent source/destination work, including counts,
   bytes, current item, throughput, ETA, and endpoint-side status.
6. If endpoint-local preparation is unavailable, unauthorized, out of restricted-path policy, or fails before producing a
   trustworthy manifest, the system fails visibly or uses a clearly documented fallback only when that fallback is safe and
   intentionally allowed.

## Final User Test Instructions

Prerequisites/setup:

- Build the solution and run the automated verification listed in this plan.
- Start the endpoint and master service hosts with a shared pairing key, endpoint jobs folder, master jobs root,
  profiles folder, scratch folder, and master HTTP port.
- Start `AegisSync.Presentation.Wpf` against the master `--http-port`.
- Use a named job with one FIREBIRD source folder and one AEGIS destination folder that contain the same files.
- Include enough data or enough files that hashing takes long enough to observe progress.

User actions:

1. Start `Run` for the named job.
2. Watch Step 1 prepare-run progress.
3. Confirm source and destination scan/hash work begin during the same prepare phase rather than one side waiting for
   the other side to finish.
4. Confirm destination progress identifies endpoint-side work when endpoint-local preparation is implemented.
5. Confirm Step 1 ETA and throughput remain coherent while both sides are active.
6. Let preparation finish and review the generated plan.

Expected successful result:

- Preparation duration is closer to the slower of source hashing and destination hashing than the sum of both.
- The plan review shows no file actions when source and destination are identical.
- The master job/scratch/endpoint artifacts include source and destination manifests or endpoint result artifacts that
  can be inspected.
- Reports and plan artifacts remain compatible with existing plan review and execution.

Expected safety/failure result:

- If the endpoint is unpaired, unauthorized, unavailable, or blocked by restricted-path policy, destination preparation
  does not silently fall back to unsafe endpoint I/O.
- The UI shows a clear failure or approved fallback path.
- No destination files are modified during preparation.

Artifacts, reports, logs, or UI state to inspect:

- Master scratch manifests/plans.
- Endpoint preparation job/result artifacts.
- Wizard task records and progress.
- Master/endpoint service logs if a failure occurs.
- WPF Step 1 activity text and plan review summary.

Cleanup/reset steps:

- Use WPF `Runtime details > Clear setup` for the temporary jobs/scratch/endpoint-job areas, or remove only the temporary
  development folders created for this test.

Post-completion user test: Mandatory. This is not a runner-blocking gate because the runner has no remaining
implementation work after plan completion.

## Correct Ownership / Boundary

- Application: preparation orchestration policy, endpoint-preparation request/result contracts, manifest compatibility,
  fallback rules, progress aggregation semantics.
- Infrastructure: filesystem scan/hash implementations, JSON/JSONL manifest and endpoint-preparation artifact persistence.
- Service host / master role: HTTP endpoint translation, task lifetime, endpoint job submission and polling, composition.
- Endpoint service: trusted-master authorization, optional restricted-path enforcement, endpoint-local scan/hash execution,
  endpoint preparation result artifacts.
- Presentation: display progress, current activity, cancellation state, and user-facing failure messages. It must not own
  hashing, filesystem traversal, endpoint policy, or compare/plan decisions.
- Domain: stable concepts only if new endpoint-preparation state/value types are genuinely domain-level and not transport
  details.

## Behavior-Preserving Boundary

Behavior that must remain unchanged:

- WPF still requires preflight and plan review before execution.
- Existing source/destination manifest schema remains consumable by current comparers.
- Existing CLI scan/compare/plan behavior remains compatible unless explicitly extended later.
- Existing master-only wizard scan tasks continue to work for local or fallback scenarios.
- Endpoint service does not execute arbitrary commands.
- Endpoint restricted-path policy, when configured, is checked before endpoint-local destination reads.
- Copy/update execution, staged transfer, ready markers, endpoint verification/finalization, reports, and job status remain
  unchanged.
- Destination preparation must not modify destination files.
- Existing tests for scan, compare, plan review, WPF prepare flow, endpoint trust, and restricted-path policy must remain green.

Intentional behavior changes:

- Source and destination prepare scans should be concurrent where safe.
- Destination tree hashing should become endpoint-local when endpoint preparation is supported and trusted.
- Step 1 progress should identify and aggregate concurrent source/destination preparation work coherently.

## Affected Areas

Likely affected files/classes:

- `src/AegisSync.Application/Ports/IMasterControlClient.cs`
- `src/AegisSync.Application/Services/WizardEngineService.cs`
- `src/AegisSync.Application/Services/WizardTaskService.cs`
- `src/AegisSync.Application/Services/ScanService.cs`
- `src/AegisSync.Application/Services/EndpointService.cs`
- `src/AegisSync.Application/Services/StagedTransferExecutor.cs` for progress-contract reuse only if needed
- `src/AegisSync.Service/Http/MasterEngineEndpoints.cs`
- `src/AegisSync.Service/Program.cs`
- `src/AegisSync.Service/Roles/*`
- `src/AegisSync.Infrastructure/*` endpoint job/artifact stores, manifest readers/writers, filesystem adapters
- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- `src/AegisSync.Presentation/ViewModels/NewJobWizardViewModel.cs`
- `tests/AegisSync.Application.Tests/*`
- `tests/AegisSync.Infrastructure.Tests/*`
- `tests/AegisSync.Service.Tests/*`
- `tests/AegisSync.Presentation.Tests/*`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- `.ai/context/HANDOFF.md`

## Risks

- Highest-risk step: adding endpoint-local preparation scan/hash without weakening endpoint trust or restricted-path policy.
- Regression risk: WPF cancellation may leave one of two concurrent preparation tasks running if active-task tracking is incomplete.
- Regression risk: endpoint-produced manifests may differ subtly from master-produced manifests and break compare or plan review.
- Performance risk: running source and destination hash scans concurrently on the same physical machine during local smoke tests can
  increase contention; tests should cover behavior, not assume throughput.
- Artifact risk: introducing endpoint preparation job/result artifacts needs versioning and clear cleanup behavior.
- Runtime topology risk: adding an endpoint HTTP API would be a larger topology change. Prefer file-based endpoint job artifacts unless
  a later decision explicitly chooses otherwise.
- User-visible risk: progress may become confusing if source and destination phases update the same text without labels.
- Rollback strategy: keep master-only preparation scans as a compatible path; endpoint-local preparation can be disabled or bypassed
  while preserving existing plan generation.

## Execution Control

Codex may execute this plan stage by stage using the `plan-runner` skill.

Codex must stop before proceeding when:

* an open question affects the current or next stage;
* tests or verification fail;
* verification cannot be run and the stage is risky;
* implementation differs materially from the plan;
* a new design or safety decision is discovered;
* public behavior, durable formats, safety guarantees, dependency direction, or runtime topology may change;
* a review stop point is reached;
* user testing or manual verification is required.

Open questions are decision gates. Codex must ask the user for input before implementing behavior that depends on them.

The runner may continue automatically from one stage to the next only when the completed stage explicitly allows it,
verification passes, and no stop condition applies.

Before the plan is completed or archived, the runner must update **Final User Test Instructions** so the user knows
exactly how to test the fully implemented result and whether that user test is mandatory after completion.

## Runner State

Next stage: Stage 1 - Characterize Current Prepare Concurrency and Settle Master-Task Parallelism
Last runner update: None yet

Stage 1 status: Pending
Stage 2 status: Pending
Stage 3 status: Pending
Stage 4 status: Pending
Stage 5 status: Pending
Stage 6 status: Pending
Stage 7 status: Pending

Notes:

- A local worktree may already contain a candidate change that starts master-side source/destination wizard scan tasks in parallel and
  fixes aggregate Step 1 scan progress accounting. Treat that candidate as uncommitted implementation evidence; verify and either
  keep, revise, or replace it during Stage 1.
- Endpoint-local destination preparation scan/hash is not implemented at plan creation time.

## Review Stop Points

- Stop after Stage 2 because it defines endpoint preparation artifact contracts and authorization behavior.
- Stop after Stage 3 because it changes endpoint service responsibility and endpoint artifact handling.
- Stop after Stage 4 because it changes master orchestration and runtime topology behavior for WPF preparation.
- Stop after Stage 5 if user-visible progress semantics or cancellation behavior changed materially.
- Stop after Stage 6 for code review findings.
- Stop after Stage 7 before moving the plan to completed.

## Implementation Stages

### Stage 1 - Characterize Current Prepare Concurrency and Settle Master-Task Parallelism

Stage type: Implementation / Verification
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- No
- Reason: This stage should preserve the existing master-only behavior while making source/destination wizard tasks concurrent.

Runner may continue automatically after this stage:
- Yes
- Reason: Continue if tests pass and cancellation/error behavior remains equivalent.

Goal:

Ensure current WPF prepare-run source/destination scan tasks can start concurrently in the existing master HTTP wizard-task model,
with correct aggregate progress and cancellation of all active preparation tasks.

Affected files/classes:

- `CompareStepViewModel`
- `NewJobWizardViewModel`
- `FakeMasterControlClient`
- Presentation tests around wizard scan/progress/cancel behavior

Concrete implementation steps:

1. Characterize current scan task start order and progress aggregation.
2. Ensure source and destination scan tasks are started before either side must finish.
3. Track all active wizard task IDs for cancellation.
4. Exclude preliminary capacity-sizing scans from the final aggregate source+destination scan progress.
5. Preserve per-side error messages such as `Source scan failed` and `Destination scan failed`.
6. Add or update Presentation tests for concurrent start, cancellation, error messages, ETA, and aggregate counts/bytes.

Behavior that must remain unchanged:

- WPF still waits for both manifests before plan generation.
- Existing capacity gate behavior remains unchanged.
- Existing plan review behavior remains unchanged.
- Master-only scan tasks remain available.

Tests to add/update:

- Presentation test proving source and destination hash scans start before either completes.
- Presentation test proving cancel requests all active scan tasks.
- Presentation tests for progress totals and ETA.
- Existing wizard tests must remain green.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet build AegisSync.slnx -nodeReuse:false
```

Risks:

- Active-task tracking may miss a task if one start call fails before the other.
- Concurrent progress updates may make the UI text appear to jump between sides.

Rollback point:

- Revert the WPF prepare-flow concurrency change while keeping characterization tests disabled or adjusted.

Stop/review criteria:

- Stop if cancellation cannot safely cancel both active tasks.
- Stop if scan failures lose useful per-side context.

Documentation impact:

- Update `.ai/context/progress.md` if this stage lands before endpoint-local preparation work.

Follow-on actions:

- Stage 2 designs endpoint-local preparation contracts.

Final user test instructions impact:

- The final instructions should mention that source/destination master tasks now start concurrently even before endpoint-local hashing is complete.

Completion criteria:

- Source/destination master wizard scan tasks run concurrently.
- Aggregate progress no longer double-counts preliminary sizing scans.
- Focused Presentation tests and solution build pass.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 2 - Define Endpoint Preparation Contract

Stage type: Decision / Implementation
Status: Pending

User input required before this stage:
- Conditional. Ask if implementation evidence suggests file-based endpoint preparation artifacts are unsuitable.

Review stop after this stage:
- Yes
- Reason: This stage defines new endpoint job/result artifacts and authorization behavior.

Runner may continue automatically after this stage:
- No
- Reason: Endpoint preparation contracts affect durable artifacts, endpoint trust, and runtime topology.

Goal:

Define the Application-level request/result model for trusted endpoint-local destination scan/hash work.

Affected files/classes:

- Application endpoint preparation request/result models
- Endpoint job/result artifact models
- Manifest writer/reader contracts if endpoint output needs metadata additions
- Application tests

Concrete implementation steps:

1. Choose the endpoint preparation transport shape. Default: file-based endpoint job/result artifacts under the endpoint jobs root.
2. Define a narrow endpoint operation for destination tree scan/hash, not arbitrary command execution.
3. Include required fields: request ID, profile/folder-pair identity, root path, hash mode, manifest output intent, master identity,
   endpoint identity, key ID, signature, created time, schema version.
4. Define result fields: status, manifest path or manifest payload reference, file/error/byte counts, failure reason, progress summary,
   started/completed timestamps.
5. Define progress event shape if live endpoint preparation progress is persisted separately.
6. Define validation rules for unsafe IDs, malformed paths, missing signatures, unsupported hash algorithms, and restricted-path rejection.
7. Add tests for contract validation and fail-closed parsing.

Behavior that must remain unchanged:

- Existing ready-marker staged payload protocol remains unchanged.
- Existing scan manifest schema remains compatible with comparers.

Tests to add/update:

- Application contract tests for valid/invalid endpoint preparation requests/results.
- Artifact parsing tests for malformed and future values.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
```

Risks:

- Accidentally making the endpoint operation too broad.
- Under-specifying authorization and path policy.

Rollback point:

- Remove the unused endpoint preparation contract before wiring endpoint execution.

Stop/review criteria:

- Stop if transport choice is unclear.
- Stop if contract cannot be made inspectable and fail-closed.

Documentation impact:

- Record the durable endpoint preparation decision in `.ai/context/decisions.md` or formal docs after implementation is accepted.

Follow-on actions:

- Stage 3 implements endpoint execution for the contract.

Final user test instructions impact:

- Add artifact names/locations once finalized.

Completion criteria:

- Endpoint preparation contract is defined, tested, and narrow.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 3 - Implement Endpoint-Local Scan/Hash Execution

Stage type: Implementation
Status: Pending

User input required before this stage:
- No, if Stage 2 contract was approved.

Review stop after this stage:
- Yes
- Reason: This changes endpoint service responsibility and endpoint artifact behavior.

Runner may continue automatically after this stage:
- No
- Reason: Endpoint safety and restricted-path behavior need review.

Goal:

Teach the endpoint service to process endpoint preparation scan/hash requests and write trusted destination manifest results.

Affected files/classes:

- `EndpointService`
- endpoint job stores/readers/writers
- scan/hash services or adapters
- endpoint recovery/abandonment handling if preparation jobs can be interrupted
- Application/Infrastructure endpoint tests

Concrete implementation steps:

1. Add endpoint claim/processing for preparation scan/hash requests.
2. Verify trusted-master authorization before local endpoint file access.
3. Enforce optional restricted-path policy before local endpoint file access.
4. Run streaming scan/hash locally on the endpoint.
5. Write manifest and result artifacts durably.
6. Emit progress samples at a throttled cadence.
7. Handle cancellation/interruption with durable failure or abandoned state.
8. Add tests for success, authorization failure, restricted-path rejection, malformed request, scan error entries, cancellation,
   and restart/recovery classification.

Behavior that must remain unchanged:

- Staged payload ready-marker processing remains unchanged.
- Endpoint finalization remains checksum-gated.
- Endpoint does not decide sync policy.

Tests to add/update:

- Application endpoint service tests.
- Infrastructure filesystem/artifact tests.
- Service-host tests if endpoint role wiring changes.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Infrastructure.Tests\AegisSync.Infrastructure.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
```

Risks:

- Endpoint job recovery may leave active preparation jobs ambiguous.
- Manifest output paths may accidentally escape intended endpoint-controlled roots.

Rollback point:

- Disable endpoint preparation request processing and keep master-only preparation path.

Stop/review criteria:

- Stop if endpoint authorization or restricted-path tests are incomplete.
- Stop if endpoint preparation artifacts are not durable and inspectable.

Documentation impact:

- Update system architecture and safety docs after wiring is accepted.

Follow-on actions:

- Stage 4 wires master orchestration.

Final user test instructions impact:

- Add endpoint artifact inspection steps.

Completion criteria:

- Endpoint can produce a destination manifest locally from a trusted, policy-compliant preparation request.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 4 - Wire Master Preparation Orchestration

Stage type: Implementation
Status: Pending

User input required before this stage:
- Conditional. Ask before choosing any fallback that reads destination contents from the master when endpoint-local preparation fails.

Review stop after this stage:
- Yes
- Reason: This changes runtime topology behavior for WPF preparation.

Runner may continue automatically after this stage:
- No
- Reason: Requires integrated verification and likely manual testing.

Goal:

Have the master service submit endpoint-local destination preparation work while running source scan/hash locally, then build the plan from the two manifests.

Affected files/classes:

- `WizardTaskService`
- `WizardEngineService`
- master endpoint job submission/polling services
- HTTP wizard task DTOs
- service host composition
- Service and Presentation tests

Concrete implementation steps:

1. Add an Application orchestration service for paired preparation scan/hash.
2. Start source master scan/hash and destination endpoint preparation request concurrently.
3. Poll/read endpoint preparation progress and result.
4. Merge progress into a UI-neutral task status shape.
5. Feed the source manifest and endpoint-produced destination manifest into existing plan generation.
6. Define explicit fallback behavior for no endpoint, unavailable endpoint, local-only profiles, and unsupported sync modes.
7. Add service contract tests for successful endpoint-local preparation and failure cases.

Behavior that must remain unchanged:

- Plan generation uses existing comparers and plan generators.
- WPF still receives wizard task status through master HTTP.
- Existing master-only scan path still works where endpoint-local preparation is not applicable.

Tests to add/update:

- Service HTTP contract tests.
- Application orchestration tests.
- Presentation tests for progress/status labels and failure text.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Application.Tests\AegisSync.Application.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Service.Tests\AegisSync.Service.Tests.csproj -nodeReuse:false
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
dotnet test AegisSync.slnx -nodeReuse:false
```

Risks:

- Grouped multi-folder-pair preparation can create too many endpoint jobs at once.
- Fallback behavior can become unsafe or surprising if not explicit.

Rollback point:

- Feature flag or policy switch back to master-only preparation.

Stop/review criteria:

- Stop if fallback behavior requires owner decision.
- Stop if master/endpoint progress aggregation becomes ambiguous.

Documentation impact:

- Update formal docs and `.ai/context` after accepted wiring.

Follow-on actions:

- Stage 5 polishes progress/ETA and WPF display.

Final user test instructions impact:

- Add master/endpoint startup commands and expected UI labels.

Completion criteria:

- A trusted endpoint-backed folder pair can prepare a plan using master-local source hashing and endpoint-local destination hashing.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 5 - Progress, ETA, Cancellation, and UI Polish

Stage type: Implementation / Verification
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Conditional
- Reason: Stop if labels, ETA semantics, or cancellation behavior differ materially from the existing UI contract.

Runner may continue automatically after this stage:
- Yes, if verification passes and no user-visible semantics require review.

Goal:

Make WPF Step 1 display concurrent source/master and destination/endpoint preparation work clearly.

Affected files/classes:

- `CompareStepViewModel`
- WPF prepare-run view if display structure must change
- Presentation progress helpers/tests
- Service task progress DTOs if endpoint progress needs new fields

Concrete implementation steps:

1. Label source/master and destination/endpoint work distinctly.
2. Aggregate total known files/bytes without double counting preliminary sizing scans.
3. Show current side/path and endpoint-side status without flicker.
4. Calculate ETA from discovered concurrent work using cautious wording.
5. Ensure cancel cancels source scan and endpoint preparation request.
6. Add tests for displayed labels, aggregate progress, ETA, cancellation, and failure text.

Behavior that must remain unchanged:

- UI remains a display/control surface.
- Step 1 still explains that no files are copied or changed during preparation.

Tests to add/update:

- Presentation tests.
- WPF tests only if View/XAML behavior changes and can be tested without brittle automation.

Verification commands or manual checks:

```powershell
dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false
```

Risks:

- Progress text can become too dense.
- ETA can overpromise if source and endpoint progress have uneven samples.

Rollback point:

- Keep endpoint-local orchestration but simplify UI display to conservative labels and `estimating`.

Stop/review criteria:

- Stop if ETA confidence or wording needs owner input.

Documentation impact:

- Update UI behavior docs if labels/semantics change.

Follow-on actions:

- Stage 6 code review.

Final user test instructions impact:

- Update UI observation steps.

Completion criteria:

- Step 1 progress is understandable and truthful for concurrent master/endpoint preparation.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 6 - Code and Architecture Review

Stage type: Review
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Yes
- Reason: Non-trivial endpoint/runtime topology changes require review disposition before documentation closure.

Runner may continue automatically after this stage:
- No
- Reason: High-severity findings may require owner decision.

Goal:

Review implementation for safety, layering, endpoint trust, artifact durability, cancellation/recovery, and UI ownership.

Affected files/classes:

- All files changed in Stages 1-5.

Concrete implementation steps:

1. Use `.ai/skills/code-review.md`.
2. Use `.ai/skills/architecture-review.md` if ownership or topology changed materially.
3. Resolve accepted findings or record explicit deferrals.
4. Re-run focused tests after fixes.

Behavior that must remain unchanged:

- No new behavior except review fixes.

Tests to add/update:

- Tests for accepted findings.

Verification commands or manual checks:

```powershell
dotnet test AegisSync.slnx -nodeReuse:false
```

Risks:

- Review may identify a need to adjust endpoint artifact contract or fallback behavior.

Rollback point:

- Revert endpoint-local preparation wiring while preserving tests/notes that identify the gap.

Stop/review criteria:

- Stop if high-severity safety, topology, or artifact findings remain unresolved.

Documentation impact:

- Review findings drive Stage 7 docs.

Follow-on actions:

- Stage 7 documentation refresh.

Final user test instructions impact:

- Include any new safety/failure checks found during review.

Completion criteria:

- Review findings have clear disposition and verification has passed.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 7 - Documentation Refresh and Plan Closure

Stage type: Documentation / Cleanup
Status: Pending

User input required before this stage:
- No, unless implementation and documentation disagree.

Review stop after this stage:
- Yes
- Reason: Plan should not move to completed until docs and final user test instructions are accurate.

Runner may continue automatically after this stage:
- No
- Reason: This is the closure stage.

Goal:

Update durable docs and agent context to describe endpoint-local destination preparation scan/hash and Master/Endpoint
parallelization accurately.

Affected files/classes:

- `README.md` if user-facing setup changes.
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-UIBehaviour.md`
- `.ai/context/architecture.md`
- `.ai/context/decisions.md`
- `.ai/context/progress.md`
- `.ai/context/HANDOFF.md`
- `AegisSync.slnx` if moving the plan to completed.

Concrete implementation steps:

1. Use `.ai/skills/documentation-refresh.md`.
2. Document that endpoint-local preparation hashing is available when endpoint trust/configuration supports it.
3. Document fallback or failure behavior honestly.
4. Update final user test instructions in this plan.
5. Recommend moving this plan to `.ai/implementation-plans/completed/` after user acceptance.

Behavior that must remain unchanged:

- Documentation-only stage.

Tests to add/update:

- None unless source/project files are changed during docs closure.

Verification commands or manual checks:

```powershell
rg -n "endpoint-local preparation|preparation scan|scan/hash|parallel" README.md docs .ai
git diff --check
```

Risks:

- Docs may overstate endpoint-local preparation support before all modes are implemented.

Rollback point:

- Revert inaccurate documentation edits.

Stop/review criteria:

- Stop if implementation and docs disagree.

Documentation impact:

- This is the documentation stage.

Follow-on actions:

- Move the plan to completed after implementation and user test acceptance.

Final user test instructions impact:

- Must be finalized and surfaced in the runner's completion report.

Completion criteria:

- Durable docs and `.ai/context` accurately describe Master/Endpoint preparation parallelization.
- Plan closure recommendation is ready.

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

## Overall Verification Strategy

- Characterization and Presentation tests for WPF prepare-run concurrency, cancellation, and progress.
- Application tests for endpoint preparation contracts and orchestration.
- Endpoint service tests for authorization, restricted-path enforcement, local scan/hash success/failure, cancellation, and durable results.
- Infrastructure tests for endpoint preparation artifact persistence and manifest compatibility.
- Service HTTP tests for master-side orchestration and wizard task progress.
- Full solution verification before closure:

```powershell
dotnet test AegisSync.slnx -nodeReuse:false
```

Manual verification is required because the main benefit is runtime topology and elapsed prepare time across FIREBIRD/AEGIS.

## Follow-on Reviews and Documentation

- `code-review` is required after implementation because this is cross-layer, endpoint-sensitive, and cancellation/recovery-sensitive.
- `architecture-review` is required if endpoint preparation introduces new service contracts, artifacts, or runtime topology behavior.
- `documentation-refresh` is required before closure because this changes current project state, topology behavior, and user-visible prepare-run performance.

## Documentation Impact

Expected documentation updates after implementation:

- System architecture: endpoint-local preparation scan/hash lifecycle.
- Requirements/quality docs if endpoint preparation becomes an implemented capability.
- Performance design: prepare-run concurrency and ETA assumptions.
- UI behavior: Step 1 progress labels and endpoint-side preparation status.
- Project guide: local development topology and manual test instructions if new commands/artifacts are exposed.
- `.ai/context` progress/handoff/decisions.

## Open Questions

1. Should endpoint-local preparation use the existing file-based endpoint job/result folders as the default transport?
   - Suggested default: Yes, because it preserves inspectability and avoids adding an endpoint network API.
2. When endpoint-local preparation is unavailable, should WPF fail closed or allow an explicit master-over-network fallback?
   - Suggested default: fail visibly for endpoint-backed jobs unless the profile/job explicitly allows master-readable fallback.
3. How many folder pairs may prepare concurrently against one endpoint?
   - Suggested default: start with one source/destination pair at a time per named job, but source and destination within the pair run concurrently.
4. Should endpoint preparation manifests be written into master scratch after transfer from endpoint results, or referenced from endpoint result artifacts?
   - Suggested default: master imports/copies the endpoint-produced manifest into master scratch so existing plan code can consume local paths.
5. Should endpoint preparation progress reuse existing hash progress event shapes or define a separate progress projection?
   - Suggested default: reuse concepts but define a distinct endpoint preparation progress artifact to avoid confusing it with staged payload verification.

## Completion Log

- 2026-06-03: Created plan after Large File Test revealed that current prepare-run work needs both immediate source/destination task
  concurrency and a larger endpoint-local destination hashing design.
