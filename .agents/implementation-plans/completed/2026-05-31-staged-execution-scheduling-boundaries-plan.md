# Implementation Plan: Staged Execution Scheduling Boundaries

Status: Completed
Created: 2026-05-31
Last updated: 2026-06-01
Owner/context: AegisSync Phase 9.2/9.3 safety and concurrency planning
Plan file: `.agents/implementation-plans/completed/2026-05-31-staged-execution-scheduling-boundaries-plan.md`

## Related Docs

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-SafetyRequirements.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/service-and-job-design.md`
- `.agents/skills/refactor-planning/SKILL.md`
- `.agents/skills/plan-runner/SKILL.md`
- `.agents/skills/code-review/SKILL.md`
- `.agents/skills/documentation-refresh/SKILL.md`

## Goal

Prepare Phase 9.2 destination-space scheduling and Phase 9.3 bounded staged concurrency without turning `StagedTransferExecutor` into a broad orchestrator.

The end state is an Application-owned scheduling boundary where:

- destination-space safety and action ordering are handled by a focused scheduler/planner component;
- bounded staged execution scheduling is handled by a focused execution scheduler;
- per-action staging, checksum proof, endpoint polling, and action state mapping remain cohesive and testable;
- service, CLI, and WPF stay translation/composition layers.

## Non-goals

- Do not implement full Phase 9.3 parallel transfer behavior in the first stage.
- Do not weaken checksum proof, source drift checks, endpoint verification, ready-marker rules, or finalization safety.
- Do not move scheduling policy into Infrastructure, WPF, or HTTP endpoints.
- Do not change user-visible run behavior until a stage explicitly says it may.
- Do not introduce broad concurrency before pause, cancel, recovery, ETA/progress, and endpoint-polling semantics are characterized.

## Assumptions

- Phase 9.2 destination-space safety should be implemented before Phase 9.3 bounded concurrency.
- The current sequential `StagedTransferExecutor` behavior is coherent and should be preserved until replacement behavior is explicitly tested.
- A bounded execution scheduler can initially run with a sequential implementation, creating the seam before enabling concurrency.
- Per-action execution should remain the smallest cohesive unit that knows how to stage, verify with the endpoint, and map results back to action state.

## Current Problem

`src/AegisSync.Application/Services/StagedTransferExecutor.cs` currently owns a sequential loop plus per-action execution details:

- pause/cancel gates between actions;
- source validation and source checksum proof;
- staging copy;
- progress emission;
- endpoint verification/finalization polling;
- result-to-action-state mapping.

That is acceptable while execution is sequential. Phase 9.2 destination-space scheduling and Phase 9.3 bounded concurrency would add action ordering, capacity simulation, in-flight limits, and concurrent polling. Adding all of that directly to `StagedTransferExecutor` would make it an orchestration hub with too many reasons to change.

## Refactor Verdict

Refactor is justified before Phase 9.3.

The safe path is staged and behavior-preserving first: introduce scheduling boundaries and tests while keeping execution sequential, then add destination-space scheduling, and only then add bounded concurrency.

## Desired End State

Application layer owns these roles explicitly:

- `DestinationSpaceScheduler` or equivalent: decides safe action ordering and validates projected destination free space, including delete-first and shrinking-overwrite-first behavior.
- `StagedExecutionScheduler` or equivalent: schedules approved executable actions, initially sequential and later bounded-concurrent.
- `StagedTransferExecutor` or a renamed per-action executor: performs one staged action safely and reports durable action progress/results.

The HTTP service, CLI, and WPF remain callers/observers. They do not decide action ordering, free-space policy, or concurrency policy.

## Correct Ownership / Boundary

- Domain: stable concepts only if new value objects are truly domain concepts.
- Application: destination-space scheduling policy, execution scheduling policy, per-action transfer orchestration, progress semantics.
- Infrastructure: filesystem free-space reads, file operations, HTTP client/server plumbing, persistence implementations.
- Service host/CLI: composition and request/response translation.
- Presentation: display only.

## Behavior-Preserving Boundary

The first implementation stage must preserve current sequential behavior. Any changed ordering, concurrency, status text, event sequence, report content, or progress semantics must be deferred until a stage explicitly permits and tests it.

## Affected Areas

- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- `src/AegisSync.Application/Services/PreflightService.cs`
- `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
- `src/AegisSync.Application/Services/StagedTransferExecutorOptions.cs`
- Service and CLI composition roots
- Application tests for staged transfer execution and preflight/free-space behavior
- Infrastructure/service integration tests that exercise staged execution and recovery

