# Skill: Implementation Plan Runner

Use this skill to execute a persistent implementation plan stage by stage.

This skill runs an existing plan from `.ai/implementation-plans/active/`. It should not invent a plan from scratch.
User is supposed to have created a plan, either with `refactor-planning` or manually, before asking to run it.
The skill requires the user to supply the name of the plan to run or to confirm which active plan to run if multiple exist.

The runner must preserve control points: it should automate implementation work, but it must stop for open questions,
failed verification, review gates, safety-sensitive decisions, stale plans, or user input requirements.

## Purpose

The purpose of this skill is to continue or execute a staged implementation plan without relying on chat memory.

It should:

* select the correct active implementation plan;
* verify that the plan is still current;
* execute the plan one stage at a time;
* update the plan after each completed stage;
* run or recommend the stage’s verification;
* pause at required decision, review, or verification gates;
* trigger follow-on skills such as `code-review`, `documentation-refresh`, or `architecture-review` when the plan calls for them.

## When to Use

Use this skill when:

* the user asks to implement an existing implementation plan;
* the user asks to continue an active plan;
* the user asks to run the next stage of a plan;
* a staged refactor or feature plan exists under `.ai/implementation-plans/active/`;
* prior work needs to continue from a durable plan rather than chat memory.

Do not use this skill when:

* no implementation plan exists;
* the requested work is a simple one-step edit;
* the plan is stale or contradicted by current code;
* the user is asking for planning rather than execution;
* the active directory contains multiple plausible plans and the user has not identified which one to run.

If no suitable plan exists, recommend using `refactor-planning` or creating a new implementation plan first.

## Read First

Read the relevant subset of:

* `AGENTS.md`
* `README.md`
* the selected implementation plan under `.ai/implementation-plans/active/`
* `.ai/context/architecture.md`
* `.ai/context/decisions.md`
* `.ai/context/progress.md`
* `.ai/standards/architecture-principles.md`
* `.ai/standards/coding-standards.md`
* `.ai/standards/service-and-job-design.md` when service, job, endpoint, or background-processing code is involved
* `.ai/standards/persistence-and-artifacts.md` when persistence, file artifacts, manifests, logs, or durable outputs are involved
* `.ai/standards/ui-mechanics.md` when Presentation, WPF, commands, state, or ViewModels are involved
* relevant docs listed by the plan
* relevant source and test files
* current git status and diff when available

Do not read every file mechanically. Read what is needed to validate and execute the current stage.

## Plan Selection

If the user names a specific implementation plan, use that plan.

If the user asks generally to continue or run implementation plans:

1. Inspect `.ai/implementation-plans/active/`.
2. List active plans found.
3. If exactly one active plan exists, select it.
4. If multiple active plans exist, ask the user which one to run.
5. If no active plans exist, report that no active plan is available and recommend creating one with `refactor-planning`.

Do not execute multiple active plans in one run unless the user explicitly asks and the plans are clearly independent.

## Pre-Run Validation

Before implementing any stage, verify that the selected plan is still usable.

Check:

* plan status is `Active`;
* plan has a clear goal;
* stages are defined;
* open questions are identified;
* the next uncompleted stage is clear;
* assumptions still match current code, tests, docs, and git status;
* affected files/classes still exist or have obvious current equivalents;
* prior stages marked complete appear to be reflected in the code;
* the working tree state is understood.

If the plan is stale, ambiguous, contradicted by current code, or missing important decisions,
stop and ask the user before implementing.

## Open Questions and User Input

Open questions are decision gates.

Before implementing a stage, check whether any open question affects that stage or a later irreversible decision.

If yes:

* stop;
* clearly list the relevant questions;
* explain why each answer matters;
* ask the user for input;
* do not silently choose defaults unless the answer is already present in the current session or an authoritative
  project document.

If implementation discovers a new decision point, add it to the plan and ask the user before proceeding if it affects
behavior, safety, architecture, durable formats, or public contracts.

## Stage Execution Rules

Execute only one stage at a time unless the plan explicitly marks several stages as safe to run together and none contains
a stop condition.

For each stage:

1. Restate the stage goal.
2. Identify affected files/classes.
3. Check whether user input is required.
4. Implement only the stage’s planned changes.
5. Preserve the behavior-preserving boundary.
6. Avoid broad rewrites or unrelated cleanup.
7. Run or recommend the stage’s verification.
8. Update the implementation plan with results.
9. Stop and report before proceeding to the next stage unless the plan explicitly allows continuing automatically.

