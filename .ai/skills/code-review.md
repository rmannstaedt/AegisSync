# Skill: Code Review

Use this skill to review the codebase for bugs, regressions, unsafe edge cases, weak contracts,
coding-standard violations, SOLID/design problems, verification gaps, and local structural issues.

This is a code-level and code-structure review skill.
It is not a full architecture review, but it should catch architectural pressure when it appears locally in code,
such as unclear ownership, dependency-direction problems, responsibilities drifting into the wrong layer,
overly broad contracts, unsafe abstractions, or SOLID violations.

This skill may inspect the whole solution. The current diff is a starting point, not a strict boundary.

Do not edit code unless the user explicitly asks for fixes.

## Purpose

The goal is to determine whether the current implementation is correct, safe, maintainable,
and aligned with the repository’s coding standards and design rules.

This skill should catch issues such as:

* likely bugs;
* behavioral regressions;
* incorrect edge-case handling;
* unsafe filesystem behavior;
* weak verification logic;
* false success conditions;
* overly loose contracts;
* hash/checksum logic that is incomplete, ambiguous, or unsound;
* cancellation, retry, or resume bugs;
* missing failure recording;
* poor error reporting;
* coding-standard violations;
* SOLID violations;
* local ownership drift;
* unclear responsibility boundaries;
* over-broad interfaces or abstractions;
* implementation choices that make correct future change harder;
* missing or inadequate tests.

## When to Use

Use this skill:

* after meaningful implementation changes;
* before committing or merging;
* after Codex has changed source files;
* after a bug fix;
* after a feature touches multiple files or subsystems;
* when a change affects safety, verification, persistence, artifacts, services, jobs, CLI behavior, or UI behavior;
* when changes may have consequences outside the files directly edited;
* when the user asks for a whole-solution review;
* when the user asks whether the code adheres to project standards.

Do not use this skill for trivial documentation-only edits, harmless renames, or pure formatting changes
unless the user explicitly asks.

## Review Mode vs Fix Mode

By default, this skill is review-only.

In review mode:

* do not edit source code;
* do not silently fix findings;
* report findings clearly enough that the user can decide what to fix;
* recommend the smallest safe fix for each finding.

Only enter fix mode if the user explicitly asks to fix issues.

In fix mode:

* fix only the requested findings or severity levels;
* keep changes small and reviewable;
* do not start broad refactoring unless the finding cannot be fixed safely without it;
* preserve current behavior except where the finding is itself incorrect behavior;
* run or recommend relevant verification after changes.

## Review Scope

Default to a whole-solution review when the user asks for a general code review.

If the user provides a specific diff, set of files, or areas of concern, focus on those
but consider whole-solution impact as well.

Follow consequences through the solution.

Inspect not only changed files, but also:

* callers;
* implementations of affected interfaces;
* tests covering the changed behavior;
* contracts and DTOs affected by the change;
* adjacent services;
* persistence and artifact code affected by the change;
* CLI or UI entry points that exercise the changed behavior;
* verification/finalization paths;
* error-reporting paths;
* cancellation/retry/resume paths;
* configuration and dependency-injection registration when relevant.

For very large solutions, prioritize high-risk paths first and clearly state what was not reviewed.

If necessary, review the whole solution over multiple iterations rather than skipping important areas.

Prefer depth on high-risk paths over shallow commentary on every file. If the solution is too large for one pass,
divide the review into explicit passes such as safety/verification, contracts, persistence/artifacts, UI, tests,
and local design.

## Read First

Read the relevant subset of:

* `AGENTS.md`
* `README.md`
* `docs/PROJECT-GUIDE.md`
* relevant numbered rule catalogs under `docs/`
* relevant requirements, architecture, safety, quality, CLI, UI, and design documents under `docs/`
* `.ai/context/architecture.md`
* `.ai/context/decisions.md`
* `.ai/context/progress.md`
* `.ai/standards/coding-standards.md`
* `.ai/standards/architecture-principles.md`
* `.ai/standards/service-and-job-design.md` when service, job, endpoint, or background processing code is involved
* `.ai/standards/persistence-and-artifacts.md` when persistence, file artifacts, manifests, logs, or durable outputs are involved
* `.ai/standards/ui-mechanics.md` when UI, WPF, commands, state, or view-model code is involved
* relevant source and test files
* current git diff/status when available

Do not read every document mechanically. Read what is relevant to the review scope and explain any important scope limits.

## Review Priorities

Prioritize findings in this order:

1. Data loss, corruption, false verification success, or unsafe destructive behavior.
2. Security, path traversal, endpoint allowlist, or unauthorized filesystem access risks.
3. Verification correctness, checksum/hash proof, and finalization safety.
4. Staging, ready-marker, and incomplete-payload handling.
5. Resume, retry, cancellation, and failure recovery correctness.
6. Per-file/action failure recording and durable artifact accuracy.
7. Runtime bugs, exceptions, race conditions, and resource lifetime problems.
8. Contract correctness and interface soundness.
9. Layer boundaries and local ownership drift.
10. SOLID and coding-standard adherence.
11. Test coverage and verification gaps.
12. Simplicity, readability, and maintainability.

Do not inflate minor style issues above correctness or safety.

## General Code Review Checks

Check for:

* null handling, invalid-input behavior, and missing guard clauses;
* mismatches between method names, contracts, return values, and actual behavior;
* unclear preconditions, postconditions, invariants, or ownership expectations;
* off-by-one, empty collection, missing file, missing directory, permission-denied, and already-exists cases;
* incorrect state transitions, missing state validation, or invalid repeated execution;
* idempotency problems where an operation may be retried, resumed, repeated, or partially completed;
* logic that depends on fragile ordering, timing, path casing, culture, current directory, environment, or machine-specific assumptions;
* time, date, timezone, clock, timeout, and duration mistakes;
* equality, comparison, sorting, hashing, or dictionary/set-key problems;
* boundary conversion mistakes between UI, application, domain, infrastructure, persistence, serialization, CLI, or external API models;
* configuration/default-value mistakes, especially where missing configuration silently produces unsafe or misleading behavior;
* serialization/deserialization, file format, schema, or version-tolerance problems;
* exception handling that hides failures, reports success incorrectly, loses diagnostic context, or catches too broadly;
* async/await misuse, blocking waits, unobserved tasks, fire-and-forget work, or cancellation-token neglect;
* resource lifetime, disposal, stream ownership, database context, file handle, lock, timer, or event-subscription leaks;
* dependency lifetime problems, especially captive scoped services, unintended singletons, or services holding mutable operation state;
* unnecessary buffering of large data;
* non-streaming file or network operations where streaming is required;
* race conditions around shared state, files, directories, markers, manifests, persistence, background jobs, or finalization;
* concurrency issues, including unsafe shared mutable state, missing synchronization, deadlocks, and assumptions that code is
  single-threaded when it may not be;
* mutable shared state that can leak across operations, requests, sessions, tests, or users;
* missing validation before irreversible, destructive, externally visible, or expensive work;
* logging, diagnostics, or reporting that omit enough context to diagnose failures;
* tests that assert implementation details rather than observable behavior;
* tests that miss important edge cases, failure paths, cancellation paths, retry paths, or boundary conditions;
* dead code, duplicated logic, confusing control flow, or unnecessary complexity when it affects correctness, readability, maintainability,
  or change safety;
* code that is hard to read, hard to reason about, or hard to change correctly;
* code logic that happens to work now but is brittle, under-specified, or likely to cause bugs when the next feature is added;
* patterns that commonly lead to logic errors, such as duplicated conditionals, inverted boolean meaning, mixed inclusive/exclusive bounds,
  fall-through defaults, hidden side effects, or partially updated state.
* compiler, analyzer, nullable, or code-style warnings that indicate real correctness, contract, maintainability, or safety issues;

## Contract and API Checks

Pay special attention to contracts.

A contract is not only the formal interface or method signature. It also includes method names, return types, nullability
annotations, exceptions, result models, comments, XML documentation, tests, and the assumptions callers are expected to rely on.

Check whether:

* interface names, method names, parameter names, and result names accurately describe their behavior and guarantees;
* method signatures make invalid or unsafe use difficult;
* preconditions, postconditions, invariants, and ownership expectations are clear;
* return values distinguish success, partial success, failure, cancellation, skipped work, validation failure, and not-found cases where
  those states matter;
* failure information is durable and detailed enough for later diagnosis;
* error handling is consistent across related APIs;
* exceptions versus result objects are used deliberately rather than inconsistently;
* cancellation behavior is explicit: whether cancellation is best-effort, immediate, leaves partial state, or produces durable
  failure/cancellation records;
