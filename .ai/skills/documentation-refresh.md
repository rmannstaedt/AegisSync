# Skill: Documentation Refresh

Use this skill when code, architecture, requirements, workflow, safety rules, command-line behavior,
artifacts, or project structure changes require documentation updates.

This skill keeps the repository documentation aligned with the current implementation.
It should update documentation and agent context only.
It must not change C# source code, project files, schema, migrations, generated artifacts,
or runtime behavior unless the user explicitly asks for implementation work.

## Purpose

Documentation refresh has two responsibilities:

1. Update documentation after known changes.
2. Correlate documented behavior against the actual codebase so the documentation reflects what the code really does,
   what is implemented only partially, and where known gaps remain.

Do not treat existing documentation as automatically true. Verify important claims against source code, tests,
project files, CLI behavior, generated artifacts, and current repository structure when practical.

## When to Use

Use this skill:

* after meaningful implementation work;
* after architecture, requirements, workflow, or safety rules change;
* after command-line behavior, artifact formats, configuration, or project structure change;
* after a feature or refactor changes how the system actually works;
* when documentation may have become stale;
* when documentation claims need to be checked against the implementation;
* before handing work over to a future Codex session.

Do not use this skill for every tiny edit. For very small local changes, a short progress note may be enough.

## Inputs to Inspect

Read the relevant subset of:

* `README.md`
* `AGENTS.md`
* `docs/PROJECT-GUIDE.md`
* project design, requirements, implementation-plan, architecture, business-rule, safety-rule, quality-rule, UI, CLI,
  and numbered-rule documents under `docs/`
* `.ai/context/*`
* `.ai/standards/*`
* `.ai/prompts/*` when onboarding or recurring prompt guidance may be affected
* relevant source files
* relevant test files
* relevant project files
* current git diff/status when available

Pay special attention to documentation that describes:

* safety guarantees;
* verification guarantees;
* checksum behavior;
* staging and ready-marker behavior;
* endpoint allowlists;
* retry, resume, and cancellation behavior;
* destructive action guards;
* CLI commands and options;
* output artifacts and file formats;
* background services and job flow;
* UI control-surface behavior.

When implementation plans exist under `.ai/implementation-plans/`, check whether active plans are still current when refreshing
documentation after related work.

Do not convert implementation plans into permanent architecture documentation automatically. Instead:

- move completed plans to `completed/` when the work is done;
- move obsolete plans to `superseded/`;
- update formal docs only with durable decisions, implemented behavior, changed rules, or current project state.

## Documentation Roles

Keep documentation responsibilities separated:

* Root-level `README.md` is the human-facing repository entry point.
* Root-level `AGENTS.md` is the agent entry point and navigation hub.
* `docs/` contains formal project documentation.
* `.ai/context/` contains current agent-oriented project state, architecture memory, decisions, progress, and handoff context.
* `.ai/standards/` contains stable engineering standards and project rules.
* `.ai/prompts/` contains reusable prompts and onboarding instructions.

Do not mix these responsibilities unnecessarily.

## Implementation Correlation

When documentation describes behavior that should already exist, inspect the actual implementation enough to classify the claim.

Use these categories:

* **Implemented** — the code appears to perform the documented behavior.
* **Partially implemented** — the code performs some of the documented behavior, but important cases, checks, flows, or guarantees
  are missing.
* **Not implemented** — the documentation describes planned or desired behavior that the current code does not appear to support.
* **Implemented but undocumented** — the code contains behavior, constraints, commands, file formats, safety checks, or edge cases
  not described in the relevant documentation.
* **Unclear** — the implementation could not be verified confidently from the inspected files.

When a documented feature is not implemented or only partially implemented, do not silently rewrite the docs to pretend it works.
Instead, make the documentation honest by marking the behavior as planned, partial, pending, limited, or requiring follow-up,
depending on what the evidence supports.

When code behavior differs from documentation, prefer truthfulness over aspiration.

## Workflow

1. Identify the requested documentation scope.
2. Inspect the relevant documentation before editing.
3. Identify which documents are authoritative for the affected topic.
4. Inspect the relevant source, tests, project files, CLI definitions, or artifacts needed to verify documented claims.
5. Compare documentation claims against actual implementation.
6. Classify mismatches as stale docs, implementation gaps, undocumented implementation behavior, or unclear evidence.
7. Update only the documents affected by the change or mismatch.
8. Preserve stable rule IDs unless the rule itself changes.
9. If a rule changes meaning, update references and explain the change.
10. Keep root files concise; move detailed guidance into `docs/` or `.ai/context/`.
11. Keep `.ai/context/*` current enough for future sessions.
12. Check cross-references, filenames, terminology, and duplicated statements.
13. Do not invent requirements, implementation progress, safety guarantees, or design decisions unsupported by the codebase or
	project context.

