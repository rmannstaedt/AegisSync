# Implementation Plan: Live Progress Projection

Status: Superseded
Created: 2026-05-31
Last updated: 2026-06-04
Owner/context: AegisSync Phase 9 live progress and ETA hardening
Plan file: `.agents/implementation-plans/superseded/2026-05-31-live-progress-projection-plan.md`
Superseded by: `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`
Supersession date: 2026-06-04

## Supersession Notice

Do not run this plan directly. Its progress-projection concerns remain valid design input, but progress ownership is now part of the
broader Orchestrator + Two Endpoint topology refactor. Carry forward useful projection ideas into the topology plan's progress,
execution, recovery, and documentation stages.

## Related Docs

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-ImplementationPlan.md`
- `docs/AegisSync-SystemArchitecture.md`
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

Replace per-poll event-log replay as the normal live-progress path with an Application-owned durable/current progress projection.

The event log remains the authoritative audit trail and repair source. The projection becomes the fast current snapshot for HTTP polling, group status, WPF display, and future concurrent execution.

## Non-goals

- Do not move progress, speed, or ETA calculation into WPF.
- Do not remove the event log or make it non-authoritative.
- Do not weaken current ETA caution rules.
- Do not increase action event volume unnecessarily.
- Do not make HTTP endpoints own progress policy.

## Assumptions

- The existing progress calculator has useful policy and can be reused or refactored behind a projection writer.
- A separate `progress.json` artifact in the job folder is preferable to overloading action state or current-state files.
- Projection writes should be throttled/coalesced so large copies do not create excessive disk churn.
- Missing or stale projection data must be repairable from existing durable event artifacts.

## Current Problem

`src/AegisSync.Service/Http/MasterHttpEndpoints.cs` computes live progress for `GET /jobs/{runId}` by loading current state and replaying events on each poll.

`src/AegisSync.Application/Services/JobExecutionProgressCalculator.cs` walks the full action event log each time. Group status can repeat that calculation per child run.

This keeps policy in Application, which is good, but polling cost grows with event-log size and group child count. It also makes Phase 9.3 concurrency harder because progress becomes a replay calculation rather than a durable current snapshot of copy and verification streams.

## Refactor Verdict

Refactor is justified.

The safe path is additive: introduce a projection artifact and store, update it during execution/recovery, and keep replay as fallback and repair. HTTP endpoints should continue translating Application-owned progress data.

## Desired End State

Each run has a compact durable progress projection, for example `progress.json`, containing:

- run id and projection version;
- action counts by status;
- copy and verify byte totals;
- current copy and verify activity;
- rate samples or enough compact sample data to compute current and last-minute rates;
- cautious ETA inputs and paused-state handling;
- last updated time;
- repair metadata if rebuilt from event log.

Application services update this projection during execution and recovery. HTTP endpoints read it through an Application service. If the projection is missing or invalid, Application rebuilds it from the event log and current state.

## Final User Test Instructions

After this plan is fully implemented, the runner must surface these instructions under
**How To Test The Completed Plan**.

Prerequisites/setup:

- Build the solution and run the normal automated verification listed in this plan.
- Start the endpoint and master service hosts with a temporary jobs root, endpoint jobs folder,
  profiles folder, and scratch folder. Use the same local development topology documented in
  `README.md`, with a pairing key shared by both services.
- Start `AegisSync.Presentation.Wpf` against the master `--http-port`.
- Use a test named job/profile with at least one folder pair containing several files and at least
  one file large enough that copy progress is visible for a few seconds.

User actions:

1. Start a reviewed run from the WPF Jobs page.
2. Open the run details pane while the run is active.
3. Confirm copy/verify counts, copied/verified bytes, current MB/s, last-minute MB/s, latest
   activity, and ETA update without requiring manual refresh and without repeated "Loading" flashes.
4. Pause and resume the run during copy or verification. Confirm the paused ETA display remains
   understandable and progress resumes after resume.
5. Detach the run details window while the run is active. Confirm the detached window remains tied
   to the selected run and continues showing coherent progress.
6. After completion, refresh/reopen the Jobs page and confirm the completed run still shows the
   final status and report links.
7. Inspect the job folder and confirm the final projection artifact named by the completion log
   exists, is valid JSON, and agrees with the final job status. The expected artifact name is
   `progress.json` unless implementation records a different name.
8. Stop and restart the master service. Confirm the run details can still be opened from durable
   state and that missing/corrupt projection fallback behavior matches the completion log.

Expected successful result:

- The UI remains responsive and progress values are stable/coherent during polling.
- The event log remains the authoritative audit trail, but normal status reads use the projection
  path described by the implementation.
- Missing or invalid projection data does not break job status; it rebuilds or falls back as
  documented.

Artifacts/UI state to inspect:

- Job folder: `job.json`, `action-events.jsonl`, `current-state.json`, reports, and the progress
  projection artifact.
- WPF Jobs page run details and detached run details.
- Master service output only if a failure occurs.

Cleanup/reset:

- Use WPF `Runtime details > Clear setup`, selecting the temporary jobs/scratch/endpoint-job areas,
  or delete only the temporary development folders created for this test.

Post-completion user test: Mandatory. This is not a runner-blocking gate because the runner has no
remaining implementation work after plan completion, but the final runner report must make clear
that the user is expected to perform this acceptance test.

## Correct Ownership / Boundary

- Application: progress projection model, update semantics, rate/ETA policy, fallback/repair behavior.
- Infrastructure: durable JSON read/write implementation if a persistence adapter is needed.
- Service host: HTTP request/response translation only.
- Presentation: display only.

## Behavior-Preserving Boundary

The first implementation should preserve existing user-visible progress values as much as possible. Any changed wording or ETA behavior must be intentional and tested.

## Affected Areas

- `src/AegisSync.Application/Services/JobExecutionProgressCalculator.cs`
- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
- `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
- job persistence abstractions/implementations if a new store is introduced
- `tests/AegisSync.Application.Tests/Services/JobExecutionProgressCalculatorTests.cs`
- service HTTP contract tests for job status/group status

