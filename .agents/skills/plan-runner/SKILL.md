---
name: plan-runner
description: Execute or resume an existing staged implementation plan. Gather all known user decisions before implementation, then complete and verify the requested stages in order and keep the plan current.
---

# Plan Runner

Use this skill when the user asks to execute or resume an existing staged implementation plan. Use `implementation-plan` or `refactor-planning` to create a plan.

## Authorization and continuation

A request to run a plan authorizes all stages within the requested scope, including their reviews, verification, documentation, and follow-on skills. This includes changes to behavior, contracts, durable formats, or safety rules when the accepted plan specifies them. Honor explicit limits in the user's instructions, such as a request to run only one stage or to wait for the user at a named point. Follow applicable permissions and safety requirements.

Execute one coherent stage at a time. Review and verify each stage, update the plan, and continue directly to the next authorized stage in the same run whenever its prerequisites are satisfied. Continue until the requested scope is complete or every remaining stage in scope depends on a genuine blocker.

Treat a plan's review stop as a checkpoint for the runner to inspect the work, run the required checks, and record the results. This applies to labels such as `Review stop: Yes` and `Automatic continuation: No at the review stop`. Once the review is complete, continue if the next stage is ready. Generic sign-off fields and informational reviews require no user action. A specific wait requested by the user or a concrete prerequisite named in the plan still applies.

## Optional Project Guidance

This skill defines the workflow. When the [project companion](references/project-guidance.md) is available, check its
Applicability section against the repository and use matching guidance as project context.

## Select, validate, and resume the plan

Use the plan named by the user or identified by the current work. Otherwise use the repository’s active-plan location,
including any applicable project companion. In a repository with no convention, check `implementation-plans/active/` and
look for plans marked active elsewhere in the working tree. Select the only applicable plan. When multiple plans are genuinely
plausible, list their names and ask which one to run. Run multiple plans only with explicit user authorization and clear
ordering. If no suitable plan exists, explain why and identify `implementation-plan` or `refactor-planning` as appropriate.

Read the plan, the files it names, and the relevant code and tests. Consult available project documentation, engineering
standards, decisions, verification records, and Git changes to establish the current state.

Use the repository's available guidance when an optional reference is missing. Confirm the plan is active, its goal and non-goals are clear, its stages and verification criteria are usable, and its assumptions fit the current code. Resolve moved files or other routine drift using current evidence. Preserve unrelated work and reconcile compatible changes in shared files. If an unresolved conflict, unsafe assumption, or materially stale plan prevents reliable execution, record the exact problem and resolve it within scope or route the affected work to replanning.

On resume, use the durable plan, recorded decisions, verification results, and working tree together. Check that completed stages are reflected in the code or docs they changed. Pick up any partially implemented stage from its last evidenced checkpoint. Reopen a missing prerequisite when needed and keep completed stages supported by existing evidence. Use the same records to establish which later stages the current request authorizes.

## Resolve known decisions before implementation

At the start of each run, review every remaining stage in the requested scope, including its reviews and verification. Look through open questions, stated input requirements, assumptions, and conditional branches for choices the user needs to make. Include choices that affect only a later stage.

Ask for a decision only when all three conditions hold.

1. A stage in scope depends on a material choice about what to implement.
2. The user's instructions, previous decisions, accepted plan, repository rules, and current evidence leave that choice unresolved.
3. Proceeding would require guessing at intent or making an unauthorized change to scope.

Material choices can affect product behavior, safety guarantees, architecture, public contracts, or durable data. Use the specified outcome when it is clear. Resolve routine implementation choices through engineering judgment and report consequential assumptions. Record previously answered questions as resolved in the plan, even if an old stage label still calls them open. Run available checks that can resolve a choice during preflight. For a foreseeable outcome that needs a user decision, ask what policy to apply if it occurs.

Ask all remaining required decisions together in one **Decision Points** request before implementing. For each, name the affected stage or outcome, give the meaningful options and any supported recommendation, explain the consequence, and specify the answer needed. Continue independent preparation while awaiting answers. Record the answers in the plan and start implementation once the required decisions are settled. If preflight finds no decisions to ask, start immediately.