## Risks

- Concurrency can break pause/cancel semantics if in-flight actions are not accounted for.
- Concurrency can produce misleading progress/ETA if copy and verification streams are not represented separately.
- Reordering actions for free-space safety can change user expectations if plan review does not expose the final execution order clearly enough.
- Endpoint polling can become noisy or unfair if multiple in-flight actions poll independently without coordination.
- Resume/recovery can become ambiguous if scheduler state is not durable or reconstructable.

## Execution Control

Use `.agents/skills/plan-runner/SKILL.md` when executing this plan.

Run only this active plan unless the user explicitly approves combining it with another active plan.

After each stage:

1. update the stage status;
2. update Runner State;
3. record verification;
4. classify the end-of-stage user action as blocking or non-blocking;
5. continue automatically to the next stage when verification passes and no blocking action remains.

Open questions are decision gates. Ask the user before implementing behavior that depends on them.
Questions with accepted defaults in this plan are non-blocking unless implementation evidence contradicts
the default or the stage text explicitly marks the question as blocking. Stage 4's concurrency policy
questions are blocking before non-sequential execution may be implemented or enabled.

## Runner State

- Next stage: None - plan completed
- Last runner update: 2026-06-01 - Stage 6 documentation refresh completed and plan archived.
- Stage 1 status: Complete
- Stage 2 status: Complete
- Stage 3 status: Complete
- Stage 4 status: Complete
- Stage 5 status: Complete
- Stage 6 status: Complete
- Notes: Destination-space proof is now a required execution dependency for CLI `execute` and
  master submit processing. Stage 4 policy is a single ordered operation track plus a single
  ordered validation track; actual non-sequential execution remains deferred until durable
  in-flight state, destination-space back-pressure, and progress projection are implemented.

## End-of-Stage Gates

- Stage 1 is non-blocking if proposed seams preserve current behavior and verification passes.
  Stop only if the seam requires service/UI policy ownership or current behavior is not understood.
- Stage 2 is non-blocking if destination-space ordering follows the accepted Phase 9.2 model and
  verification passes. Stop if execution order changes create a plan-review/user-facing decision.
- Stage 3 is non-blocking if behavior remains sequential and verification passes.
- Stage 4 is blocking before implementation unless concurrency limits, default behavior, and
  opt-in/default policy have been confirmed. It is also blocking if non-sequential execution would
  be enabled without progress/recovery support.
- Stage 5 is non-blocking if code-review findings are resolved or clearly deferred without owner
  decision. Stop if high-severity findings remain or require product/architecture input.

## Implementation Stages

### Stage 1 - Characterize and Draw Scheduling Boundaries

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if current execution behavior is not understood
  well enough to preserve, a proposed seam requires service/UI policy ownership, or verification fails.

Goal: Establish behavior-preserving tests and identify the minimum Application interfaces/classes needed for scheduling.

Affected files:

- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- `tests/AegisSync.Application.Tests/Services/StagedTransferExecutorTests.cs`
- `tests/AegisSync.Application.Tests/Services/ExecutorOuterCatchStateTests.cs`
- new Application test files if useful

Concrete steps:

1. Read existing staged execution tests and identify coverage for action order, pause, cancel, failure, checksum mismatch, endpoint verification failure, and terminal job status.
2. Add characterization tests for any important sequential behavior that is currently implicit.
3. Sketch Application-owned interfaces/classes for destination scheduling and staged execution scheduling without changing runtime behavior.
4. Keep the current sequential loop intact unless a small extraction is necessary and covered by tests.

