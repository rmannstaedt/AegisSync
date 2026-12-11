---
name: refactor-planning
description: "Evaluate and plan behavior-preserving structural changes before editing: moving responsibilities, splitting or consolidating classes, changing abstractions, altering dependency flow, or reducing design drift. Creates persistent plans when warranted."
---

# Refactor Planning

Use this skill before making structural changes, moving responsibilities, splitting or consolidating classes, changing abstraction boundaries, altering dependency flow, reorganizing projects, or reducing design drift.

This skill is for diagnosis and planning. It should not edit source code unless the user explicitly asks for implementation after the plan.

For non-trivial refactors, multi-stage changes, safety-sensitive work, cross-layer changes, UI behavior changes, database/persistence changes, or work likely to continue across sessions, create or update a persistent implementation plan under `.agents/implementation-plans/active/`.

## Goal

Plan the smallest safe refactor that improves ownership, correctness, testability, readability, maintainability, efficiency where relevant, or change safety without changing behavior unless explicitly requested.

The purpose is controlled structural debt reduction, not beautification. A good refactor plan should make the next intended change safer, simpler, or more obvious.

## When To Use

Use this skill when:

- a code review or architecture review found structural drift;
- a class, service, ViewModel, repository, controller, handler, worker, job, adapter, module, or project has unclear responsibility;
- a bug is persistent, recurring, or difficult to fix locally;
- adding a feature requires changes in too many unrelated places;
- logic is duplicated across layers, services, handlers, validators, projectors, UI code, database code, or adapters;
- ownership is unclear between Domain/Core, Application, Infrastructure, Presentation, CLI, service, worker, job, endpoint, database, or adapter code;
- a contract or abstraction is too weak, broad, misleading, or placed in the wrong layer;
- a workflow is hard to test because orchestration and details are tangled;
- design is over-fragmented into many tiny, overlapping classes;
- several classes always change together and may represent one missing cohesive concept;
- a class has become too broad and needs responsibility extraction;
- inheritance, composition, interfaces, or dependency inversion need reconsideration;
- the obvious place to add new behavior feels wrong;
- changing the code feels unusually risky because side effects are unclear.

Do not refactor merely because code is imperfect, long, unfamiliar, inelegant, or not shaped like a preferred pattern.

## Planning Mode

Default to planning only.

In planning mode:

- do not edit source code;
- do not reorganize source files;
- do not rename symbols;
- do not update formal documentation unless explicitly asked;
- do not run broad automated rewrites;
- produce a clear plan the user can approve, reject, split, or execute later.

Creating or updating a plan file under `.agents/implementation-plans/active/` is allowed when a persistent plan is warranted. That file is a planning artifact, not source code and not authoritative architecture documentation.

Only enter implementation mode if the user explicitly asks for the plan to be implemented.

## Automation Policy

Move toward automation without skipping safety gates.

When refactoring is justified and the work is non-trivial, cross-layer, safety-sensitive, multi-stage, or likely to continue across sessions, automatically create or update a persistent implementation plan under `.agents/implementation-plans/active/`. Do not ask for a separate confirmation merely to create the plan file unless the requested planning scope is ambiguous or creating the file would overwrite unrelated existing work.

The persistent implementation plan is the main automation artifact produced by this skill. It should be executable by Codex in later runs without relying on chat memory. Each stage should be suitable for one focused implementation run and include verification and stop criteria.

Include follow-on actions when warranted:

- `code-review` for non-trivial, safety-sensitive, cross-layer, contract-sensitive, persistence/artifact, service/job, endpoint, verification, or UI-behavior changes;
- `documentation-refresh` when implementation may change durable architecture, rules, public behavior, CLI behavior, UI behavior, safety guarantees, runtime topology, project structure, or important project state;
- `architecture-review` when the refactor may change layer ownership, dependency direction, runtime topology, service boundaries, or major workflow ownership;
- `ui-review` when user-facing UI behavior, accessibility, command state, progress, layout, or WPF/MVVM behavior may change;
- additional verification stages when build success alone is not enough.

## Project Companion References

If `references/project-guidance.md` exists, read it when its Applicability section matches the current repository or task. Treat it as project-specific routing that augments this skill. Do not apply project-specific companion guidance to unrelated repositories.

## Read First

Read the relevant subset of:

- `AGENTS.md`;
- `README.md`;
- `.agents/project-profile.md`, if present;
- `references/project-guidance.md`, if present and applicable;
- relevant architecture, design, requirements, business-rule, safety-rule, quality-rule, UI, CLI, and implementation-plan documents under `docs/`;
- relevant numbered rule catalogs under `docs/`;
- relevant project context under `.agents/context/`, if present;
- relevant project standards under `.agents/standards/`, if present;
- the plan's verification strategy when tests or verification are involved;
- relevant source and test files;
- current git status and diff when available;
- existing active implementation plans under `.agents/implementation-plans/active/` when work may overlap.