Do not skip stages unless the user approves or the plan is updated to explain why the stage is unnecessary.

Do not merge unrelated stages merely because they touch nearby files.

## Stop Conditions

Stop before proceeding when:

* an open question affects the current or next stage;
* tests fail;
* build fails;
* verification cannot be run and the stage is risky;
* implementation differs materially from the plan;
* a new design or safety decision is discovered;
* public behavior may change;
* durable formats, artifacts, reports, or persistence behavior may change;
* runtime topology or dependency direction may change;
* the stage reaches a review stop point;
* the plan requires user testing or manual verification;
* the working tree contains unexpected unrelated changes.

When stopping, explain:

* what was completed;
* what was not completed;
* why execution stopped;
* which stage should run next after approval.

When stopping, *clearly* inform the user of any actions they need to take before execution can continue,
such as answering open questions, running tests, or reviewing code.

## Plan Updates

After each stage, update the implementation plan.

Record:

* stage status;
* files changed;
* implementation summary;
* tests added or updated;
* verification commands run;
* verification results;
* deviations from the plan;
* new risks or assumptions;
* new open questions;
* next recommended stage;
* date of update.

Do not mark a stage complete unless its completion criteria are satisfied or the user explicitly accepts the remaining work.

## Plan Completion and Archiving

When all implementation stages, required verification, required follow-on reviews, and required documentation-refresh steps
are complete, mark the plan status as `Completed` and move it from:

`.ai/implementation-plans/active/`

to:

`.ai/implementation-plans/completed/`

The completed plan should retain its filename unless renaming is needed for clarity.

Before moving the plan to `completed/`, verify that:

* all required implementation stages are complete;
* required tests or verification have passed, or remaining skipped verification is explicitly recorded and accepted;
* required `code-review`, `documentation-refresh`, or `architecture-review` follow-on steps have been completed or
  explicitly waived by the user;
* open questions are resolved, moved to a future plan, or explicitly marked as no longer blocking;
* the completion log has been updated;
* the plan status is changed to `Completed`;
* the last updated date is current.

If the plan is no longer valid, replaced, abandoned, or contradicted by current code or project direction,
ask the user whether to mark it `Superseded` or `Abandoned`.

When the user confirms, move it from:

`.ai/implementation-plans/active/`

to one of:

`.ai/implementation-plans/superseded/`

or:

`.ai/implementation-plans/completed/`

depending on the final status.

Do not leave a completed, superseded, or abandoned plan in `active/`.

When writing, modifying or moving implementation plans, make sure they surface in Visual Studio in the proper context
and are easily accessible to the user during implementation.

If completion is ambiguous, stop and ask the user before moving the plan.

## Follow-On Skills

Run or recommend follow-on skills when the plan calls for them.

Use `code-review` when:

* implementation is non-trivial;
* code changes are safety-sensitive;
* changes cross layers;
* contracts or result models changed;
* persistence, artifacts, services, endpoints, verification, or UI behavior changed.

Use `documentation-refresh` when:

* durable architecture changed;
* project rules changed;
* public behavior changed;
* CLI or UI behavior changed;
* safety guarantees changed;
* runtime topology changed;
* project structure changed;
* important project state changed.

Use `architecture-review` when:

* layer ownership changed;
* dependency direction changed;
* runtime topology changed;
* service boundaries changed;
* major workflow ownership changed.

If a follow-on skill is required by the implementation plan, do not silently omit it.
Either run it if the user has authorized that scope, or stop and ask for approval.

## Verification

Use the verification commands listed by the implementation plan when practical.

Prefer the narrowest useful verification for the current stage.

For safety-sensitive, persistence/artifact, service/job, endpoint, verification, or UI behavior changes,
build success alone is not enough. Run or recommend behavioral tests or scenario checks.

Do not claim verification passed unless it was actually run.

If verification cannot be run, record why in the plan and report what remains unverified.

## Output Format

After each stage, report:

1. Plan selected.
2. Stage executed.
3. Files changed.
4. Summary of implementation.
5. Tests added or updated.
6. Verification run and results.
7. Plan updates made.
8. Plan lifecycle status: still active, moved to completed, moved to superseded, or waiting for user decision.
9. Deviations from the plan, if any.
10. New risks or open questions.
11. Whether a stop condition was reached.
12. User input or testing requested.
13. Recommended next stage.

If execution cannot begin, report:

1. Why the plan cannot be run yet.
2. What information or decision is needed.
3. Whether `refactor-planning`, `code-review`, `architecture-review`, or `documentation-refresh` should run first.