## Risks

- Projection can drift from event log if updates are not atomic or repairable.
- Persisting too frequently can hurt throughput.
- Persisting too rarely can make recovery less useful.
- Group progress can become inconsistent if child projections are mixed with replayed fallback data without clear rules.
- Concurrent execution will need progress for multiple active actions, not just the latest action.

## Execution Control

Keep this plan for historical reference. See the completed topology plan at
`.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`.

If this file is inspected for context, treat its pending stages as superseded design notes, not as runnable implementation work.

After each stage:

1. update the stage status;
2. update Runner State;
3. record verification;
4. classify the end-of-stage user action as blocking or non-blocking;
5. keep **Final User Test Instructions** current;
6. continue automatically to the next stage when verification passes and no blocking action remains.

Open questions are decision gates. Ask the user before implementing behavior that depends on them.
Questions with accepted defaults in this plan are non-blocking unless implementation evidence contradicts
the default or the stage text explicitly marks the question as blocking.

## Runner State

- Next stage: None - superseded by `.agents/implementation-plans/completed/2026-06-04-orchestrator-two-endpoint-topology-plan.md`
- Last runner update: 2026-06-04 / Superseded before execution so progress work can be designed with the new Orchestrator + two Endpoint topology.
- Stage 1 status: Superseded
- Stage 2 status: Superseded
- Stage 3 status: Superseded
- Stage 4 status: Superseded
- Stage 5 status: Superseded
- Stage 6 status: Superseded
- Notes: A separate `progress.json` projection remains a useful candidate design, but the active topology plan owns any durable progress artifact decision now.

## End-of-Stage Gates

- Stage 1 is non-blocking if the projection artifact shape and fallback rules match this plan's
  defaults and verification passes. Stop only for a new durable-artifact decision or material
  deviation.