Behavior that must stay unchanged:

- Actions run in the same order as today.
- One action is active at a time.
- Existing event states and report content remain unchanged.
- Existing pause, resume, cancel, and terminal status behavior remains unchanged.

Tests:

- `dotnet test AegisSync.slnx -nodeReuse:false`
- If time is tight, run targeted Application staged execution tests first, then full solution before completion.

Verification:

- Characterization tests fail before the behavior is changed and pass after.
- No production behavior changes are introduced in this stage.

Risks:

- Tests may over-specify incidental event ordering. Keep assertions focused on safety and externally meaningful behavior.

Rollback:

- Remove new characterization tests/interfaces if the seam proves wrong before production code depends on them.

Stop criteria:

- Stop if the current execution behavior is not understood well enough to preserve it.
- Stop if a proposed seam would require service or UI policy ownership.

Docs impact:

- None expected unless a new boundary is accepted.

Follow-on:

- Stage 2 introduces destination-space scheduling.

Completion criteria:

- Sequential behavior is covered by focused tests.
- Proposed scheduling boundaries are visible in code or in a short design note in the plan completion log.

Runner completion update:

- Mark Stage 1 complete, set Next stage to Stage 2, and summarize any added characterization tests or discovered gaps.

### Stage 2 - Add Destination-Space Scheduling Component

Status: Complete

User input required before work starts: No, unless implementation discovers a policy gap not covered by the Phase 9.2 plan.

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if execution order changes create a plan-review
  display decision, destination volume identity cannot be determined safely, or verification fails.

Goal: Add an Application-owned scheduler for destination-space safety and run-order planning.

Affected files:

- `src/AegisSync.Application/Services/PreflightService.cs`
- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- new Application scheduler/model files
- Application tests for free-space scheduling

Concrete steps:

1. Model per-destination-volume projected space deltas for approved executable actions.
2. Apply the hard minimum free-space buffer policy.
3. Order safe space-releasing actions first: deletes, then shrinking overwrites, then copies and growing overwrites.
4. Ensure user-chosen `Ignore` actions do not contribute executable deltas.
5. Return an explicit failure result if no safe ordering can satisfy the space requirement.
6. Wire the scheduler into preflight/execution only after tests prove behavior.

Behavior that must stay unchanged:

- Existing plan approval semantics remain unchanged.
- Destructive actions remain explicit planned actions.
- A failed free-space schedule blocks execution rather than silently weakening safety.

Tests:

- Unit tests for single-volume and multi-volume projected free-space scheduling.
- Tests for missing destination folders using nearest existing parent/root behavior.
- Tests for ignored actions and shrinking overwrites.
- Existing preflight and staged execution tests.

Verification:

- `dotnet test tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj -nodeReuse:false`
- `dotnet test AegisSync.slnx -nodeReuse:false`

Risks:

- Reordering execution can surprise users if visible plan ordering and execution ordering diverge.

Rollback:

- Disable wiring and keep scheduler tests/model for review if behavior needs UX discussion.

Stop criteria:

- Stop if user-visible execution order needs a plan-review display decision.
- Stop if destination volume identity cannot be determined safely through current abstractions.

Docs impact:

- Update Phase 9.2 implementation plan/progress docs if behavior ships.

Follow-on:

- Stage 3 introduces a sequential execution scheduler seam.

Completion criteria:

- Destination-space scheduling is Application-owned, tested, and not implemented in HTTP/WPF.

Runner completion update:

- Mark Stage 2 complete, set Next stage to Stage 3, and record any execution-order UX follow-up.

### Stage 3 - Introduce Sequential Staged Execution Scheduler Seam

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if the scheduler starts knowing staging/finalization
  details, behavior is no longer sequential, or verification fails.

Goal: Move outer execution scheduling out of per-action execution while preserving sequential behavior.

Affected files:

- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- new Application scheduler files
- Application tests
- Service/CLI composition roots if constructor wiring changes

Concrete steps:

1. Extract a scheduler that receives approved scheduled actions and invokes per-action execution.
2. Keep the implementation sequential.
3. Keep pause/cancel gates equivalent to current behavior.
4. Keep event emission, action states, and report content equivalent.
5. Ensure recovery/resume still identifies active and terminal actions correctly.

Behavior that must stay unchanged:

- No parallel execution yet.
- Current pause/cancel semantics remain unchanged.
- Current progress and report semantics remain unchanged.

Tests:

- Existing staged executor tests.
- New tests proving sequential scheduler order and pause/cancel gate behavior.

Verification:

- `dotnet test tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj -nodeReuse:false`
- `dotnet test AegisSync.slnx -nodeReuse:false`

Risks:

- Splitting classes can accidentally duplicate responsibility between scheduler and executor.

Rollback:

- Collapse the seam if it does not simplify ownership before bounded concurrency work begins.

Stop criteria:

- Stop if the scheduler starts knowing details of staging protocol or endpoint finalization.

Docs impact:

- Update architecture/progress docs if the seam is accepted.

Follow-on:

- Stage 4 designs and gates bounded concurrency.

Completion criteria:

- Per-action execution and run-level scheduling are separable and tested.

Runner completion update:

- Mark Stage 3 complete, set Next stage to Stage 4, and summarize the final ownership split.

### Stage 4 - Gate Bounded Concurrency Design

Status: Complete

User input required before work starts: Yes. Confirm concurrency limits, default behavior, and whether concurrency is opt-in or default for Phase 9.3.

Review stop after stage: Yes

Runner may continue automatically after this stage: No until the concurrency policy is explicitly confirmed. After confirmation and successful verification, continue automatically unless another blocking action is listed.

End-of-stage user action:

- User action required before this stage starts: confirm concurrency limits, default behavior, and
  whether bounded concurrency is opt-in or default for Phase 9.3.
- Stop after this stage only if non-sequential execution is being enabled without adequate
  progress/recovery support, manual verification fails, or a new safety decision is required.

Goal: Convert the scheduler seam into a bounded-concurrency design only after policy decisions are explicit.

Affected files:

- Application scheduler files
- progress/ETA services
- endpoint polling client abstractions
- recovery and job state tests

Concrete steps:

1. Decide maximum in-flight copies and maximum in-flight endpoint verifications.
2. Decide fairness and back-pressure rules.
3. Decide how pause/cancel affects already in-flight actions.
4. Decide what state must be durable for recovery.
5. Add tests before enabling non-sequential behavior.

Behavior that must stay unchanged:

- Checksum proof and endpoint-local verification remain mandatory.
- Pause/cancel remain explicit and visible.
- Recovery remains conservative.

Tests:

- Scheduler unit tests with bounded workers.
- Integration tests for concurrent copy/verify and endpoint polling.
- Pause/cancel/recovery tests with in-flight work.

Verification:

- Full solution tests.
- Manual run with multiple files and visible progress, if WPF/service behavior is affected.

Risks:

- Concurrency can create hard-to-debug timing bugs.
- ETA/progress can become misleading without projection support.

Rollback:

- Keep sequential scheduler as default; disable bounded implementation by configuration.

Stop criteria:

- Stop if progress projection is not ready to represent concurrent copy and verify streams.
- Stop if recovery cannot safely distinguish in-flight actions.

Docs impact:

- Update implementation plan, system architecture, performance/ETA design, and progress docs.

Follow-on:

- Stage 5 code review.

Completion criteria:

- A bounded concurrency design is approved, tested, and either implemented behind a safe default or explicitly deferred.

Runner completion update:

- Mark Stage 4 complete, set Next stage to Stage 5, and record any deferred Phase 9.3 work.

### Stage 5 - Code Review Follow-up

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if high-severity review findings remain unresolved,
  verification fails, or a review finding needs owner/product input.

Goal: Run `.agents/skills/code-review/SKILL.md` on the scheduling changes.

Affected files:

- All files changed in Stages 1-4

Concrete steps:

1. Perform a code-review pass focused on safety, ownership, concurrency, recovery, and tests.
2. Record findings.
3. Fix accepted findings or create follow-up plans.

Behavior that must stay unchanged:

- No new behavior unless fixing a reviewed bug.

Tests:

- Re-run relevant tests after fixes.

Verification:

- Review findings are resolved or explicitly deferred.

Risks:

- Review may uncover deeper coupling requiring a separate plan.

Rollback:

- Revert only changes made in this plan if a stage is rejected; never revert unrelated user work.

Stop criteria:

- Stop if high-severity findings remain unresolved.

Docs impact:

- Update this plan completion log with review outcome.

Follow-on:

- Stage 6 documentation refresh.

Completion criteria:

- Code review is complete and accepted findings have clear disposition.

Runner completion update:

- Mark Stage 5 complete, set Next stage to Stage 6, and summarize findings disposition.

### Stage 6 - Documentation Refresh

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Complete/archive the plan if documentation is aligned.
  Stop only if docs overstate implemented behavior or implementation and docs disagree.

Goal: Update project documentation after accepted scheduling boundary changes.

Affected files:

- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `.agents/context/progress.md`
- `.agents/context/architecture.md`
- `.agents/context/HANDOFF.md`

Concrete steps:

1. Use `.agents/skills/documentation-refresh/SKILL.md`.
2. Update architecture and progress docs to reflect accepted Application-owned schedulers.
3. Archive or close this active plan when complete.

Behavior that must stay unchanged:

- Documentation-only stage.

Tests:

- No build required unless source files changed in this stage.

Verification:

- Cross-reference paths and terminology.

Risks:

- Docs can overstate deferred Phase 9.3 behavior. Keep shipped behavior distinct from planned behavior.

Rollback:

- Revert only documentation changes from this stage if inaccurate.

Stop criteria:

- Stop if implementation and docs disagree.

Docs impact:

- This is the docs stage.

Follow-on:

- Consider architecture review if concurrency was enabled.

Completion criteria:

- Docs reflect implemented boundaries and remaining Phase 9.3 work.

Runner completion update:

- Mark Stage 6 complete and move/archive the plan according to repository convention.

## Overall Verification Strategy

- Start with characterization tests around existing sequential behavior.
- Add isolated unit tests for destination-space scheduling.
- Add scheduler tests before any concurrency is enabled.
- Run full solution tests after meaningful code changes.
- Perform manual WPF/service verification only when user-visible execution behavior changes.

## Follow-on Reviews and Documentation

- Run `.agents/skills/code-review/SKILL.md` after Stage 4 or earlier if Stage 2 changes execution ordering.
- Run `.agents/skills/documentation-refresh/SKILL.md` after accepted implementation changes.
- Run `.agents/skills/architecture-review/SKILL.md` if bounded concurrency is implemented rather than only planned.

## Documentation Impact

Expected documentation updates:

- Phase 9.2 free-space scheduling status.
- Phase 9.3 bounded concurrency architecture.
- Service/job safety checklist if new scheduler responsibilities are introduced.
- Progress/ETA design if concurrency changes rate semantics.

## Blocking and Defaulted Decisions

1. Execution-order visibility is conditionally blocking for Stage 2.
   - Default: if final execution order can differ from the reviewed action order in a meaningful
     user-visible way, stop and decide how plan review should show that before shipping the behavior.
   - If implementation preserves reviewed order or only performs non-user-visible internal ordering,
     this is not blocking.
2. Phase 9.3 bounded concurrency policy is blocking before Stage 4 starts.
   - Default direction: keep sequential as the default until recovery and progress behavior have
     been exercised.
   - The runner must ask for explicit confirmation before enabling non-sequential execution.
3. Initial concurrency limits are blocking before Stage 4 starts.
   - Decide in Stage 4 after progress projection and recovery behavior are ready.

## Completion Log

