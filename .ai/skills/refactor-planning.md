# Skill: Refactor Planning

Use this skill before making structural changes, moving responsibilities, splitting or consolidating classes,
changing abstraction boundaries, or altering dependency flow.

This skill is for diagnosis and planning. It should not edit code unless the user explicitly asks for implementation
after the plan.

## Goal

Plan the smallest safe refactor that improves ownership, correctness, testability, clarity, maintainability,
or change safety without changing behavior unless explicitly requested.

The purpose is controlled structural debt reduction, not beautification.

A good refactor plan should make the next intended change safer, simpler, or more obvious.

## When to Use

Use this skill when:

* a code review or architecture review found structural drift;
* a class, service, ViewModel, repository, handler, job, adapter, or module has unclear responsibility;
* a bug is persistent, recurring, or difficult to fix locally;
* adding a feature requires changes in too many unrelated places;
* logic is duplicated across layers, services, handlers, validators, projectors, or UI code;
* ownership is unclear between Domain, Application, Infrastructure, Presentation, CLI, service, job, endpoint, or adapter code;
* a contract or abstraction is too weak, too broad, misleading, or placed in the wrong layer;
* a workflow has become hard to test because orchestration and implementation details are tangled;
* a design has become over-fragmented into many tiny, overlapping classes;
* several classes always change together and may represent one missing cohesive concept;
* a class has become too broad and needs responsibility extraction;
* a class hierarchy, strategy family, or shared abstraction may be needed to express repeated structure;
* inheritance, composition, interfaces, or dependency inversion need to be reconsidered;
* the obvious place to add new behavior feels wrong;
* changing the code feels unusually risky because side effects are unclear.

Do not refactor merely because code is imperfect, long, unfamiliar, or inelegant.

Do not refactor to satisfy a pattern unless the pattern solves a real ownership, correctness, testability,
or change-safety problem.

## Refactor Planning Mode

By default, this skill plans only.

In planning mode:

* do not edit source code;
* do not reorganize files;
* do not rename symbols;
* do not update documentation;
* do not run broad automated rewrites;
* produce a clear plan the user can approve, reject, or split into smaller prompts.

Only enter implementation mode if the user explicitly asks for the plan to be implemented.

## Read First

Read the relevant subset of:

* `AGENTS.md`
* `README.md`
* `docs/PROJECT-GUIDE.md`
* relevant architecture, design, requirements, business-rule, safety-rule, quality-rule, UI, CLI, and implementation-plan documents under `docs/`
* relevant numbered rule catalogs under `docs/`
* `.ai/context/architecture.md`
* `.ai/context/decisions.md`
* `.ai/context/progress.md`
* `.ai/standards/architecture-principles.md`
* `.ai/standards/coding-standards.md`
* `.ai/standards/service-and-job-design.md` when service, job, endpoint, or background-processing code is involved
* `.ai/standards/persistence-and-artifacts.md` when persistence, file artifacts, manifests, logs, or durable outputs are involved
* `.ai/standards/ui-mechanics.md` when Presentation, WPF, commands, state, or ViewModels are involved
* relevant source and test files
* current git diff/status when available

Do not read every document mechanically. Read what is relevant to the refactor question and state any important scope limits.

## First Question: Is Refactoring Justified?

Before planning changes, decide whether refactoring is actually justified.

Refactoring is justified when it will likely improve one or more of:

* correctness;
* safety;
* ownership clarity;
* testability;
* maintainability;
* change safety;
* reduction of duplicated rules;
* clarity of contracts;
* alignment with accepted architecture;
* ability to implement the next known feature safely.

Refactoring is not justified when:

* the code is merely stylistically imperfect;
* the benefit is speculative;
* the change would add more abstraction than clarity;
* the risk is larger than the expected gain;
* a small local bug fix would solve the problem;
* the current design is acceptable and only needs tests or documentation;
* the proposed refactor would change behavior unnecessarily.

If refactoring is not justified, say so clearly and recommend one of:

* a normal bug fix;
* a small local cleanup;
* additional investigation;
* code review;
* architecture review;
* documentation refresh;
* no action.

## Planning Principles

Plan refactors that are:

* behavior-preserving unless behavior change is explicitly requested;
* small enough to review;
* reversible where possible;
* buildable and testable in stages;
* aligned with accepted architecture;
* explicit about ownership and boundaries;
* focused on the known problem rather than general redesign;
* safe for current users and existing data;
* clear about what must not change.

Prefer incremental migration over large rewrites.

Prefer consolidation when many tiny classes represent one concept.

Prefer extraction when one class owns multiple unrelated responsibilities.

Prefer composition when behavior varies by collaborator or policy.

Prefer inheritance only when there is a real shared “is-a” relationship and stable common lifecycle/semantics.

Prefer interfaces when they express a meaningful role, dependency boundary, substitution point, or policy/detail separation.

Avoid speculative abstractions.

Avoid replacing one unclear structure with another more elaborate unclear structure.

## Responsibility and Ownership Analysis

State the current responsibility problem.

Identify:

* what responsibility is misplaced, duplicated, fragmented, or overloaded;
* which layer or component should own it;
* which layer or component currently owns it;
* which callers depend on the current behavior;
* which contracts would need to change;
* which tests currently protect the behavior;
* which user-visible behavior must remain unchanged.

Classify the ownership target when useful:

* Domain rule;
* Application policy;
* Infrastructure implementation detail;
* Presentation/UI behavior;
* CLI parsing or translation concern;
* service/job orchestration concern;
* endpoint/transport concern;
* persistence/artifact concern;
* reporting/diagnostic concern.

## Refactor Shape Checks

Consider what kind of refactor is needed.

Possible refactor shapes include:

* extract cohesive responsibility from a broad class;
* consolidate over-fragmented miniature classes into a coherent component;
* move policy from Infrastructure, UI, CLI, or endpoint code into Application;
* move technical implementation detail from Application or Domain into Infrastructure;
* split orchestration from execution;
* split planning from execution;
* split validation from mutation;
* split calculation from persistence or side effects;
* clarify a weak contract or result model;
* introduce a narrow interface at the owning layer;
* remove a ceremonial interface or abstraction;
* replace duplicated conditionals with a shared policy object, strategy, or domain method;
* replace boolean mode flags with separate methods, options, strategy, or workflow model;
* introduce a small adapter around framework or infrastructure concerns;
* move UI mechanics out of business/application logic;
* move backend execution out of Presentation/ViewModels;
* improve dependency-injection registration or lifetime boundaries;
* add characterization tests before changing structure.

Do not assume extraction is always better than consolidation.

Do not assume composition is always better than inheritance.

Do not assume more interfaces means better design.

Choose the refactor shape that best restores clear ownership and safe change.

## Behavior-Preserving Boundary

Define the behavior-preserving boundary before proposing steps.

Specify:

* observable behavior that must remain unchanged;
* public APIs or CLI behavior that must remain compatible;
* file formats, artifacts, manifests, logs, or reports that must remain compatible;
* persistence schema or data behavior that must remain compatible;
* UI behavior that must remain unchanged;
* error handling and failure reporting that must remain equivalent;
* tests or scenarios that should pass before and after;
* any behavior that is intentionally allowed to change.

If the required behavior is unclear, ask or mark the uncertainty before planning risky changes.

## Planning Steps

1. State the current responsibility or structure problem.
2. Decide whether refactoring is justified.
3. Identify the correct owner, layer, or component boundary.
4. List affected files, classes, interfaces, tests, docs, and registrations.
5. Define the intended behavior-preserving boundary.
6. Identify the smallest safe first step.
7. Propose incremental steps, each buildable/testable where possible.
8. Identify characterization tests needed before structural change.
9. Identify tests to add or update during the refactor.
10. Identify documentation or agent-context updates needed after the refactor.
11. Call out risks, rollback points, and stop points.
12. Identify any decisions needed from the user.

## Test and Verification Planning

For each meaningful step, identify verification.

Consider:

* existing tests that should remain green;
* characterization tests needed before changing structure;
* unit tests for moved/extracted/consolidated logic;
* integration tests for workflows crossing layers;
* UI or manual checks where automated tests are impractical;
* build commands;
* focused test filters;
* static analysis, analyzers, nullable warnings, code-style checks, or compiler warnings.

Do not claim a refactor is safe only because it compiles.

For safety, verification, persistence, artifacts, service/job, or endpoint changes, identify behavioral tests or scenario checks.

## Documentation Impact

Identify documentation that may need refresh after implementation.

Consider:

* `README.md`
* `AGENTS.md`
* `docs/PROJECT-GUIDE.md`
* architecture/design documents under `docs/`
* requirements, rules, safety, quality, CLI, UI, or implementation-plan documents under `docs/`
* `.ai/context/architecture.md`
* `.ai/context/decisions.md`
* `.ai/context/progress.md`
* relevant `.ai/standards/*`

Do not update documentation during planning unless explicitly asked.

Recommend `documentation-refresh` after implementation when architecture, durable decisions, public behavior,
CLI behavior, safety guarantees, or important project state changed.

## Risk and Rollback Planning

For each plan, call out:

* highest-risk step;
* likely regression points;
* data or artifact compatibility risks;
* runtime topology or dependency-injection risks;
* user-visible behavior risks;
* tests that would catch regressions;
* rollback strategy;
* good commit boundaries;
* stop points where the user should review before continuing.

Prefer plans where each step can be committed or reverted independently.

## Output Format

Provide:

1. Refactor verdict:

   * justified;
   * not justified;
   * needs more investigation first.
2. Current problem.
3. Why the current structure is causing friction.
4. Correct ownership/layer/component target.
5. Affected files, classes, interfaces, tests, docs, and registrations.
6. Behavior-preserving boundary.
7. Recommended plan.
8. Smallest safe first step.
9. Alternatives considered.
10. Risks and rollback points.
11. Verification strategy.
12. Documentation impact.
13. Decisions needed from the user, if any.

If refactoring is not justified, say so clearly and recommend the smaller appropriate action.

Do not edit code during planning unless explicitly asked.