* retry and idempotency behavior is clear for operations that may be repeated, resumed, or partially completed;
* contracts define what happens for null, empty, missing, duplicate, malformed, unsupported, or unknown values;
* nullable values, empty values, and missing values are handled explicitly;
* enum values have safe handling for unknown, default, invalid, or future values;
* DTOs and result models preserve the information needed by later stages;
* abstractions hide implementation details without hiding necessary guarantees;
* contracts are too loose for safe implementation;
* contracts are too narrow or over-specific in ways that force callers to know implementation details;
* callers rely on assumptions not expressed in the interface;
* implementations fulfill the documented and implied contract;
* multiple implementations of the same interface provide compatible behavior;
* method names do not overpromise, such as `Verify`, `Ensure`, `Commit`, `Finalize`, `Atomic`, `Safe`, or `Complete` when the
  implementation only performs a weaker operation;
* boolean return values are not hiding important result states;
* optional parameters, default values, and overloads cannot accidentally select unsafe behavior;
* ownership and lifetime of returned streams, buffers, contexts, handles, entities, or disposable objects is clear;
* mutable returned objects cannot be modified in ways that break later assumptions;
* collections are clearly live views, snapshots, ordered, unordered, distinct, mutable, immutable, or caller-owned where that matters;
* async methods do not hide fire-and-forget work behind a completed task;
* synchronous APIs do not secretly block on asynchronous work in risky ways;
* API boundaries do not leak infrastructure concerns into higher layers or force higher layers to compensate for lower-layer ambiguity;
* serialization, persistence, CLI, UI, or external API models are not mistaken for domain contracts unless that is intentional;
* versioning, compatibility, and future extension have been considered where the contract is durable or externally visible.

If a contract permits unsafe, ambiguous, misleading, or under-specified implementation, report that even if the current
implementation happens to work.

If the implementation relies on a guarantee that is not expressed by the contract, report that as a contract weakness.

If the contract is sound but the implementation violates it, report that as an implementation bug.

## SOLID and Local Design Checks

This skill should catch local SOLID, code-structure, and design-standard problems.

This is not a full architecture review. It may report local architecture pressure, ownership drift, or
dependency-direction problems, but it should not propose broad architectural rewrites. If the issue is larger than a
local code review finding, recommend running the `architecture-review` or `refactor-planning` skill.

Check whether:

* classes, methods, and modules have focused responsibilities;
* a class or service has become a junk drawer for unrelated behavior;
* methods are doing orchestration, validation, persistence, transformation, reporting, and side effects in one place;
* dependencies are stable, purposeful, and aligned with the class’s responsibility;
* dependencies are at the appropriate abstraction level for the class’s layer and responsibility;
* large DI constructors are treated as design signals, not automatic findings; report them only when the dependency set suggests mixed
  responsibilities, unclear ownership, hidden orchestration, missing intermediate collaborators, or difficult testing;
* interfaces are narrow, meaningful, and named after the role they provide;
* abstractions clarify ownership, seams, or substitution needs rather than adding ceremony;
* abstractions are not created only to satisfy a pattern or make everything mockable;
* callers depend on abstractions where useful, but not on vague abstractions that hide important behavior or guarantees;
* high-level policy is not depending on low-level implementation details;
* low-level infrastructure is not making application policy decisions;
* domain or application code is not forced to understand infrastructure, UI, serialization, persistence, CLI, or framework concerns;
* UI code is not performing backend execution work;
* ViewModels do not accumulate unrelated backend, persistence, orchestration, or infrastructure responsibilities;
* repositories remain persistence-focused and do not become policy or workflow coordinators;
* services remain cohesive and do not become broad “manager” or “helper” objects;
* validators, projectors, planners, executors, reporters, repositories, and adapters keep distinct responsibilities;
* inheritance represents a valid “is-a” relationship;
* composition would be safer, clearer, or more flexible than inheritance;
* base classes are not hiding important control flow, state, or lifecycle assumptions;
* shared helpers do not obscure domain meaning or merge unrelated use cases;
* boolean flags, optional parameters, or mode arguments are not causing one method to perform several different jobs;
* public methods do not require callers to know a hidden call order or lifecycle sequence;
* mutable state is not retained in services that should be stateless;
* operation-specific state does not leak between calls, sessions, requests, jobs, tests, or users;
* side effects are explicit and occur at the expected layer;
* command/query separation is respected where it matters for clarity and safety;
* result models and DTOs are not being used as dumping grounds for unrelated concerns;
* domain models are neither anemic data bags when behavior belongs with them, nor overstuffed objects that know about infrastructure
  or UI concerns;
* code duplication is not encoding subtly different business rules in multiple places;
* local design makes the next likely change easier and safer rather than harder;
* code style follows the repository standards.

Prefer findings that affect correctness, maintainability, testability, change safety, or clarity of ownership.

Do not report purely subjective design preferences as findings.

