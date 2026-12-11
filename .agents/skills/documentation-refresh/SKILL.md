---
name: documentation-refresh
description: Update repository documentation and AI context after code, architecture, commands, public behavior, artifacts, service behavior, UI behavior, project structure, or durable decisions change. Use when docs may be stale; do not change source code unless explicitly asked.
---

# Documentation Refresh

Use this skill when code, architecture, requirements, workflow, safety rules, command-line behavior, UI behavior, database behavior, artifact formats, configuration, project structure, or durable project decisions require documentation updates.

This skill keeps documentation aligned with the current implementation. It should update documentation and agent context only. It must not change C# source code, project files, schemas, migrations, generated artifacts, or runtime behavior unless the user explicitly asks for implementation work.

## Purpose

Documentation refresh has two responsibilities:

1. Update documentation after known changes.
2. Correlate documented behavior against the actual codebase so docs describe what the code really does, what is partially implemented, and where known gaps remain.

Do not treat existing documentation as automatically true. Verify important claims against source code, tests, project files, command definitions, CLI or executable behaviour, artifact formats, configuration, and current repository structure when practical.

## When To Use

Use this skill:

- after meaningful implementation work;
- after architecture, requirements, workflow, safety, security, UI, CLI, database, service, worker, job, artifact, or project-structure changes;
- after public behavior, command-line behavior, artifact formats, configuration, migrations, or generated outputs change;
- after a feature or refactor changes how the system actually works;
- when documentation may have become stale;
- when documentation claims need checking against implementation;
- before handing work over to a future Codex session.

Do not use this skill for every tiny edit. For very small local changes, a short progress or handoff note may be enough.

## Optional Project Guidance

This skill defines the workflow. When the [project companion](references/project-guidance.md) is available, check its
Applicability section against the repository and use matching guidance as project context.

## Inputs To Inspect

Read the relevant project documentation, including setup guides, design and requirements documents, standards, rule catalogs,
and decision records. Consult onboarding, progress, handoff, or implementation plans when the work touches them. Compare
the claims against the implementation, tests, build configuration, and current Git changes.

Pay special attention to documentation that describes:

- safety, security, authorization, trust, or privacy guarantees;
- verification or finalization guarantees;
- checksum behavior;
- staging markers, proof artifacts, failed payloads, or equivalent artifact-proof behavior where relevant;
- project-specific authorization, restricted-scope, trust, signing, or endpoint/service-boundary behavior;
- retry, resume, cancellation, shutdown, timeout, and partial-failure behavior;
- destructive action guards;
- CLI commands, options, exit codes, and output;
- configuration and options;
- output artifacts, file formats, artifact names, JSON/JSONL formats, report formats, logs, migrations, and retention;
- service, worker, queue, job, scheduler, and background-processing flow;
- UI state, command availability, validation, progress, accessibility, and control-surface behavior;
- database schema, migrations, concurrency, transactions, and data access rules.

Check related active plans before refreshing project status. Follow the repository’s plan lifecycle for completed or superseded
work. Keep temporary execution history in plan or context files and put durable decisions, implemented behavior, changed rules,
and current project state in the appropriate project documentation.

## Documentation Roles

Follow the repository’s documented roles and existing layout.

- Setup guides and READMEs describe project use and navigation.
- Design and requirements documents describe the system and its expected behavior.
- Engineering standards define conventions and rules.
- Project context records current decisions, progress, and handoffs.
- Implementation plans track staged execution and its verification.
- Skill folders contain their own reusable procedures and bundled references.

## Implementation Correlation

When documentation describes behavior that should already exist, inspect implementation enough to classify the claim:

- **Implemented** - code appears to perform the documented behavior.
- **Partially implemented** - code performs some documented behavior but important cases, checks, flows, or guarantees are missing.
- **Not implemented** - docs describe planned or desired behavior that current code does not appear to support.
- **Implemented but undocumented** - code contains behavior, constraints, commands, file formats, safety checks, edge cases, or UX behavior not described in relevant docs.
- **Unclear** - implementation could not be verified confidently from inspected files.

When a documented feature is not implemented or partially implemented, do not silently rewrite docs to pretend it works. Make docs honest by marking the behavior planned, partial, pending, limited, or requiring follow-up, depending on evidence.

When code behavior differs from documentation, prefer truthfulness over aspiration.

## Workflow

