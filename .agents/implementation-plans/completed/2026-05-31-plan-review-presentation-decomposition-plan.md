# Implementation Plan: Plan Review Presentation Decomposition

Status: Complete
Created: 2026-05-31
Last updated: 2026-06-01
Owner/context: AegisSync WPF plan-review change-safety refactor
Plan file: `.agents/implementation-plans/completed/2026-05-31-plan-review-presentation-decomposition-plan.md`

## Related Docs

- `README.md`
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- `docs/AegisSync-Design.md`
- `docs/AegisSync-Requirements.md`
- `docs/AegisSync-UIBehaviour.md`
- `docs/AegisSync-ImplementationPlan.md`
- `.agents/context/architecture.md`
- `.agents/context/decisions.md`
- `.agents/context/progress.md`
- `.agents/standards/architecture-principles.md`
- `.agents/standards/coding-standards.md`
- `.agents/standards/ui-mechanics.md`
- `.agents/skills/refactor-planning/SKILL.md`
- `.agents/skills/plan-runner/SKILL.md`
- `.agents/skills/code-review/SKILL.md`
- `.agents/skills/documentation-refresh/SKILL.md`

## Goal

Reduce change risk in the WPF plan-review view model by decomposing `PlanReviewStepViewModel` into focused Presentation-owned helpers/models while preserving current behavior and keeping backend policy in Application/master code.

## Non-goals

- Do not redesign the plan-review UI layout.
- Do not move plan-review policy into Presentation.
- Do not change approval, ignore, safety warning, or suspicious-batch semantics.
- Do not add backend endpoints.
- Do not change report/run execution behavior.

## Assumptions

- Existing tests in `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs` cover important plan-review behavior but may need targeted characterization before extraction.
- Presentation-only helpers can live under a focused folder such as `src/AegisSync.Presentation/ViewModels/PlanReview/`.
- Application services remain responsible for plan generation, action reasons, safety classification, suspicious-batch policy, and execution policy.
- WPF code-behind remains limited to UI mechanics.

## Current Problem

`src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs` contains a large `PlanReviewStepViewModel`.

The class currently owns:

- loading and applying review data;
- action filtering and filter option state;
- review tree construction;
- collapse/expand state;
- selection restoration;
- display formatting;
- safety-warning projection;
- command state.

This is not a layer violation, but the class is becoming a subsystem. Upcoming richer plan-review behavior will be safer if filtering, tree building, selection restoration, and formatting are isolated and tested separately.

## Refactor Verdict

Refactor is justified, but it should stay within Presentation and be behavior-preserving.

The smallest safe change is decomposition, not redesign. Application/master policy should remain untouched unless tests reveal an existing bug.

## Desired End State

`PlanReviewStepViewModel` becomes an orchestrator for state and commands.

Focused Presentation-owned components handle:

- filter state and filter matching;
- reason/category option projection;
- review tree construction;
- collapse/expand and selection restoration support;
- display formatting for rows/details;
- safety warning text projection from Application-provided facts.

Potential structure:

- `src/AegisSync.Presentation/ViewModels/PlanReview/PlanReviewFilterState.cs`
- `src/AegisSync.Presentation/ViewModels/PlanReview/PlanReviewTreeBuilder.cs`
- `src/AegisSync.Presentation/ViewModels/PlanReview/PlanReviewSelectionState.cs`
- `src/AegisSync.Presentation/ViewModels/PlanReview/PlanReviewDisplayFormatter.cs`
- `src/AegisSync.Presentation/ViewModels/PlanReview/PlanReviewSafetyWarningProjector.cs`

Names may change if existing local conventions suggest better ones.

## Final User Test Instructions

After this plan is fully implemented, the runner must surface these instructions under
**How To Test The Completed Plan**.

Prerequisites/setup:

- Build the solution and run the normal automated verification listed in this plan.
- Start the master and endpoint service hosts with a temporary development configuration, then
  start `AegisSync.Presentation.Wpf` against the master HTTP URL.
- Use or create a named job with multiple enabled folder pairs if possible, and test data that
  produces a mixed plan: `CopyNew`, `CopyOverwrite`, right-only/report-only rows, ignored rows,
  nested folders, and at least one suspicious-batch or safety-warning scenario when practical.

User actions:

1. Open the WPF Jobs page, select the test named job, and start `Run`.
2. Continue through scan/preflight/plan preparation until the combined plan-review screen opens.
3. In both `Grouped by Folder` and `Folder tree` modes, confirm the same rows, hierarchy, counts,
   ordering, and summaries as before the refactor.
4. Use path/action/reason/approval filters and search. Confirm visible rows, filter options,
   counts, and selected-row details remain correct.