## Consistency Checks

Search for stale:

* paths;
* folder names;
* filenames;
* old documentation conventions;
* old project names;
* command names;
* CLI options;
* rule IDs;
* type names;
* namespace names;
* artifact names;
* status claims such as “implemented,” “complete,” “supported,” “guaranteed,” or “validated.”

Hyphenated documentation filenames are preferred where the repository already uses that convention.
Do not introduce mixed filename conventions without a reason.

Check that:

* `AGENTS.md`, `README.md`, `docs/`, and `.ai/context/` do not contradict each other;
* formal docs and agent context agree on current project state;
* safety and verification claims match actual implementation;
* implementation plans distinguish completed work from planned work;
* progress and handoff files do not present old blockers as current blockers;
* numbered rule catalogs remain internally consistent;
* links and referenced paths point to existing files where practical.

## Handling Code/Documentation Mismatches

If documentation and implementation disagree, choose the smallest truthful documentation update.

Use this guidance:

* If the code is correct and docs are stale, update the docs.
* If the docs describe intended future behavior and code does not yet implement it, mark the docs as planned, pending, or not
  yet implemented.
* If the code has behavior missing from docs, add concise documentation in the appropriate location.
* If the code appears wrong or incomplete, document the gap and recommend code review, architecture review, or refactor planning
  rather than changing code.
* If the evidence is uncertain, state the uncertainty and recommend the next verification step.

Do not “fix” code during documentation refresh unless explicitly asked.

## Rule and Requirement Handling

Preserve stable rule IDs unless the rule itself changes.

When rule meaning changes:

* update the rule text;
* update references to that rule;
* note whether the implementation currently satisfies the rule;
* distinguish accepted requirements from proposed requirements;
* avoid presenting future or aspirational rules as currently enforced.

If an implementation gap is discovered against a numbered rule, document it clearly as a gap, limitation,
or pending implementation item.

## Handoff, Decisions, and Progress

When updating `.ai/context/HANDOFF.md`, include:

* current project state;
* active goals;
* important architecture and safety context;
* files/modules that matter most right now;
* unresolved issues;
* recommended immediate next actions;
* warnings or pitfalls future sessions should know.

When updating `.ai/context/decisions.md`, record durable decisions only. For each important decision, include:

* decision summary;
* rationale;
* tradeoffs;
* alternatives considered, if relevant;
* implications for future development.

When updating `.ai/context/progress.md`, include:

* work completed during the current or recent session;
* current implementation status;
* important discoveries;
* implementation/documentation mismatches found;
* blockers or open questions;
* recommended next steps;
* files or modules currently in focus.

Progress should reflect current working state, not become a historical dump.

## Code Comments and XML Docs

Documentation refresh should not become a general code-commenting pass.

However, if documentation review reveals that nearby code comments or XML documentation are stale, incomplete,
or misleading, call that out.

Only update code comments or XML documentation if the user explicitly allowed documentation-adjacent code-comment changes.

When comments are updated, follow the repository coding standards:

* explain why, not the obvious what;
* preserve comments about non-obvious mechanics and architectural boundaries;
* keep comments short;
* remove or correct stale comments;
* do not add decorative or line-by-line narration.

## Verification

Documentation-only changes do not require a build unless source code or project files were changed.

Documentation-only changes do require a consistency pass.

Perform practical verification such as:

* checking that referenced files exist;
* searching for stale paths and old names;
* checking links and cross-references where practical;
* checking that documented commands, options, artifacts, and paths match the current source;
* comparing important safety, verification, workflow, and architecture claims against relevant code;
* noting any claims that could not be verified.

If source files or project files were unexpectedly changed, stop and report that source changes occurred.
Run the relevant build/test commands only if the user allowed source or project-file edits.

## Output

Summarize:

* documents changed;
* why they changed;
* implementation/documentation mismatches found;
* implementation gaps documented;
* implemented-but-undocumented behavior added to docs;
* consistency checks performed;
* rule IDs added, changed, deprecated, or marked as not yet implemented;
* source files inspected for correlation;
* verification performed;
* anything intentionally left unchanged;
* unresolved questions or recommended follow-up reviews.

If no documentation updates are needed, say so clearly and include any remaining verification gaps.