1. Identify the requested documentation scope.
2. Inspect the relevant docs before editing.
3. Identify which documents are authoritative for the affected topic.
4. Inspect relevant source, tests, project files, command definitions, schemas, migrations, UI surfaces, or artifacts needed to verify claims.
5. Compare documentation claims against actual implementation.
6. Classify mismatches as stale docs, implementation gaps, undocumented behavior, or unclear evidence.
7. Update only affected documents and context files.
8. Preserve stable rule IDs unless the rule itself changes.
9. If a rule changes meaning, update references and explain the change.
10. Keep entry points concise and put detailed guidance in its established documentation, context, or standards location.
11. Keep continuation notes current enough for future sessions.
12. Check cross-references, filenames, terminology, command names, paths, and duplicated statements.
13. Do not invent requirements, implementation progress, safety guarantees, or design decisions unsupported by codebase or project context.

## Consistency Checks

Search for stale:

- paths and folder names;
- filenames and documentation conventions;
- old project names;
- command names, options, exit codes, and examples;
- target frameworks and SDK claims;
- rule IDs;
- type, namespace, component, or runtime-role names;
- artifact names and schemas;
- status claims such as implemented, complete, supported, guaranteed, validated, verified, final, or deprecated.

Hyphenated documentation filenames are preferred where the repository already uses that convention. Do not introduce mixed filename conventions without a reason.

Check that:

- setup instructions, project documentation, context, implementation plans, and standards agree on current facts and rules.
- formal docs and agent context agree on current project state;
- safety, service or endpoint, staging, finalization, and verification claims match actual implementation;
- implementation plans distinguish completed work from planned work;
- progress and handoff files do not present old blockers as current blockers;
- numbered rule catalogs remain internally consistent;
- links and referenced paths point to existing files where practical.

## Handling Code/Documentation Mismatches

Choose the smallest truthful documentation update:

- If code is correct and docs are stale, update docs.
- If docs describe intended future behavior, mark it planned, pending, or not yet implemented.
- If code has behavior missing from docs, add concise documentation in the right place.
- If code appears wrong or incomplete, document the gap and recommend `code-review`, `architecture-review`, or `refactor-planning` rather than changing code.
- If evidence is uncertain, state uncertainty and recommend the next verification step.

Do not fix code during documentation refresh unless explicitly asked.

## Rule and Requirement Handling

Preserve stable rule IDs unless the rule itself changes.

When rule meaning changes:

- update the rule text;
- update references to that rule;
- note whether the implementation currently satisfies the rule;
- distinguish accepted requirements from proposed requirements;
- avoid presenting future or aspirational rules as currently enforced.

If an implementation gap is discovered against a numbered rule, document it clearly as a gap, limitation, or pending implementation item.

## Handoff, Decisions, and Progress

In handoff notes, record the current goal, state, files in focus, relevant constraints, unresolved issues, and next actions.

In decision records, capture durable choices, rationale, relevant alternatives and tradeoffs, and their implications.

In progress notes, capture recent completed work, current state, evidence or documentation gaps, blockers, and next actions.

## Code Comments and XML Docs

Documentation refresh should not become a general code-commenting pass.

If documentation review reveals stale or misleading nearby comments or XML docs, call that out. Only update code comments or XML docs if the user explicitly allowed documentation-adjacent code-comment changes.

When comments are updated, follow the coding standards: explain why, preserve non-obvious mechanics and boundaries, keep comments short, remove stale comments, and avoid decorative narration.

## Verification

Documentation-only changes do not require a build unless source files, project files, generated-code inputs, command behavior, artifact formats, schemas, or migrations changed.

Documentation-only changes do require a consistency pass:

- check referenced files exist where practical;
- search for stale paths and names;
- check links and cross-references where practical;
- check documented commands, options, artifacts, schemas, and paths against current source where practical;
- compare important safety, security, verification, workflow, UI, database, and architecture claims against relevant code;
- note claims that could not be verified.

If source files or project files were unexpectedly changed, stop and report that source changes occurred. Run build/test only if source or project edits were authorized and relevant.

## Output

Summarize:

- documents changed;
- why they changed;
- implementation/documentation mismatches found;
- implementation gaps documented;
- implemented-but-undocumented behavior added;
- consistency checks performed;
- rule IDs added, changed, deprecated, or marked not yet implemented;
- source files inspected for correlation;
- verification performed;
- anything intentionally left unchanged;
- unresolved questions or recommended follow-up reviews.

If no documentation updates are needed, say so clearly and include remaining verification gaps.