Do not recommend broad architecture rewrites from this skill. For larger boundary, topology, layering, or ownership issues,
recommend the `architecture-review` skill. For justified structural changes, recommend the `refactor-planning` skill before
editing.

## Solution-Specific Safety Checks

When reviewing file-sensitive, content-sensitive, security-sensitive, remote-execution, sync, backup, restore, migration,
or verification systems, check:

* Does the change weaken checksum proof?
* Is hash algorithm selection explicit and sound?
* Are hash/checksum contracts strong enough for the caller’s safety assumptions?
* Can a file be reported verified without actually proving the intended content?
* Can source-changed-during-read cases produce false success?
* Can a staged payload be processed before it is complete?
* Can a ready marker be observed before all required payload and metadata are durable?
* Can endpoint code touch paths outside allowlists?
* Are paths normalized and validated before use?
* Are path traversal, symlink/reparse-point, casing, and relative-path issues considered where relevant?
* Can UI code perform backend execution work?
* Did Infrastructure start making sync-policy decisions?
* Are destructive behaviors guarded by explicit approval?
* Are per-file/action failures recorded?
* Are partial failures visible in durable outputs?
* Are large files streamed rather than loaded into memory?
* Are retry and resume semantics safe after interruption?
* Does cancellation leave durable state in a truthful and recoverable condition?
* Are manifests, plans, results, logs, and reports consistent with each other?
* Are safety requirements implemented or merely documented?

## Whole-Solution Impact Review

When reviewing the whole solution, do not stop at the changed files.

Trace important changes through:

* public interfaces;
* dependency-injection registrations;
* command handlers;
* service orchestration;
* background jobs;
* endpoint handlers;
* persistence and artifacts;
* verification and finalization;
* UI/view-model entry points;
* tests;
* documentation when code behavior contradicts documented behavior.

If the review cannot cover the whole solution completely, explicitly state the reviewed areas and remaining blind spots.

## Severity Levels

Classify findings as:

* **Critical** — likely data loss, corruption, security issue, false verification success, destructive action without proper guard,
  broken build, or severe correctness failure.
* **High** — likely runtime bug, serious safety/workflow bug, important contract flaw, major test gap around risky behavior, or
  significant local ownership/design drift.
* **Medium** — plausible edge-case failure, maintainability issue, incomplete verification, unclear contract, SOLID/coding-standard
  concern, or missing tests that should be addressed soon.
* **Low** — minor clarity, naming, style, or small cleanup issue worth fixing only if nearby.

Do not inflate severity.

Do not report purely subjective style preferences as findings.

## Review Rules

* Findings come first.
* Do not manufacture findings to satisfy the review format.
* Use concrete file, line, type, method, or symbol references where possible.
* Distinguish confirmed problems from plausible risks.
* Distinguish bugs from design concerns.
* Distinguish local code-structure issues from full architecture issues.
* Preserve user-visible behavior unless a behavior change was explicitly requested.
* Prefer small targeted fixes over broad rewrites.
* Do not propose speculative abstractions.
* Do not recommend changing source code during the review unless the user asked for fixes.
* If a finding is architectural rather than local, recommend the architecture-review skill.
* If a finding suggests structural friction, recommend the refactor-planning skill before editing.
* If documentation claims appear inconsistent with code, recommend the documentation-refresh skill.
* If no important issues are found, say so clearly and mention remaining verification gaps.
* Do not report the same root cause repeatedly across many files; group related symptoms under one finding when they share the same cause.

## Verification Expectations

Check whether appropriate verification was run or should be run.

When practical, recommend or run relevant commands such as:

* build;
* unit tests;
* integration tests;
* focused test filters;
* static analysis, analyzers, nullable warnings, code-style checks, or compiler warnings;
* formatting checks;
* manual scenario checks.

Do not claim verification passed unless it was actually run.

If tests cannot be run, explain why and state what remains unverified.

For code changes involving safety, verification, persistence, artifacts, services, or jobs, ordinary build success is not enough.
Identify the behavioral tests or scenario checks needed.

## Output Format

Group findings by severity.

For each finding include:

* severity;
* file/location;
* problem;
* evidence;
* likely impact;
* suggested fix;
* whether it is a bug, contract issue, SOLID/design issue, coding-standard issue, test gap, or architecture-warning.

Then include:

* review scope;
* files/areas inspected;
* important areas not inspected, if any;
* verification status;
* remaining test gaps;
* whether documentation refresh is warranted;
* whether architecture review is warranted;
* whether refactor planning is warranted;
* recommended next actions.

If no important findings are found, say so clearly and include:

* scope reviewed;
* verification performed;
* remaining blind spots;
* tests still recommended, if any.
