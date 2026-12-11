---
name: code-review
description: Review C#/.NET code across the entire solution by default for bugs, regressions, safety, contracts, SOLID, coding standards, performance, and test coverage. Use a narrower scope only when the user explicitly requests one.
---

# Code Review

Use this skill to review the codebase for bugs, regressions, unsafe edge cases, weak contracts, coding-standard violations, SOLID/design problems, verification gaps, and local structural issues.

Review implementation and code structure throughout the requested scope. Surface local evidence of unclear ownership,
dependency-direction problems, misplaced responsibilities, overly broad contracts, unsafe abstractions, and SOLID
violations. Use `architecture-review` for a system-level design assessment.

Do not edit code unless the user explicitly asks for fixes.

## Purpose

Determine whether the current implementation is correct, safe, readable, maintainable, efficient enough for expected workloads, and aligned with the repository's standards and project profile.

Catch issues such as:

- likely bugs and behavioral regressions;
- incorrect edge-case handling;
- unsafe filesystem, database, network, external process, or UI behavior;
- weak verification or false success conditions;
- mismatches between the state a command mutates and the source later used by billing, reporting, audit, permissions, previews, exports, synchronization, destructive actions, or UI refresh;
- overly loose, misleading, or under-specified contracts;
- cancellation, retry, timeout, resume, idempotency, shutdown, or partial-failure bugs;
- correctness that depends on fixed delays, polling intervals, retry/pass counts, scheduler turns, clock resolution, or assumed machine speed;
- missing failure recording or poor error reporting;
- resource lifetime, disposal, concurrency, async, or thread-affinity problems;
- inefficient unbounded memory, I/O, rendering, database, network, or UI-thread work;
- SOLID/local ownership drift;
- coding-standard violations;
- SOLID violations;
- unclear responsibility boundaries;
- over-broad interfaces or abstractions;
- implementation choices that make correct future change harder;
- missing or inadequate tests.

## When To Use

Use this skill:

- after meaningful implementation changes;
- before committing or merging;
- after Codex changed source files;
- after a bug fix;
- after a feature touches multiple files or subsystems;
- when changes affect safety, security, persistence, artifacts, services, jobs, UI behavior, databases, CLI behavior, external processes, or public contracts;
- when changed code may have consequences outside the files directly edited;
- when the user asks for a whole-solution review;
- when the user asks whether code adheres to standards.

Do not use this skill for trivial documentation-only edits, harmless renames, or pure formatting unless the user explicitly asks.

## Optional Project Guidance

This skill defines the review procedure. When the [project companion](references/project-guidance.md) is available, check
its Applicability section against the repository being reviewed and use matching guidance as project context.

## Review Mode vs Fix Mode

Default to review-only.

In review mode:

- do not edit source code;
- do not silently fix findings;
- report findings clearly enough that the user can decide what to fix;
- recommend the smallest safe fix for each finding.

Only enter fix mode if the user explicitly asks to fix issues.

In fix mode:

- fix only the requested findings or severity levels;
- keep changes small and reviewable;
- do not start broad refactoring unless the finding cannot be fixed safely without it;
- preserve current behavior except where the finding is itself incorrect behavior;
- Add useful comments and update or remove stale comments and XML documentation within the authorized fix.
- run or recommend relevant verification after changes.

## Review Inputs

Establish the baseline from the solution and project definitions, current source, and any working-tree changes. Use
contracts, configuration, tests, project documentation, and engineering standards to establish supported behavior and
local conventions.

## Review Scope

**A code review covers the entire solution and every applicable code-level concern by default.** This applies to
general requests, whole-solution requests, and invocation of this skill without an explicit scope. Review a subset
only when the user explicitly limits the assignment. A supplied diff, open file, recent change, or stated concern
can guide the order and depth of checks within the requested scope.

"Please review the code, especially the retry changes" calls for full coverage with extra depth on retry.
"Review only the changes in this PR" limits the review to those changes and the surrounding behavior needed to
assess them. Cover the full requested scope in either case.

## Review Procedure

1. **Inventory the implementation.** Account for every project and component in scope, including production code,
   tests, entry points, dependencies, and behavior-affecting configuration, scripts, schemas, and migrations. Identify
   supported runtime and deployment variants. Account for generated and external code through the maintained
   inputs, integration contracts, and behavior the solution relies on.