- Stage 2 is non-blocking if write cadence follows the accepted meaningful-deltas-plus-minimum-
  interval default and verification passes. Stop if persisted artifact cadence needs a different
  policy decision.
- Stage 3 is non-blocking if DTO shape and user-visible progress semantics remain stable and
  verification passes. Stop if projection-first behavior changes public output.
- Stage 5 is non-blocking if code-review findings are resolved or clearly deferred without owner
  decision. Stop if high-severity findings remain or require product/architecture input.

## Implementation Stages

### Stage 1 - Define Projection Contract and Fallback Semantics

Status: Pending

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if the stop criteria below are hit, verification fails,
  implementation deviates materially from this stage, or a new decision is required.

Goal: Add the Application projection model and fallback/repair contract without changing HTTP behavior yet.

Affected files:

- new Application progress projection model/service files
- `tests/AegisSync.Application.Tests/Services/JobExecutionProgressCalculatorTests.cs`
- new Application tests if useful

Concrete steps:

1. Define a versioned `JobProgressProjection` model in Application.
2. Define an Application port/service for reading, updating, and rebuilding projections.
3. Define fallback behavior for missing, stale, corrupt, or version-mismatched projection files.
4. Keep the current replay calculator available as the repair source.
5. Add tests for projection rebuild from event log and current state.

Behavior that must stay unchanged:

- HTTP job progress still returns current replay-calculated data until later wiring.
- Existing WPF display remains unchanged.

Tests:

- Unit tests for projection model validation and rebuild fallback.
- Existing progress calculator tests.

Verification:

- `dotnet test tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj -nodeReuse:false`

Risks:

- Projection model may encode too much HTTP DTO shape. Keep it Application-owned and UI-neutral.

Rollback:

- Remove the unused projection model/service if the contract is rejected.

Stop criteria:

- Stop if progress projection requires Infrastructure details in Application.
- Stop if the artifact shape cannot represent copy and verify streams separately.

Docs impact:

- None unless the artifact shape is accepted for implementation.

Follow-on:

- Stage 2 writes projection updates during execution.

Completion criteria:

- Projection contract is defined, tested, and independent of HTTP/WPF DTOs.

Runner completion update:

- Mark Stage 1 complete, set Next stage to Stage 2, and record the final projection artifact shape.

### Stage 2 - Update Projection During Execution

Status: Pending

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if the stop criteria below are hit, verification fails,
  implementation deviates materially from this stage, or a new decision is required.

Goal: Update the progress projection from Application execution paths while preserving existing event log behavior.

Affected files:

- `src/AegisSync.Application/Services/StagedTransferExecutor.cs`
- `src/AegisSync.Application/Services/ResumableStagedExecutor.cs`
- Application progress projection service/store files
- tests for staged execution progress

Concrete steps:

1. Update projection on action start, copy progress, endpoint verification progress, pause/resume/cancel, action terminal state, and job terminal state.
2. Throttle/coalesce writes to avoid excessive disk activity.
3. Ensure every projection update remains reconstructable from authoritative events.
4. Keep event logging unchanged.
5. Add tests for projection updates through representative staged execution paths.

Behavior that must stay unchanged:

- Existing event logs, reports, and current HTTP output remain unchanged.
- Copy/verify progress samples keep existing semantics.

Tests:

- Application staged execution tests with projection assertions.
- Existing progress calculator tests.

Verification:

- `dotnet test tests/AegisSync.Application.Tests/AegisSync.Application.Tests.csproj -nodeReuse:false`

Risks:

- Projection writes can add latency if not throttled.

Rollback:

- Disable projection writes while preserving the model and tests for repair if cadence needs redesign.

Stop criteria:

- Stop if projection updates can drift without a repair path.
- Stop if write cadence measurably harms transfer behavior.

Docs impact:

- Record new durable artifact in docs once HTTP uses it.

Follow-on:

- Stage 3 switches read path to projection-first.

Completion criteria:

- Execution produces durable progress projections without changing visible behavior.

Runner completion update:

- Mark Stage 2 complete, set Next stage to Stage 3, and record write cadence/throttling rules.

### Stage 3 - Use Projection for HTTP Job and Group Progress

Status: Pending

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if the stop criteria below are hit, verification fails,
  implementation deviates materially from this stage, or a new decision is required.

Goal: Make HTTP job and group status read Application progress projections first, with replay fallback/repair.

Affected files:

- `src/AegisSync.Service/Http/MasterHttpEndpoints.cs`
- Application progress query service files
- service HTTP contract tests
- group status tests if present

Concrete steps:

1. Add an Application query service that returns current progress from projection or rebuilt fallback.
2. Update `GET /jobs/{runId}` to use that service.
3. Update group status child progress aggregation to use child projections.
4. Keep DTO shape stable unless a deliberate field is added.
5. Add tests for missing/corrupt projection fallback.

Behavior that must stay unchanged:

- Existing UI-facing DTOs and labels remain stable unless explicitly changed.
- Missing projection never breaks job status; it falls back to replay.

Tests:

- Service HTTP contract tests for job status with projection present/missing/corrupt.
- Application tests for query service fallback.

Verification:

- `dotnet test tests/AegisSync.Service.Tests/AegisSync.Service.Tests.csproj -nodeReuse:false`
- `dotnet test AegisSync.slnx -nodeReuse:false`

Risks:

- HTTP tests may rely on exact timing/progress values. Prefer deterministic sample fixtures.

Rollback:

- Revert HTTP wiring to replay-only while keeping projection generation.

Stop criteria:

- Stop if projection-first behavior changes user-visible progress unexpectedly.

Docs impact:

- Update system architecture and progress docs after this stage.

Follow-on:

- Stage 4 performance and repair hardening.

Completion criteria:

- HTTP uses Application projection-first progress with replay fallback.

Runner completion update:

- Mark Stage 3 complete, set Next stage to Stage 4, and summarize fallback behavior.

### Stage 4 - Performance and Repair Hardening

Status: Pending

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if the stop criteria below are hit, verification fails,
  implementation deviates materially from this stage, or a new decision is required.

Goal: Prove projection avoids full replay on normal polling and repairs safely when needed.

Affected files:

- Application progress projection service/store
- service HTTP tests
- performance-oriented tests if appropriate

Concrete steps:

1. Add tests or instrumentation proving normal projection reads do not walk the full event log.
2. Add tests for large event-log fallback repair.
3. Add tests for group status with multiple child projections.
4. Confirm projection remains compact.

Behavior that must stay unchanged:

- Fallback repair remains conservative and auditable.

Tests:

- Application and service tests with large synthetic event logs.
- Existing full test suite.

Verification:

- `dotnet test AegisSync.slnx -nodeReuse:false`

Risks:

- Performance tests can be flaky if based on wall-clock timing. Prefer counting fake store calls or deterministic fixtures.

Rollback:

- Keep correctness tests and remove brittle performance tests if necessary.

Stop criteria:

- Stop if projection cannot be proven to reduce normal polling work.

Docs impact:

- Update performance/ETA design notes with projection behavior.

Follow-on:

- Stage 5 code review.

Completion criteria:

- Normal polling uses compact projection data and fallback repair is tested.

Runner completion update:

- Mark Stage 4 complete, set Next stage to Stage 5, and summarize performance proof.

### Stage 5 - Code Review Follow-up

Status: Pending

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if high-severity review findings remain unresolved,
  verification fails, or a review finding needs owner/product input.

Goal: Run `.agents/skills/code-review/SKILL.md` on progress projection changes.

Affected files:

- All files changed in Stages 1-4

Concrete steps:

1. Review for drift between projection and event log.
2. Review persistence safety, versioning, repair behavior, and HTTP boundary ownership.
3. Fix accepted findings or create follow-up plans.

Behavior that must stay unchanged:

- No new behavior unless fixing a reviewed bug.

Tests:

- Re-run relevant tests after fixes.

Verification:

- Review findings are resolved or deferred with clear rationale.

Risks:

- Review may identify a need to adjust artifact versioning.

Rollback:

- Revert only projection changes if necessary; keep unrelated user work intact.

Stop criteria:

- Stop if high-severity findings remain unresolved.

Docs impact:

- Record review outcome in this plan.

Follow-on:

- Stage 6 documentation refresh.

Completion criteria:

- Code review is complete and accepted findings have disposition.

Runner completion update:

- Mark Stage 5 complete, set Next stage to Stage 6, and summarize findings disposition.

### Stage 6 - Documentation Refresh

Status: Pending

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Complete/archive the plan if documentation is aligned.
  Stop only if implementation and docs disagree or moving/archiving the plan needs user approval.

Goal: Update documentation and context after progress projection ships.

Affected files:

- `docs/AegisSync-SystemArchitecture.md`
- `docs/AegisSync-Performance-Evaluation-Design.md`
- `docs/AegisSync-ImplementationPlan.md`
- `.agents/context/architecture.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`

Concrete steps:

1. Use `.agents/skills/documentation-refresh/SKILL.md`.
2. Document projection as the normal live-progress read path.
3. Document event replay as fallback/repair, not the normal polling path.
4. Update **Final User Test Instructions** if the implemented artifact name, UI path, service
   setup, fallback behavior, or cleanup steps differ from the plan.
5. Archive or close this active plan when complete.

Behavior that must stay unchanged:

- Documentation-only stage.

Tests:

- No build required unless source files changed in this stage.

Verification:

- Cross-reference filenames and terminology.

Risks:

- Docs may imply projection replaces event logs as truth. Avoid that.

Rollback:

- Revert inaccurate documentation edits.

Stop criteria:

- Stop if implementation and docs disagree.

Docs impact:

- This is the docs stage.

Follow-on:

- Consider architecture review before Phase 9.3 concurrency uses projection.

Completion criteria:

- Docs correctly describe projection, fallback, and ownership.
- Final user test instructions are accurate and are surfaced in the runner's completion report.

Runner completion update:

- Mark Stage 6 complete and move/archive the plan according to repository convention.

## Overall Verification Strategy

- Test projection contract separately from HTTP DTOs.
- Test execution updates separately from HTTP reads.
- Test projection-first HTTP behavior with replay fallback.
- Avoid wall-clock performance assertions where deterministic store-call assertions are possible.
- Run full solution tests before closing implementation.
- Before closing the plan, provide the user with the final manual test procedure for the completed
  projection path and state that the post-completion user test is mandatory.

## Follow-on Reviews and Documentation

- Run `.agents/skills/code-review/SKILL.md` after projection-first HTTP wiring.
- Run `.agents/skills/documentation-refresh/SKILL.md` after accepted implementation.
- Run `.agents/skills/architecture-review/SKILL.md` if projection becomes a dependency for bounded concurrency.

## Documentation Impact

Expected documentation updates:

- Live progress architecture.
- ETA/rate calculation data source.
- Durable job artifacts.
- Phase 9.3 concurrency prerequisites.

## Defaulted Decisions

These defaults are approved for runner use and are not blocking unless implementation evidence shows
that they are unsafe or incompatible with the codebase.

1. Projection writes should use meaningful state deltas plus a minimum write interval to avoid disk churn.
2. `progress.json` should include compact samples/inputs so Application can recalculate and repair cautiously.
3. Group projection should not be persisted separately at first; aggregate child projections on demand.

## Completion Log

- 2026-05-31: Plan created from architectural review action item. No implementation started.
- 2026-06-01: Updated runner gates for explicit end-of-stage user-action classification. Stages
  now auto-continue when verification passes and no concrete blocking action remains; suggested
  answers are recorded as non-blocking defaults.
- 2026-06-01: Added mandatory post-completion user test instructions. The runner must surface
  these instructions when the plan is fully implemented; the test is mandatory for user acceptance
  but is not a runner-blocking gate after implementation is complete.