- 2026-05-31: Plan created from architectural review action item. No implementation started.
- 2026-06-01: Updated runner gates for explicit end-of-stage user-action classification. Stages
  now auto-continue when verification passes and no concrete blocking action remains, except the
  Stage 4 bounded-concurrency policy decision, which remains explicitly blocking.
- 2026-06-01: Stage 1 complete. Added staged-transfer characterization tests in
  `tests/AegisSync.Application.Tests/Services/StagedTransferExecutorTests.cs` for sequential
  multi-action ordering, pause blocking between actions, and cancel-before-next-action behavior.
  No production behavior was changed. Targeted verification
  `dotnet test tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj -nodeReuse:false`
  passed with 274 tests. Full verification `dotnet test AegisSync.slnx -nodeReuse:false` passed
  with Domain 62, Application 274, Infrastructure 100 passed/1 skipped, Presentation 130, Service
  42, and WPF smoke tests 2 skipped. Proposed Application seams remain: a destination-space
  scheduler owns free-space/action-order policy; a staged execution scheduler owns action dispatch
  and pause/cancel/concurrency gates; the staged transfer executor remains the per-action component
  for staging, checksum proof, endpoint polling, and result-to-action-state mapping. No blocking
  user action. Continuing automatically to Stage 2.
- 2026-06-01: Stage 2 complete. Added
  `src/AegisSync.Application/Services/DestinationSpaceScheduler.cs` as an Application-owned hard
  destination-space proof for approved copy actions. The scheduler accounts for destination-volume
  staging peaks, a 1 MiB minimum free-space buffer after each simulated step, ignored actions,
  report-only actions, missing destination folders via nearest-existing-parent probing, shrinking
  overwrites, and independent destination roots. `PreflightService`, CLI execute, and master plan
  submission now block when destination-space safety cannot be proved. If the scheduler can prove
  safety only by reordering actions, Stage 2 blocks with `PREFLIGHT_DESTINATION_SPACE_REORDER_REQUIRED`
  / the matching execution failure instead of silently allowing a run that the current executor
  would still execute in reviewed plan order. This leaves an explicit execution-order UX/follow-up
  for later scheduler work without changing run order in this stage. Added Application tests for
  scheduler behavior, preflight reorder-required blocking, and master submission failure artifacts;
  added `tests/AegisSync.Cli.Tests/AssemblyInfo.cs` to disable parallel CLI tests because existing
  CLI tests redirect global console streams. Verification:
  `dotnet test tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj -nodeReuse:false`
  passed with 283 tests; `dotnet test AegisSync.slnx -nodeReuse:false` passed with Domain 62,
  Application 283, Infrastructure 100 passed/1 skipped, Presentation 130, Service 42, and WPF smoke
  tests 2 skipped; `dotnet test tests/AegisSync.Cli.Tests/AegisSync.Cli.Tests.csproj -nodeReuse:false`
  passed with 7 tests; `git diff --check` passed with line-ending warnings only. No blocking user
  action. Continuing automatically to Stage 3.
- 2026-06-01: Stage 3 complete. Added
  `src/AegisSync.Application/Services/StagedExecutionScheduler.cs` with
  `IStagedExecutionScheduler` and `SequentialStagedExecutionScheduler`. The scheduler now owns
  run-level action dispatch and the between-action pause/cancel gate. `StagedTransferExecutor`
  delegates action iteration to the scheduler and remains responsible for per-action staging,
  source checksum proof, endpoint result polling, and action-state/failure mapping. No parallel
  execution was enabled and existing constructor behavior is preserved by defaulting to the
  sequential scheduler. Added
  `tests/AegisSync.Application.Tests/Services/SequentialStagedExecutionSchedulerTests.cs` for
  scheduler order, pause blocking, and cancel-before-next-action behavior. Verification:
  `dotnet test tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj -nodeReuse:false`
  passed with 286 tests; `dotnet test AegisSync.slnx -nodeReuse:false` passed with Domain 62,
  Application 286, Infrastructure 100 passed/1 skipped, Presentation 130, Service 42, and WPF smoke
  tests 2 skipped; `dotnet test tests/AegisSync.Cli.Tests/AegisSync.Cli.Tests.csproj -nodeReuse:false`
  passed with 7 tests; `git diff --check` passed with line-ending warnings only. User action
  required before Stage 4: confirm concurrency limits, default behavior, and whether bounded
  concurrency is opt-in or default for Phase 9.3.