2. **Track coverage before and during the review.** Map each project or component to the applicable sections of
   the bundled checklist. Inspect the implementation and tests of each component. Record the code and evidence
   examined, the assessment, and any open check. Include areas with sound results and give reasons for checks that
   are inapplicable.
3. **Check behavior across boundaries.** Follow actual entry points, state transitions, and error handling through
   callers and consumers. Examine normal, edge, and failure paths, including applicable contention, cancellation,
   retry, partial completion, restart, and recovery. Trace identity, authorization, data, and verification through
   each implementation that carries them forward.
4. **Finish all applicable passes.** Prioritize safety-critical and high-impact code for depth and use multiple
   passes for large solutions. Carry the inventory and coverage forward until the requested scope is addressed.
   If an applicable area remains unreviewed, continue where evidence is available and label the assessment partial.
   Name the unreviewed area, its blocker, and the evidence needed to finish it. Record source inspection, prior test
   evidence, checks executed during this review, and remaining runtime verification separately.

## Review Connected Paths

Follow consequences through callers, implementations, tests, contracts, DTOs, persistence and artifact paths,
DI registrations, UI and CLI entry points, database queries and migrations, service and job paths, verification
and finalization paths, and error reporting. Apply this to explicitly scoped reviews wherever adjacent behavior
is needed to assess the code in scope.

When code mutates state that is also represented in a UI projection, cache, external system, local database, generated artifact, queue, report, or read model, trace both the mutation path and the next consequential read path. Consequential readers include billing/previews, reports, exports, audits, permissions, finalization, cleanup, synchronization, destructive actions, and any UI that claims the operation succeeded.

For a stateful UI or unintended-mutation defect, do not stop after finding one plausible event handler. Inventory every route by which framework or application state can write to the model, including bindings and their update triggers, selection/current-item synchronization, validation and converters, event handlers, commands, behaviors, collection-view state, and deferred callbacks. Compare the lifetime and identity of each source with the lifetime and identity of the record being edited. A programmatic or framework-generated value change is not evidence of user intent.

## Domain Identity, Lineage, And Reference Integrity

When reviewing durable business data, do an explicit identity pass.

Trace important identifiers through:

- UI/view models, commands, requests, and use-case inputs;
- domain drafts, final/issued records, snapshots, and result models;
- repositories, persistence entities, migrations, and query projections;
- external API payloads and local mapping records;
- generated PDFs, reports, exports, logs, and read models when they support later actions.

Check whether:

- each state change targets an exact durable entity;
- each successful state-changing command updates the source that later consequential readers actually query before it reports success;
- IDs needed downstream are preserved rather than dropped because the immediate display does not need them;
- financial, tax, invoice, payment, receipt, credit, audit, import/export, reconciliation, printed, completed, locked, or finalized state is never inferred from names, dates, times, titles, prices, filenames, formatted text, or other descriptive fields;
- snapshots are used for historical display while stable references are used for ownership and state application;
- natural keys are documented, validated, constrained, immutable enough for the domain, and tested against collision/edit cases;
- missing, stale, deleted, or ambiguous references fail safe instead of falling back to broad matching;
- cleanup, refresh, reconciliation, cache invalidation, startup repair, or background work is a recovery fallback and not the only path that makes a just-completed user action safe;
- database schema, EF entities, domain models, DTOs, and tests agree about required identities and null/default behavior;
- tests include duplicate descriptive values such as same name/date/time/category/amount where state must remain distinct.

When a workflow spans multiple state representations, make a small mutation/read matrix: command, source(s) mutated, UI/read-model state changed, source queried by the next consequential workflow, recovery/cleanup path, and failure window between them. Report gaps where a just-completed command can be followed immediately by a stale consequential read.

Failure scenarios to actively look for:

- a command removes or changes one representation and updates visible state, but a later billing/report/export/audit/permission/destructive workflow still reads a stale row, cache entry, queue item, artifact, or projection;
- a command writes local durable state and shows success, but the external item, generated artifact, queue message, cache, search index, or read model used by later workflows was not created or updated;
- tests cover the mutation and downstream reader independently but not the immediate sequence `mutate -> downstream read`.

Treat a lost or weak identity in financial, billing, payment, tax, issued-document, or audit code as a likely Critical finding. It is not enough that the current data set has no duplicate values; review against plausible domain data and future edits.

## Review Priorities

Prioritize findings in this order:

1. Data loss, corruption, false success, unsafe destructive behavior, stale split-source state reaching a consequential reader, state attached to the wrong durable entity, or security/trust-boundary failures.
2. Authorization, path traversal, external input, process execution, secret/privacy, tenant/user/workspace boundary risks.
3. Verification correctness, proof, finalization, idempotency, and durable state truthfulness.
4. Persistence, database, artifact, migration, queue, cache, identity, lineage, or durable-reference consistency risks.
5. Cancellation, retry, timeout, resume, shutdown, and partial-failure recovery correctness.
6. Timing, ordering, scheduling, clock, and machine-speed assumptions that can cause false success, late regressions, or hardware-dependent correctness.
7. Runtime bugs, exceptions, races, deadlocks, resource leaks, and thread/UI-affinity problems.
8. Contract correctness and interface soundness.
9. Unbounded memory, CPU, I/O, database, network, rendering, or concurrency cost that can hurt realistic workloads.
10. Layer boundaries and local ownership drift.
11. SOLID/design-standard adherence.
12. Test coverage and verification gaps.
13. Simplicity, readability, and maintainability.

Do not inflate minor style issues above correctness or safety.

## General Code Review Checks

Apply every relevant section of the [bundled review checklist](references/code-review-checks.md) across the
requested scope. Use the checklist to track coverage and add checks for concerns the inventory reveals.

Include the [comments and XML documentation checks](references/code-review-checks.md#comments-and-xml-documentation)
in every C# review. Check both the accuracy of existing explanations and where the code needs an explanation.

## Severity Levels

Classify findings as:

- **Critical** - likely data loss, corruption, security issue, false success, destructive action without proper guard, broken build, severe correctness failure, stale split-source state reaching a financial/audit/destructive/permission reader, or financial/audit state being applied to the wrong durable entity.
- **High** - likely runtime bug, serious safety/workflow/security bug, important contract flaw, major test gap around risky behavior, or significant local ownership/design drift.
- **Medium** - plausible edge-case failure, maintainability issue, incomplete verification, unclear contract, SOLID/coding-standard concern, performance risk for realistic workloads, or missing tests that should be addressed soon.
- **Low** - minor clarity, naming, style, or small cleanup issue worth fixing only if nearby.

Base severity on the evidenced impact and likelihood. For a finding based on a rule, cite its source and identify it
as a safety or correctness invariant, an accepted project decision, an engineering default, or advisory guidance.
Explain the concrete consequence of departing from a default, such as unclear ownership, brittle tests, or higher
change cost. Present purely advisory preferences as optional suggestions.

## Review Rules

- Findings come first.
- Do not manufacture findings to satisfy a format.
- Use concrete file, line, type, method, configuration, schema, command, or symbol references where possible.
- Distinguish confirmed problems from plausible risks.
- Distinguish bugs from design concerns.
- Distinguish local code-structure issues from full architecture issues.
- Preserve user-visible behavior unless a behavior change was explicitly requested.
- Prefer small targeted fixes over broad rewrites.
- Do not propose speculative abstractions.
- Do not recommend changing source code during review unless the user asked for fixes.
- Group repeated symptoms under one root cause.
- For state-leakage or unintended-edit fixes, require a lifecycle regression scenario that first creates the contaminating state and then observes the next record. A source-shape assertion or isolated happy-path test is not enough when the defect depends on save, discard, selection change, window reuse, or reopening.
- If a finding is architectural rather than local, recommend `architecture-review`.
- If a finding suggests structural friction, recommend `refactor-planning` before editing.
- If documentation appears inconsistent with code, recommend `documentation-refresh`.
- Base any overall verdict or readiness claim on the reviewed baseline, coverage, and verification evidence.

## Output Format

Group findings by severity.

For each finding include:

- severity;
- file/location;
- problem;
- evidence and failure scenario;
- likely impact;
- suggested fix;
- classification: bug, contract issue, SOLID/design issue, coding-standard issue, performance issue, test gap, documentation mismatch, or architecture warning.

Then include:

- reviewed baseline, requested scope, and coverage status;
- coverage by project or component and applicable code-level concern, including areas with sound results,
  inapplicable checks with reasons, and open areas with blockers;
- evidence inspected, verification actually run, and remaining test or runtime checks;
- mutation/read-source gaps in split-source workflows, when relevant;
- whether documentation refresh is warranted;
- whether architecture review is warranted;
- whether refactor planning is warranted;
- recommended next actions.

If there are no important findings in the assessed code, state that result for the reviewed scope and include
the coverage and verification limits.
