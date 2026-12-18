# Implementation Plan: <Title>

Status: Active
Created: YYYY-MM-DD
Last updated: YYYY-MM-DD
Owner/context: Codex / Aven / Ruben
Plan file: `.agents/implementation-plans/active/YYYY-MM-DD-short-topic.md`

Related docs:
- `AGENTS.md`
- `docs/PROJECT-GUIDE.md`
- ...

Related skills:
- `architecture-review` when ownership, dependency direction, topology, or workflow boundaries may change
- `code-review`
- `documentation-refresh`
- `plan-runner`
- `refactor-planning`

## Goal

What this plan is trying to accomplish.

## Non-goals

What this plan must not change.

## Assumptions

Assumptions this plan relies on.

Before continuing from this plan in a later session, verify that these assumptions still match the current code,
tests, documentation, and git status.

## Current Problem

What is wrong, risky, unclear, duplicated, fragmented, overloaded, or hard to change.

## Refactor Verdict

Justified / Not justified / Needs more investigation first.

Explain why.

## Desired End State

What the structure should look like after the plan is complete.

## Final User Test Instructions

How the user can test the fully implemented result after the plan is complete.

Keep these instructions concrete and update them before closing or archiving the plan.
The runner links to this section at the plan’s final path and summarizes the applicable checks under
**How To Test The Completed Plan**.

Include:

- Prerequisites and setup
- Working directory when a command depends on it
- Exact user actions or CLI commands
- Expected successful result:
- Expected safety/failure result, if relevant:
- Artifacts, reports, logs, or UI state to inspect:
- Cleanup/reset steps:
- Required post-completion user tests and acceptance status, when applicable. Track these as release
  acceptance after implementation and its verification gates are complete.

If no meaningful manual test exists, state that directly and list the automated verification
commands that prove the completed result.

## Correct Ownership / Boundary

State the target owner, layer, component, service, contract, or boundary.

Examples:

- Domain rule
- Application policy
- Infrastructure implementation detail
- Presentation/UI behavior
- CLI translation concern
- service/job orchestration concern
- endpoint/transport concern
- persistence/artifact concern
- reporting/diagnostic concern

## Behavior-Preserving Boundary

Behavior that must remain unchanged.

Include relevant:

- public APIs or CLI behavior;
- UI behavior;
- persistence schema or data behavior;
- file formats, artifacts, manifests, logs, or reports;
- error handling and failure reporting;
- tests or scenarios that should pass before and after.

## Affected Areas

Files/classes/interfaces/tests/docs/registrations likely affected.

## Risks

Main risks and how to contain them.

Include:

- highest-risk step;
- likely regression points;
- data or artifact compatibility risks;
- dependency-injection or runtime topology risks;
- user-visible behavior risks;
- tests that should catch regressions;
- rollback strategy.

## Execution Control

Use [plan-runner](../skills/plan-runner/SKILL.md) to execute the stages. Before
implementation, collect any unresolved material decisions for all requested stages and ask for them
together. Carry forward decisions already made. During execution, ask only for a material choice
that unforeseen circumstances make necessary.

Continue after each stage when the required verification passes and the next stage's prerequisites
are satisfied. Resolve review checkpoints during the run. Hold dependent work for a concrete blocker,
such as required evidence the runner cannot obtain, an applicable approval, or an unresolved material
decision. Record the blocker and which stage depends on it.

Before the plan is completed or archived, the runner must update **Final User Test Instructions**
so the user knows exactly how to test the fully implemented result and whether that user test is
mandatory after completion.

## Runner State

Next stage: Stage 1 — <Name>
Last runner update: YYYY-MM-DD / None yet

Update this section after each completed stage. If the next stage is blocked, name the blocking gate
or open question.

## Review Stop Points

For each implementation stage record ownership before and after, authoritative state, affected consumers,
the SOLID and safety risks, regression tests and unchanged behavior. Run the
[automated gate](../standards/automated-review.md) before closing the stage. Record its proposal ID,
verification and independent disposition. The implementing agent resolves review findings and rechecks
the proposal without requesting owner code review. A blocked gate keeps dependent stages pending.

List review checkpoints for changes to public behavior, durable formats, safety guarantees,
dependency direction, runtime topology, or major workflow ownership. State the checks and expected
evidence. If a separate user action is required, specify the action and why the dependent stage
cannot proceed without it.

## Implementation Stages

Each stage should be suitable for one focused implementation run.

Use one stage if the work is small enough. Use multiple stages if that makes implementation, testing, review,
or rollback safer.

Each stage should keep an explicit status: `Pending`, `In progress`, `Completed`, or `Blocked`.

### Stage 1 — <Name>

Stage type: Implementation / Verification / Review / Documentation / Decision / Cleanup
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Yes/No
- Reason:

Runner may continue automatically after this stage:
- Yes, after verification passes and the next stage's prerequisites are satisfied.

Goal:

Affected files/classes:

Concrete implementation steps:

Behavior that must remain unchanged:

Tests to add/update:

Verification commands or manual checks:

Risks:

Rollback point:

Stop/review criteria:

Documentation impact:

Follow-on actions:

Final user test instructions impact:

Completion criteria:

Runner completion/update:
- Completed on:
- Files changed:
- Implementation summary:
- Tests added or updated:
- Verification run:
- Verification result:
- Architecture acceptance evidence and outstanding limitations:
- Final user test instructions updated:
- Deviations from plan:
- New risks or assumptions:
- New open questions:
- Next recommended stage:

### Stage 2 — <Name>

Stage type:
Status: Pending

User input required before this stage:
- No

Review stop after this stage:
- Yes/No
- Reason:

Runner may continue automatically after this stage:
- Yes, after verification passes and the next stage's prerequisites are satisfied.

Goal:

Affected files/classes:

Concrete implementation steps:

Behavior that must remain unchanged:

Tests to add/update:

Verification commands or manual checks:

Risks:

Rollback point:

Stop/review criteria:

Documentation impact:

Follow-on actions:

Final user test instructions impact:

Completion criteria:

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

Builds, tests, focused test filters, static analysis, analyzer/nullable/compiler warning checks, and manual scenarios.

Do not claim verification passed unless it was actually run.

Before closure, reconcile automated verification with the final user test instructions above. The
completion report gives the actual acceptance status, including any required checks still pending.

## Follow-on Reviews and Documentation

Include when warranted:

- `code-review` after non-trivial, safety-sensitive, cross-layer, contract-sensitive, persistence/artifact, service/job,
  endpoint, verification, or UI-behavior changes.
- `documentation-refresh` after durable architecture, rules, public behavior, CLI behavior, UI behavior, safety guarantees,
  runtime topology, project structure, or important project state changes.
- `architecture-review` after ownership, dependency direction, runtime topology, service boundary, or major workflow
  boundary changes.

If a follow-on review is omitted, state why.

## Documentation Impact

Docs/context/standards to update after implementation, if any.

## Open Questions

Decisions still needed.

## Completion Log

- YYYY-MM-DD: Created plan.
