# Skill: Plan Runner

Use this skill to execute a persistent implementation plan stage by stage.

This skill runs an existing plan from `.ai/implementation-plans/active/`. It should not invent a plan from scratch.
User is supposed to have created a plan with `refactor-planning` or manually before asking to run it.
The skill requires the user to supply the name of the plan to run or to confirm which active plan to run if multiple exist.

The runner must preserve control points: it should automate implementation work, but it must stop for open questions,
failed verification, safety-sensitive decisions, stale plans, explicit approval requirements, or user input requirements.
Generic review gates are not allowed to be vague pauses. At the end of every stage, the runner must explicitly classify
what the user is expected to do as either a blocking action or no blocking action.

## Purpose

The purpose of this skill is to continue or execute a staged implementation plan without relying on chat memory.

It should:

* select the correct active implementation plan;
* verify that the plan is still current;
* execute the plan one stage at a time;
* update the plan after each completed stage;
* run or recommend the stage’s verification;
* keep and surface final user test instructions for the fully implemented plan result;
* stop at required decision, explicit approval, manual testing, or verification gates;
* continue automatically to the next stage when no blocking action remains;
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
* the plan contains final user test instructions, or the current run will add them before the plan is completed;
* the working tree state is understood.

If the plan is stale, ambiguous, contradicted by current code, or missing important decisions, stop and ask the user before implementing.

## Open Questions and User Input

Open questions are decision gates.

Before implementing a stage, check whether any open question affects that stage or a later irreversible decision.

If yes:

* stop;
* clearly list the relevant questions in a dedicated **Decision Points** section;
* for each decision, state the recommended/default answer from the plan when one exists;
* list meaningful alternatives or say that no safe alternative is known;
* explain why each answer matters to safety, architecture, behavior, artifacts, verification, or user experience;
* ask the user for the exact input needed to continue;
* do not silently choose defaults unless the answer is already present in the current session or an authoritative project document.

If implementation discovers a new decision point, add it to the plan and ask the user before proceeding if it affects behavior,
safety, architecture, durable formats, or public contracts.

## Stage Execution Rules

Execute only one stage at a time unless the plan explicitly marks several stages as safe to run together and none contains a stop condition.

For each stage:

1. Restate the stage goal.
2. Identify affected files/classes.
3. Check whether user input is required.
4. Implement only the stage’s planned changes.
5. Preserve the behavior-preserving boundary.
6. Avoid broad rewrites or unrelated cleanup.
7. Run or recommend the stage’s verification.
8. Update the implementation plan with results.
9. Classify the end-of-stage user action as described in **End-of-Stage Action Classification**.
10. If this is the final implementation/documentation stage, prepare the completed-plan user test instructions.
11. Continue automatically to the next stage when no blocking action remains and the next stage is clear.

Do not skip stages unless the user approves or the plan is updated to explain why the stage is unnecessary.

Do not merge unrelated stages merely because they touch nearby files.

## End-of-Stage Action Classification

After each stage, the runner must surface the user's expected action clearly and obviously.

Use one of these labels in the user-facing report:

* **User action required** — execution is stopped until the user does something.
* **No blocking user action** — the runner will continue automatically to the next stage when a next stage exists.

Blocking user actions include:

* answering an open question or new decision point;
* approving a material deviation from the plan;
* approving a safety-sensitive behavior, public contract, durable artifact, or persistence change when that approval has not already been given;
* choosing what to do after failed or incomplete verification;
* performing manual/user testing required by the plan;
* granting access, credentials, sandbox permission, or process/file-lock intervention needed to proceed;
* resolving unexpected unrelated working-tree changes that affect the stage;
* authorizing a follow-on scope when the plan requires a skill such as `code-review`, `architecture-review`, or `documentation-refresh` and that scope was not already authorized.

Non-blocking actions include:

* reading the summary;
* optional review when verification passed and no user decision is needed;
* mandatory post-completion user testing after the plan is fully implemented, because the runner has
  no remaining implementation stage to unblock;
* awareness of residual risks that do not affect the next stage;
* review stop points whose only purpose is to make the completed work visible, provided there is no explicit approval requirement.

If there is a blocking action, state it as a short imperative sentence, for example:

```text
User action required: approve or change the marker schema before Stage 2 can continue.
```

When the blocking action is a decision or approval, do not summarize it only as "there are open questions."
Include a **Decision Points** section with one item per required decision. Each item must include:

* decision/question;
* recommended/default answer, if the plan gives one;
* alternatives, if any;
* why it matters;
* the exact answer needed from the user.

If there is no blocking action, state that clearly and continue instead of waiting for a generic OK, for example:

```text
No blocking user action. Continuing to Stage 3.
```

If a plan says `Runner may continue automatically after this stage: No`, the runner must translate that into a concrete
blocking action. If no concrete action exists, report the review note as non-blocking and continue.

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
* the stage reaches a review stop point that has a concrete blocking action;
* the plan requires user testing or manual verification;
* the working tree contains unexpected unrelated changes.

When stopping, explain:

* what was completed;
* what was not completed;
* why execution stopped;
* the exact user action required;
* each decision point the user must answer, with recommendation, alternatives, and impact;
* which stage should run next after approval.

Do not stop merely to ask for a generic OK when verification passed, the plan is updated, no unresolved decision remains,
and the next stage is clear.

## Final Result Test Instructions

The runner must make the user's final test path obvious and concrete.

Every active implementation plan should contain a **Final User Test Instructions** section, either
from the template or added by the runner before the plan is completed. If the section is missing,
add it as soon as the completed behavior is clear enough to describe safely.

Before marking a plan complete or moving it to `completed/`, the runner must:

1. Review the plan's final user test instructions against the actual implemented result.
2. Update the instructions if implementation changed the expected user-visible path, artifact name,
   command, setup, cleanup, or expected result.
3. Treat final manual testing as **mandatory post-completion user testing**, not as a blocking
   runner gate. The runner may complete/archive the plan after implementation and verification are
   done, but it must clearly tell the user that their final acceptance test is still required.
4. Include a user-facing section titled **How To Test The Completed Plan** in the final report.

The final test instructions must be clear enough that the user can perform them without reading the
implementation diff. Include:

* prerequisites and setup, including service/UI commands when relevant;
* exact user actions or CLI commands;
* expected successful result;
* expected failure or safety result, when the feature is a blocker/guard;
* where to inspect artifacts, reports, logs, or UI state;
* cleanup/reset instructions when the scenario creates files, jobs, profiles, scratch data, or reports;
* the sentence: `Post-completion user test: mandatory.`

If no meaningful manual test exists, say that directly and explain which automated verification
commands prove the result instead, then state what the user should inspect to accept the work.
Do not leave the user with a vague "please test" or a generic "review the result" instruction.

## Plan Updates

After each stage, update the implementation plan.

Record:

* stage status;
* files changed;
* implementation summary;
* tests added or updated;
* verification commands run;
* verification results;
* final user test instructions when the plan is complete or when they change;
* deviations from the plan;
* new risks or assumptions;
* new open questions;
* next recommended stage;
* date of update.

Do not mark a stage complete unless its completion criteria are satisfied or the user explicitly accepts the remaining work.

If a plan is finished, recommend moving it from:

`.ai/implementation-plans/active/`

to:

`.ai/implementation-plans/completed/`

If the plan is replaced or no longer valid, recommend moving it to:

`.ai/implementation-plans/superseded/`

When moving a plan between implementation-plan folders, also update repository bookkeeping that
explicitly lists documentation files. In this repository that includes `AegisSync.slnx` solution
folder entries, so Visual Studio shows the plan in its new folder instead of leaving a missing file
under the old folder. Verify the move by checking:

* the old implementation-plan folder no longer contains or lists the file;
* the new implementation-plan folder contains and lists the file;
* `AegisSync.slnx` has the matching `<File Path="...">` entry in the correct folder;
* `git status --short --untracked-files=all` shows the move/new path intentionally.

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

Automated verification is not a substitute for surfacing user test instructions. When a plan is
finished, report both:

* automated verification that was run by Codex; and
* how the user must test the completed behavior themselves after the runner finishes.

## Output Format

After each stage, report:

1. Plan selected.
2. Stage executed.
3. Files changed.
4. Summary of implementation.
5. Tests added or updated.
6. Verification run and results.
7. Plan updates made.
8. Deviations from the plan, if any.
9. New risks or open questions.
10. End-of-stage user action classification.
11. If blocked, the exact user action required.
12. If not blocked, whether the runner is continuing automatically and to which stage.
13. Recommended next stage.

If blocked by any decision, approval, or open question, include a clearly titled **Decision Points** section before the final
next-stage note. Do not make the user infer the decisions from the plan file.

When reporting final plan completion, also include:

14. **How To Test The Completed Plan** with the concrete final user test instructions.
15. The explicit note: `Post-completion user test: mandatory.`

If execution cannot begin, report:

1. Why the plan cannot be run yet.
2. What information or decision is needed.
3. Whether `refactor-planning`, `code-review`, `architecture-review`, or `documentation-refresh` should run first.