- 2026-06-01: Stage 4 complete. User confirmed the bounded-concurrency policy as pipelined staged
  execution rather than broad parallel file operations. Initial Phase 9.3 target: one ordered
  operation/staging track and one ordered endpoint validation/finalization track, both in the
  approved plan order. Operations may advance ahead of validations, but validations must not
  overtake earlier approved actions. Destination-space handling should use scheduler back-pressure:
  if projected free space would grow too tight because staged actions are queued/in flight, dispatch
  of further staging pauses while endpoint validation/finalization continues. The user-facing file
  report remains ordered exactly as approved and should use one derived status column, with labels
  equivalent to skipped/ready/transferring/validating/OK/failed rather than separate operation and
  validation columns. A durable scheduler-side in-flight state artifact is required before enabling
  non-sequential execution, complementing the endpoint's incoming/working/completed/failed claim
  flow. Progress/ETA may initially be approximate but should be refined to represent the operation
  and validation pipeline as precisely as practical. Endpoint multi-threaded validation is a
  possible later performance option, but not part of the first pipelined default. No production
  non-sequential execution was enabled in Stage 4 because durable in-flight scheduler state and
  concurrent progress/recovery support are not implemented yet. No blocking user action. Continuing
  automatically to Stage 5 code review.
- 2026-06-01: Stage 5 code-review pass started and found a blocking safety wiring issue:
  `MasterPlanSubmissionService` and CLI `ExecuteCommand.Build` treat `DestinationSpaceScheduler`
  as optional, and the execution paths skip the hard destination-space proof when it is not supplied.
  Production composition currently wires it, but the contract allows future execution hosts/tests to
  bypass Phase 9.2 by omission. Recommended fix: make destination-space scheduling/proofing a
  required execution dependency, or provide a required `IDestinationSpaceScheduler` abstraction with
  an explicit test-only/no-op implementation only where a test intentionally does not exercise
  execution safety. User action required: approve fixing this review finding before Stage 5 can be
  marked complete and before documentation refresh continues.
- 2026-06-01: Stage 5 complete. User confirmed that AegisSync must not allow execution when
  destination-space safety cannot be proved. `MasterPlanSubmissionService` now requires
  `DestinationSpaceScheduler`; CLI `ExecuteCommand.Build` also requires it and throws if it is
  omitted. Execution gates always run the destination-space proof for space-affecting actions.
  Tests now provide explicit generous fake space only when the test is not exercising the space
  gate, and plan fixtures include expected source sizes where execution should proceed.
  Verification passed:
  `dotnet test tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj -nodeReuse:false`
  with 286 tests; `dotnet test tests/AegisSync.Cli.Tests/AegisSync.Cli.Tests.csproj -nodeReuse:false`
  with 7 tests; `dotnet test AegisSync.slnx -nodeReuse:false`; and `git diff --check` with
  line-ending warnings only. No blocking user action. Continuing automatically to Stage 6.
- 2026-06-01: Stage 6 complete. Documentation was refreshed to reflect the implemented hard
  destination-space execution gate and the accepted Phase 9.3 ordered-pipeline policy. Updated
  `README.md`, `docs/PROJECT-GUIDE.md`, `docs/AegisSync-ImplementationPlan.md`,
  `docs/AegisSync-SystemArchitecture.md`, `docs/AegisSync-CliReference.md`,
  `docs/AegisSync-Performance-Evaluation-Design.md`, `.agents/context/architecture.md`,
  `.agents/context/decisions.md`, `.agents/context/progress.md`, and `.agents/context/HANDOFF.md`.
  The plan was moved to `.agents/implementation-plans/completed/` and `AegisSync.slnx` was updated so
  Visual Studio shows it under completed. No blocking user action. Plan complete.