If a referenced `.agents/` file does not exist, do not block. Use the repository docs and existing project-equivalent standards. Do not read every document mechanically; read what is relevant to the refactor question and state scope limits.

## First Question: Is Refactoring Justified?

Refactoring is justified when it will likely improve one or more of:

- correctness or safety;
- ownership clarity;
- testability;
- readability and maintainability;
- performance or resource predictability for realistic workloads;
- change safety;
- reduction of duplicated rules;
- clarity of contracts;
- alignment with accepted architecture;
- ability to implement the next known feature safely.

Refactoring is not justified when:

- the issue is merely stylistic;
- the benefit is speculative;
- the change would add more abstraction than clarity;
- the risk is larger than expected gain;
- a small local bug fix would solve the problem;
- current design is acceptable and only needs tests or docs;
- the proposed refactor would change behavior unnecessarily.

If refactoring is not justified, say so and recommend a normal bug fix, local cleanup, additional investigation, code review, architecture review, documentation refresh, or no action.

Do not create a persistent plan when refactoring is not justified unless the user explicitly asks for an investigation or cleanup plan.

## Planning Principles

Plan refactors that are:

- behavior-preserving unless behavior change is explicitly requested;
- small enough to review;
- reversible where possible;
- buildable and testable in stages;
- aligned with accepted architecture;
- explicit about ownership and boundaries;
- focused on the known problem rather than general redesign;
- safe for current users and existing data/artifacts;
- clear about what must not change.

Prefer incremental migration over large rewrites. Prefer consolidation when many tiny classes represent one concept. Prefer extraction when one class owns unrelated responsibilities. Prefer composition when behavior varies by collaborator or policy. Prefer inheritance only for a real stable "is-a" relationship. Prefer interfaces when they express a meaningful role, boundary, substitution point, or policy/detail separation.

Avoid speculative abstractions. Avoid replacing one unclear structure with a more elaborate unclear structure.

## Responsibility and Ownership Analysis

State:

- what responsibility is misplaced, duplicated, fragmented, or overloaded;
- which layer/component should own it;
- which layer/component currently owns it;
- which callers depend on current behavior;
- which contracts need to change;
- which tests protect behavior;
- which user-visible behavior must remain unchanged.

Classify the target owner when useful: Domain/Core rule, Application policy, Infrastructure detail, Presentation/UI behavior, CLI parsing, service/worker/job orchestration, transport/IPC, database/persistence, artifact/reporting, or diagnostic concern.

## Refactor Shape Checks

Consider these shapes:

- extract cohesive responsibility from a broad class;
- consolidate over-fragmented miniature classes into a coherent component;
- move policy from Infrastructure/UI/CLI/endpoint/host code into Application;
- move technical detail from Application/Core into Infrastructure;
- split orchestration from execution;
- split planning from execution;
- split validation from mutation;
- split calculation from persistence/side effects;
- clarify a weak contract or result model;
- introduce a narrow interface at the owning layer;
- remove a ceremonial interface or abstraction;
- replace duplicated conditionals with a shared policy object, strategy, or domain method;
- replace boolean mode flags with separate methods, options, strategy, or workflow model;
- introduce an adapter around framework, OS, database, network, or external-process concerns;
- move UI mechanics out of business/application logic;
- move backend execution out of Presentation/ViewModels;
- improve DI registration or lifetime boundaries;
- add characterization tests before changing structure.

Do not assume extraction is always better than consolidation. Do not assume more interfaces means better design.

## Behavior-Preserving Boundary

Define before proposing steps:

- observable behavior that must remain unchanged;
- public APIs, CLI behavior, UI behavior, or integration behavior that must remain compatible;
- file formats, artifacts, logs, reports, schemas, migrations, and data behavior that must remain compatible;
- error handling and failure reporting that must remain equivalent;
- performance/resource characteristics that must not regress for realistic workloads;
- tests or scenarios that should pass before and after;
- behavior intentionally allowed to change.

If required behavior is unclear, ask or mark uncertainty before planning risky changes.

## Planning Steps

1. State the current responsibility or structure problem.
2. Decide whether refactoring is justified.
3. Identify the correct owner, layer, or component boundary.
4. List affected files, classes, interfaces, tests, docs, registrations, schemas, commands, and plans.
5. Define the intended behavior-preserving boundary.
6. Identify the smallest safe first step.
7. Propose incremental stages, each buildable and testable where possible.
8. Identify characterization tests needed before structural change.
9. Identify tests to add or update during the refactor.
10. Identify documentation or agent-context updates needed after implementation.
11. Call out risks, rollback points, and review stop points.
12. Identify decisions needed from the user.
13. Decide whether a persistent implementation plan is warranted.
14. Create or update the persistent implementation plan when warranted.
15. Add follow-on `code-review`, `documentation-refresh`, `architecture-review`, and/or `ui-review` stages when warranted.