Identify any other foreseeable prerequisite the runner cannot supply, such as access to a test environment or a manual check expressly required before a later stage. Resolve what is available up front. Record any prerequisite that becomes actionable only after implementation generates the thing to inspect. Apply it only to the work that depends on it. Final post-completion user acceptance follows the rules below.

## Unexpected decisions during execution

Ask during execution only if an unforeseen finding or change in circumstances exposes a material choice that could not reasonably have been raised during preflight and meets the three conditions above. Check the new evidence against existing decisions and try to resolve the issue within the plan's scope first. If user input is essential, explain what changed and ask the smallest question that unblocks the affected work. Continue independent work, record the answer in the plan, and resume dependent work once the choice is settled.

## Execute, review, and verify each stage

1. Confirm the stage goal, completion criteria, affected files, and applicable decisions. Check whether a prerequisite from an earlier stage is still unresolved.
2. Implement the authorized stage within the plan's scope. Preserve the plan's behavior-preserving boundary and protect unrelated user changes. Compare the result against the approved scope to catch accidental changes to public behavior, durable data, safety invariants, or ownership.
3. For a defect, reproduce the failure with the smallest meaningful check. Run the planned verification, including affected downstream scenarios and any required independent stage review. Use the repository's full fallback when coverage is uncertain or the change requires it.
4. Address findings in the stage that owns the behavior. Recheck the fix and its effects. Record the evidence and update the plan before moving on.
5. Give a brief update that identifies the stage, result, and next stage or concrete blocker. Continue automatically whenever the next stage is ready.

Run the follow-on skills the plan calls for. Route other substantial changes to the relevant skill when warranted.

- Use `code-review` for non-trivial, safety-sensitive, contract, persistence, migration, service, or cross-layer changes.
- Use `architecture-review` for changes to dependency direction, runtime topology, service boundaries, or workflow ownership.
- Use `ui-review` for user-facing workflows, accessibility, command state, progress, or Presentation boundaries.
- Use `documentation-refresh` when public behavior, durable formats, architecture, safety guarantees, project rules, or status documentation changes.

If a required review cannot run as planned, record why and check whether an authorized equivalent covers the requirement. Apply the unexpected-decision rule only if a finding genuinely requires an unresolved material choice.

For behavior involving safety, persistence, migrations, services, endpoints, external processes, or UI state, exercise the affected behavior in addition to compiling the code. Create the relevant state, cross the real transition, and observe the outcome, including persisted state when applicable. For a state-leakage regression, edit and save one record, open another, check its untouched fields, and reopen it to check visible and persisted state. Repeat through another transition if the bug depends on reuse. Use source assertions as supplementary evidence.

## Keep corrections separate from closure

Before a costly run, identify what changed since the last check, which decision this run can make and what scope the actual proposal will trigger. Check the [project companion](references/project-guidance.md) for automatic triggers. Combine checks that exercise the same proposal. Avoid repeating a build or independent review that the mandatory gate already performs. Run parallel builds only with isolated outputs.

Measure elapsed time as well as case counts. If one scenario dominates, inspect the test report for repeated setup, service launches, polling and transfers. When tightening a contract, check how shared fixtures, fakes and older records supply the required evidence. Run their affected tests early. For new regression coverage, exercise variations at the smallest boundary that reproduces the failure. Keep end-to-end cases for real transitions, contract differences and downstream effects. Preserve existing assertions and isolation.

When a fix changes the order of checks, search the tests for every affected error code and outcome. Include cases where more than one condition holds. Exercise each mode that shares the code, including retries, and confirm which result must take priority. Test names alone can hide a relevant assertion.

Use the integrated suite and whole-solution review for final acceptance once all implementation stages have passed. If closure finds a blocker, reopen its owning stage immediately. Keep the plan active and remove the pending closure move and completion claims from the correction proposal. Preserve the rejected evidence and unrelated work. Obtain focused verification and independent acceptance of the correction before attempting closure again.