5. Expand/collapse folders, change filters, select rows, and switch review modes. Confirm selection
   and collapse behavior are preserved where the current UI preserves them.
6. Toggle selected actions between `Process` and `Ignore`, then confirm row text, details, summary
   counts, warnings, and command enablement update correctly.
7. Detach the review window and repeat a smaller filter/selection/action-toggle pass. Confirm the
   detached and embedded review surfaces stay coherent.
8. Submit the run from the final `Run` command and confirm the job appears on the Jobs page with
   the expected submitted actions.

Expected successful result:

- The plan-review experience behaves the same as before the decomposition.
- No backend policy decisions move into Presentation; safety warnings and action decisions still
  reflect Application/master-provided facts.
- No binding names, command enablement, row text, warning text, or approval persistence regressions
  are visible to the user.

Artifacts/UI state to inspect:

- WPF combined plan-review screen, detached review window, final run summary, and Jobs page.
- The generated plan artifacts if action approval persistence looks suspicious.
- Presentation tests for the extracted helper classes and existing wizard view-model tests.

Cleanup/reset:

- Cancel or finish the test run, then use WPF `Runtime details > Clear setup` for temporary
  scratch/jobs/endpoint-job artifacts, or delete only the temporary development folders created for
  this test.

Post-completion user test: Mandatory. This is not a runner-blocking gate because the runner has no
remaining implementation work after plan completion, but the final runner report must make clear
that the user is expected to perform this acceptance test.

## Correct Ownership / Boundary

- Application/master: plan policy, action classification, safety decisions, suspicious-batch guard, execution eligibility.
- Presentation: view models, filters, tree projection, selection/collapse state, text formatting, command state.
- WPF code-behind: WPF-only mechanics.

No Infrastructure or service implementation details should be introduced into Presentation.

## Behavior-Preserving Boundary

All initial stages must preserve current UI behavior:

- same rows shown for the same filter state;
- same tree hierarchy and ordering;
- same selection restoration behavior;
- same action/reason display text;
- same safety warnings;
- same command enablement.

## Affected Areas

- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- new files under `src/AegisSync.Presentation/ViewModels/PlanReview/`
- `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
- new Presentation test files if useful

## Risks

- UI tests may be too broad or too thin, making behavior preservation hard to prove.
- Extracted helpers can accidentally duplicate Application policy if they infer safety semantics rather than projecting existing facts.
- Selection/collapse behavior can subtly change if tree node identity changes.
- Moving nested types can break XAML binding if public names or property notifications change.

## Execution Control

Use `.agents/skills/plan-runner/SKILL.md` when executing this plan.

Run only this active plan unless the user explicitly approves combining it with another active plan.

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

- Next stage: None - plan complete
- Last runner update: 2026-06-02 - Stage 6 documentation/context refresh completed; plan archived.
- Stage 1 status: Complete
- Stage 2 status: Complete
- Stage 3 status: Complete
- Stage 4 status: Complete
- Stage 5 status: Complete
- Stage 6 status: Complete
- Notes: This is a Presentation-only refactor plan. Any discovered backend policy issue should become a separate plan or explicit user-approved scope change.

## End-of-Stage Gates

- Stage 1 is non-blocking if characterization confirms current behavior and verification passes.
  Stop only if expected behavior is missing or ambiguous and needs a product decision.
- Stage 3 is non-blocking if tree/selection behavior remains covered and unchanged. Stop only if
  visual or binding behavior changes in a way tests cannot characterize.
- Stage 5 is non-blocking if code-review findings are resolved or clearly deferred without owner
  decision. Stop if high-severity findings remain or require product/architecture input.

## Implementation Stages

### Stage 1 - Characterize Existing Plan Review Behavior

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if existing behavior is ambiguous, verification
  fails, or a product decision is needed before extraction.

Goal: Ensure current filter, tree, selection, formatting, and warning behavior is covered before extraction.

Affected files:

- `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs`
- new Presentation test files if helpful

Concrete steps:

1. Read existing PlanReviewStepViewModel tests.
2. Add focused characterization tests for filter results, reason options, tree grouping/order, collapse/selection restoration, display text, and safety warning projection where coverage is missing.
3. Avoid production code changes except test-only helper extraction if needed.

Behavior that must stay unchanged:

- All current plan-review behavior.

Tests:

- `dotnet test tests/AegisSync.Presentation.Tests/AegisSync.Presentation.Tests.csproj -nodeReuse:false`

Verification:

- New tests pass against existing behavior before production extraction.

Risks:

- Tests may become brittle if they assert incidental ordering. Assert user-visible ordering only.

Rollback:

- Remove or adjust characterization tests if they encode accidental behavior the user does not want preserved.

Stop criteria:

- Stop if existing behavior is ambiguous and needs product decision.

Docs impact:

- None expected.

Follow-on:

- Stage 2 extracts filtering.

Completion criteria:

- Behavior that will be refactored is covered by focused tests.

Runner completion update:

- Mark Stage 1 complete, set Next stage to Stage 2, and summarize coverage added.

### Stage 2 - Extract Filter State and Matching

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if the helper introduces policy ownership drift,
  verification fails, or a new product/architecture decision is required.

Goal: Move plan-review filtering and filter option projection into focused Presentation helper(s).

Affected files:

- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- new `src/AegisSync.Presentation/ViewModels/PlanReview/*` files
- Presentation tests

Concrete steps:

1. Extract filter state/matching logic from `PlanReviewStepViewModel`.
2. Extract reason/category option projection if it naturally belongs with filtering.
3. Keep property names and notifications stable for XAML.
4. Keep `PlanReviewStepViewModel` as the owner of commands and observable collections.
5. Add/adjust tests around filter behavior.

Behavior that must stay unchanged:

- Same filter options and same visible rows for each filter combination.
- Same default filter state.

Tests:

- Presentation plan-review tests.

Verification:

- `dotnet test tests/AegisSync.Presentation.Tests/AegisSync.Presentation.Tests.csproj -nodeReuse:false`

Risks:

- Moving filter state can break notification order or selected row refresh.

Rollback:

- Inline the helper if binding/notification behavior becomes more complex rather than simpler.

Stop criteria:

- Stop if helper starts depending on Application services directly.

Docs impact:

- None expected.

Follow-on:

- Stage 3 extracts tree building and selection support.

Completion criteria:

- Filtering logic is isolated and tested, with no user-visible behavior change.

Runner completion update:

- Mark Stage 2 complete, set Next stage to Stage 3, and summarize extracted helper(s).

### Stage 3 - Extract Tree Building and Selection Restoration

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if tree/selection behavior changes in a way tests
  cannot characterize, verification fails, or a user-visible behavior decision is required.

Goal: Move review-tree construction, collapse state support, and selection restoration into focused Presentation helper(s).

Affected files:

- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- new PlanReview helper files
- Presentation tests

Concrete steps:

1. Extract tree-building logic from the large block currently inside `PlanReviewStepViewModel`.
2. Preserve tree node identity rules needed for collapse and selection restoration.
3. Keep observable collection updates owned by the view model unless a helper can update them cleanly without hiding WPF state.
4. Add tests for grouping/order, collapse persistence, and selection restoration.

Behavior that must stay unchanged:

- Same tree hierarchy and row ordering.
- Same selected action after refresh/filter changes where currently restored.
- Same collapse/expand behavior.

Tests:

- Presentation plan-review tests focused on tree and selection behavior.

Verification:

- `dotnet test tests/AegisSync.Presentation.Tests/AegisSync.Presentation.Tests.csproj -nodeReuse:false`

Risks:

- Tree extraction can accidentally change WPF binding object identity.

Rollback:

- Keep tree node view models in the original file if moving types would disrupt binding; extract only pure builder logic.

Stop criteria:

- Stop if XAML binding or selection behavior changes in a way tests cannot characterize.

Docs impact:

- None expected.

Follow-on:

- Stage 4 extracts display formatting and warning projection.

Completion criteria:

- Tree construction and selection restoration are isolated enough to support future features safely.

Runner completion update:

- Mark Stage 3 complete, set Next stage to Stage 4, and summarize remaining responsibilities in `PlanReviewStepViewModel`.

### Stage 4 - Extract Display Formatting and Safety Warning Projection

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if Presentation would need to infer backend safety
  policy, verification fails, or a new owner decision is required.

Goal: Move display-only formatting and safety warning projection into focused Presentation helpers while keeping policy in Application/master.

Affected files:

- `src/AegisSync.Presentation/ViewModels/WizardStepViewModels.cs`
- new PlanReview helper files
- Presentation tests

Concrete steps:

1. Extract formatting helpers for action/reason/status/details display where they are Presentation-only.
2. Extract safety warning text projection only from already-computed Application/master facts.
3. Do not recreate suspicious-batch or safety policy in Presentation.
4. Consider moving nested row/detail types into separate files only if it reduces file size without binding churn.
5. Add tests for user-visible text projection.

Behavior that must stay unchanged:

- Same display strings and warnings.
- Same command behavior.

Tests:

- Presentation tests for formatting and warning projection.

Verification:

- `dotnet test tests/AegisSync.Presentation.Tests/AegisSync.Presentation.Tests.csproj -nodeReuse:false`
- `dotnet test AegisSync.slnx -nodeReuse:false` before closing implementation.

Risks:

- Formatting helpers can become a second policy layer if not kept display-only.

Rollback:

- Keep ambiguous warning projection in the view model until Application exposes clearer facts.

Stop criteria:

- Stop if Presentation would need to infer backend safety policy.

Docs impact:

- None expected unless the resulting structure should be noted in architecture context.

Follow-on:

- Stage 5 code review.

Completion criteria:

- `PlanReviewStepViewModel` is materially smaller and focused on orchestration/state/commands.

Runner completion update:

- Mark Stage 4 complete, set Next stage to Stage 5, and summarize final decomposition.

### Stage 5 - Code Review Follow-up

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Stop only if high-severity review findings remain unresolved,
  verification fails, or a review finding needs owner/product input.

Goal: Run `.agents/skills/code-review/SKILL.md` on the Presentation decomposition.

Affected files:

- All files changed in Stages 1-4

Concrete steps:

1. Review for behavior drift, MVVM boundary issues, duplicated policy, and missing tests.
2. Fix accepted findings or create follow-up plans.

Behavior that must stay unchanged:

- No new behavior unless fixing a reviewed bug.

Tests:

- Re-run Presentation tests and full solution if production files changed.

Verification:

- Findings have clear disposition.

Risks:

- Review may recommend a second decomposition pass.

Rollback:

- Revert only this refactor's changes if needed; do not revert unrelated user work.

Stop criteria:

- Stop if high-severity findings remain unresolved.

Docs impact:

- Record review outcome in this plan.

Follow-on:

- Stage 6 documentation/context refresh if needed.

Completion criteria:

- Code review is complete and accepted findings are handled or deferred.

Runner completion update:

- Mark Stage 5 complete, set Next stage to Stage 6, and summarize findings disposition.

### Stage 6 - Documentation and Context Refresh

Status: Complete

User input required before work starts: No

Review stop after stage: Conditional

Runner may continue automatically after this stage: Yes, if verification passes and no blocking user action is listed by the runner.

End-of-stage user action:

- No blocking user action by default. Complete/archive the plan if documentation is aligned or
  explicitly unnecessary. Stop only if docs and implementation disagree.

Goal: Update documentation/context if the Presentation decomposition creates a useful new local convention.

Affected files:

- `.agents/context/architecture.md`
- `.agents/context/progress.md`
- `.agents/context/HANDOFF.md`
- `docs/PROJECT-GUIDE.md` only if a durable convention should be documented

Concrete steps:

1. Use `.agents/skills/documentation-refresh/SKILL.md` if source structure changed materially.
2. Document the plan-review helper structure as a Presentation/MVVM convention only if useful.
3. Update **Final User Test Instructions** if the implemented structure changes the WPF test path,
   expected behavior, or cleanup steps.
4. Archive or close this active plan when complete.

Behavior that must stay unchanged:

- Documentation-only stage.

Tests:

- No build required unless source/project files changed in this stage.

Verification:

- Cross-reference filenames and terminology.

Risks:

- Over-documenting small helper names can make docs stale quickly.

Rollback:

- Revert docs that describe implementation details too narrowly.

Stop criteria:

- Stop if no documentation update is needed; record that in the completion log.

Docs impact:

- Conditional.

Follow-on:

- None expected.

Completion criteria:

- Documentation is either updated or explicitly deemed unnecessary.
- Final user test instructions are accurate and are surfaced in the runner's completion report.

Runner completion update:

- Mark Stage 6 complete and move/archive the plan according to repository convention.

## Overall Verification Strategy

- Add characterization tests before extraction.
- Keep changes within Presentation.
- Run Presentation tests after each stage.
- Run full solution tests before closing if production source changed.
- Use manual WPF verification only if binding or layout behavior appears affected.
- Before closing the plan, provide the user with the final manual test procedure for the completed
  plan-review behavior and state that the post-completion user test is mandatory.

## Follow-on Reviews and Documentation

- Run `.agents/skills/code-review/SKILL.md` after decomposition.
- Run `.agents/skills/documentation-refresh/SKILL.md` only if the new structure becomes a convention worth preserving.
- Architecture review is not expected unless Application/Presentation ownership changes.

## Documentation Impact

Expected documentation updates are light. The most likely updates are `.agents/context/progress.md` and `.agents/context/architecture.md` to note that plan-review projection helpers live in Presentation and do not own policy.

## Defaulted Decisions

These defaults are approved for runner use and are not blocking unless implementation evidence shows
that they are unsafe or incompatible with the codebase.

1. Helper files should live under `ViewModels/PlanReview/` unless existing project organization points to a better Presentation folder.
2. Nested row/detail view model types should move only if doing so reduces risk and does not disturb XAML bindings.
3. Safety warning projection may be extracted only for display text projection from existing facts; no policy inference belongs in Presentation.

## Completion Log

- 2026-05-31: Plan created from architectural review action item. No implementation started.
- 2026-06-01: Updated runner gates for explicit end-of-stage user-action classification. Stages
  now auto-continue when verification passes and no concrete blocking action remains; suggested
  answers are recorded as non-blocking defaults.
- 2026-06-01: Added mandatory post-completion user test instructions. The runner must surface
  these instructions when the plan is fully implemented; the test is mandatory for user acceptance
  but is not a runner-blocking gate after implementation is complete.
- 2026-06-02: Stage 1 complete. Added characterization tests in
  `tests/AegisSync.Presentation.Tests/WizardStepViewModelsTests.cs` for distinct reason-filter
  option projection, selected visible file-row restoration after a filter rebuild, and collapsed
  folder persistence after approval-triggered refresh. Verification:
  `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  passed with 157 tests. End-of-stage user action: No blocking user action. Continuing
  automatically to Stage 2.
- 2026-06-02: Stage 2 complete. Extracted Presentation-owned filter helpers under
  `src/AegisSync.Presentation/ViewModels/PlanReview/`: `PlanReviewFilterCriteria`,
  `PlanReviewFilterMatcher`, and `PlanReviewFilterOptions`. `PlanReviewStepViewModel` still owns
  observable filter properties, commands, and collections for XAML stability, while matching and
  reason/filter option projection moved out of the large view model. Verification:
  `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  passed with 157 tests. End-of-stage user action: No blocking user action. Continuing
  automatically to Stage 3.
- 2026-06-02: Stage 3 complete. Extracted Presentation-owned tree and selection helpers under
  `src/AegisSync.Presentation/ViewModels/PlanReview/`: `PlanReviewTreeBuilder`,
  `PlanReviewTreeKey`, `PlanReviewTreeFolderNode`, and `PlanReviewRowSelectionKey`. The view model
  still owns observable row collections and WPF-facing row view model creation, preserving binding
  behavior while moving pure tree construction and selection-key matching out of the large class.
  Verification:
  `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  passed with 157 tests. End-of-stage user action: No blocking user action. Continuing
  automatically to Stage 4.
- 2026-06-02: Stage 4 complete. Extracted Presentation-owned display and safety-warning projection
  helpers under `src/AegisSync.Presentation/ViewModels/PlanReview/`:
  `PlanReviewDisplayFormatter` and `PlanReviewSafetyWarningProjector`. The safety projector only
  formats findings from the existing `IPlanSafetyGuard`; it does not introduce new backend policy.
  `PlanReviewStepViewModel` remains the state/command orchestrator. Verification:
  `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  passed with 157 tests, and `dotnet test AegisSync.slnx -nodeReuse:false -p:UseSharedCompilation=false`
  passed with expected skips for WPF smoke tests and the large representative deep-verification
  performance test. End-of-stage user action: No blocking user action. Continuing automatically to
  Stage 5.
- 2026-06-02: Stage 5 complete. Ran a focused code-review pass over the Presentation
  decomposition. No behavior drift, MVVM boundary issue, duplicated backend policy, or high-severity
  finding was found. Accepted follow-up: narrowed the extracted `PlanReview/*` helper types from
  public to internal so they remain Presentation implementation details rather than an accidental
  public API. Verification:
  `dotnet test tests\AegisSync.Presentation.Tests\AegisSync.Presentation.Tests.csproj -nodeReuse:false -p:UseSharedCompilation=false`
  passed with 157 tests. End-of-stage user action: No blocking user action. Continuing
  automatically to Stage 6.
- 2026-06-02: Stage 6 complete. Updated `docs/PROJECT-GUIDE.md`, `.agents/context/architecture.md`,
  `.agents/context/progress.md`, and `.agents/context/HANDOFF.md` to record the durable convention:
  plan-review projection helpers live under `src/AegisSync.Presentation/ViewModels/PlanReview/`
  as internal Presentation helpers, while Application/master remain responsible for sync and
  safety policy. Confirmed final user test instructions remain accurate. No build required for
  documentation-only changes after source verification; final source verification already included
  focused Presentation tests and a full solution test. End-of-stage user action: Mandatory
  post-completion user test, not runner-blocking. Plan complete and ready to archive.
