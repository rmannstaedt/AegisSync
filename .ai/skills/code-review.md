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

Read `.ai/skills/references/code-review-checks.md` for a comprehensive checklist of general code review checks to apply
when using this skill.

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