If successive reviews expose variants of one failure, identify the invariant that all readers must enforce. Test combinations of causes, normal controls and unaffected cases together. Correct the shared decision once. Track the revision, checks, elapsed time, fallback reason and missing evidence. If a retry would repeat the same expensive work, identify the changed input or unmet requirement first. Diagnose a scope mismatch before another attempt. A focused pass cannot replace required final verification of the finished revision.

## Handle blockers and record progress

Diagnose failed checks, access or environment issues, and conflicts with existing changes. Fix recoverable problems within scope, try permitted alternatives, and rerun the affected checks. Hold dependent stages when required verification still fails, required evidence is unavailable, or an applicable safety or authorization boundary prevents work. Continue unaffected work. Treat ordinary review notes, optional feedback, and residual risks that leave the next stage safe as progress updates.

Use **User action required** when a step genuinely needs the user. State the exact action, the evidence or reason it is needed, and which work depends on it. For an unresolved decision, include **Decision Points**. If execution stops, report what is complete, what remains, the concrete blocker, and where to resume. When work can continue, name the next stage and proceed without waiting for a generic acknowledgment.

After each stage, update the persistent plan with:

- Dated status, implementation summary, and affected files.
- Tests added or updated, exact verification commands or scenarios, and observed results. Record the environment, test data,
  or evidence location when they matter to the result.
- Deviations, risks, assumptions, decisions, open questions, and the next stage or dependency.
- Any changes to the final user test instructions.

Record a check as passed only when it ran successfully. Record failed, skipped, and unavailable checks with the reason and the behavior that remains unverified. Complete a stage when its criteria are met or the user explicitly accepts the outstanding work. Record that acceptance and the actual evidence separately. Skip a stage only when the user approves or the plan documents why it became unnecessary.

## Close the plan and preserve acceptance

Keep the plan's **Final User Test Instructions** section current as behavior becomes clear. Before closure, check it against the implementation and update any changed commands, setup, artifact names, expected outcomes, and cleanup. Include prerequisites, the working directory when relevant, exact actions, success and applicable failure outcomes, evidence locations, and cleanup. If there is no meaningful manual scenario, identify the automated commands that demonstrate the result and explain what the user should inspect.

Implementation completion and release acceptance are separate. Record required final user testing as pending after implementation and its verification gates are complete. An artifact whose essential lifecycle behavior can only be checked manually is an unverified candidate until that check passes. Honor explicit release conditions and prerequisites for later stages.

When the entire plan is complete, follow the repository’s closure convention. In an `active/`, `completed/`, and
`superseded/` layout, move completed plans to `completed/` and clearly replaced plans to `superseded/`. For a standalone
plan with no filing convention, record its terminal status in place. If stages remain outside the requested scope, record the
next stage and keep the plan active. When a plan moves, update matching solution entries, manifests, or indexes. Verify the
old and new paths, the updated entries, and the intended change in Git when available.

Report the completed result and the verification actually performed. Under **How To Test The Completed Plan**, link to
**Final User Test Instructions** at the plan’s final path. Summarize the working directory when relevant, exact action or
command, expected result, and evidence location. Report the plan’s actual acceptance status, including any required manual
check that is pending. When automated checks cover acceptance, identify what the user can inspect.

## Examples

- Stage 4 passes verification and has `Review stop: Yes`, `Automatic continuation: No at the review stop`, and `User input required before stage: No`. Record the review and start Stage 5.
- Stage 2 has an unresolved behavior choice and Stage 7 has an unresolved deployment policy. Ask both questions in the same request before starting the first stage.
- A plan leaves a migration policy open, and the user has since confirmed there is no historical data to migrate. Record that answer during preflight and proceed.
- An unexpected recovery bug exposes two fixes with materially different user-visible outcomes. If prior decisions and the new evidence leave the desired outcome open, ask which outcome the user wants while completing independent checks.
- A required test initially fails. Diagnose and fix the issue within scope, rerun the test, and continue once it passes.
- A closing review finds a service defect. Restore the active plan, reopen the service stage and test the failing case plus unaffected controls. Obtain independent acceptance of that correction, then submit the finished revision for integrated verification.