## Persistent Implementation Plans

For non-trivial refactors, multi-stage changes, safety-sensitive work, cross-layer changes, or work likely to continue across sessions, create or update a plan under `.agents/implementation-plans/active/`.

Use a dated, descriptive filename such as `YYYY-MM-DD-short-topic.md`.

Persistent plans must include:

- status: `Active`, `Completed`, `Superseded`, or `Abandoned`;
- created date and last updated date;
- owner/context;
- related docs and skills;
- goal and non-goals;
- assumptions;
- current problem;
- desired end state;
- behavior-preserving boundary;
- risks;
- staged implementation plan;
- verification strategy;
- follow-on review and documentation stages;
- review stop points;
- open questions;
- final user test instructions;
- completion log.

Use the project-approved implementation-plan template when available.

Before continuing work from an existing implementation plan, verify that its assumptions still match current code, tests, documentation, and git status. If the plan is stale, update it before using it or recommend moving it to `.agents/implementation-plans/superseded/`.

When work is completed, recommend moving the plan to `.agents/implementation-plans/completed/`. If the plan is abandoned or replaced, recommend moving it to `.agents/implementation-plans/superseded/`.

Do not treat implementation plans as authoritative architecture. They are execution guidance.

If implementation changes durable architecture, rules, public behavior, safety guarantees, runtime topology, or project state, include a `documentation-refresh` stage or follow-up.

If implementation involves non-trivial, safety-sensitive, cross-layer, contract-sensitive, persistence/artifact, service/job, endpoint, verification, or UI-behavior changes, include a `code-review` stage or follow-up.

If implementation may change ownership, dependency direction, runtime topology, or major workflow boundaries, include an `architecture-review` stage or follow-up.

When creating or moving implementation plans, update repository bookkeeping if the project companion or existing repository structure tracks plan files in solution files, manifests, project metadata, or docs indexes. Verify the matching entry and use `git status --short --untracked-files=all` to confirm the plan path is intentional.

## Verification Planning

For each meaningful step, identify verification:

- existing tests that should remain green;
- characterization tests needed before structural change;
- unit tests for moved/extracted/consolidated logic;
- integration/scenario tests for workflows crossing layers;
- UI or manual checks where automated tests are impractical;
- build commands;
- focused test filters;
- static analysis, nullable warnings, formatting, migration checks, or compiler warnings when useful.

Do not claim a refactor is safe only because it compiles. For safety, security, persistence, artifact, service/job, endpoint, database, migration, verification, or UI changes, identify behavioral tests or scenario checks.

## Documentation Impact

Identify documentation that may need refresh after implementation:

- `README.md`;
- `AGENTS.md`;
- `.agents/project-profile.md`, if present;
- formal docs under `docs/`;
- `.agents/context/architecture.md`;
- `.agents/context/decisions.md`;
- `.agents/context/progress.md`;
- `.agents/context/HANDOFF.md`;
- relevant `.agents/standards/*` if project rules changed.

Do not update docs during planning unless explicitly asked, except for the persistent plan produced by this skill.

## Risk and Rollback Planning

For each plan, call out:

- highest-risk step;
- likely regression points;
- data/artifact/schema compatibility risks;
- runtime topology or DI risks;
- user-visible behavior risks;
- tests that catch regressions;
- rollback strategy;
- good commit boundaries;
- stop points where the user should review before continuing.

Prefer plans where each step can be committed or reverted independently.

If a stage changes public behavior, durable formats, safety guarantees, dependency direction, or runtime topology, mark it as a review stop point before proceeding to later stages.

## Output Format

Provide:

1. Refactor verdict: justified, not justified, or needs investigation first.
2. Current problem.
3. Why the structure causes friction.
4. Correct ownership/layer/component target.
5. Affected files, classes, interfaces, tests, docs, registrations, schemas, or commands.
6. Behavior-preserving boundary.
7. Implementation plan divided into stages.
8. For each stage: type, goal, affected files/classes, concrete steps, expected behavior-preserving outcome, tests, verification, risks, rollback point, stop/review criteria, documentation impact, and follow-on actions.
9. Smallest safe first step.
10. Alternatives considered.
11. Risks and rollback points.
12. Overall verification strategy.
13. Overall documentation impact.
14. Decisions needed from the user, if any.
15. Whether a persistent implementation plan was created, updated, completed, superseded, or not warranted.
16. Follow-on `code-review`, `documentation-refresh`, `architecture-review`, or `ui-review` stages included or intentionally omitted.

If refactoring is not justified, say so and recommend the smaller appropriate action.
