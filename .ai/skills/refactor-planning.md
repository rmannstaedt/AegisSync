# Skill: Refactor Planning

Use this skill before making structural changes, moving responsibilities, splitting or consolidating classes,
changing abstraction boundaries, or altering dependency flow.

This skill is for diagnosis and planning. It should not edit code unless the user explicitly asks for
implementation after the plan.

For non-trivial refactors, multi-stage changes, safety-sensitive work, cross-layer changes, or work likely to
continue across sessions, this skill should automatically create or update a persistent implementation plan
under `.ai/implementation-plans/active/`. The persistent plan is the main automation artifact produced by this skill.

## Goal

Plan the smallest safe refactor that improves ownership, correctness, testability, clarity, maintainability,
or change safety without changing behavior unless explicitly requested.

The purpose is controlled structural debt reduction, not beautification.

A good refactor plan should make the next intended change safer, simpler, or more obvious.

A good persistent implementation plan should be detailed enough that Codex can execute it in later implementation
runs without relying on chat memory.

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
* do not reorganize source files;
* do not rename symbols;
* do not update formal documentation unless explicitly asked;
* do not run broad automated rewrites;
* produce a clear plan the user can approve, reject, or split into smaller prompts.

Creating or updating a file under `.ai/implementation-plans/active/` is allowed when this skill determines that
a persistent implementation plan is warranted. That file is the planning artifact produced by this skill, not a
source-code edit and not authoritative architecture documentation.

Only enter implementation mode if the user explicitly asks for the plan to be implemented.

## Automation Policy

Move toward automation without skipping safety gates.

When refactoring is justified and the work is non-trivial, cross-layer, safety-sensitive, multi-stage, or likely
to continue across sessions, automatically create or update a persistent implementation plan under:

`.ai/implementation-plans/active/`

Do not ask for a separate confirmation merely to create the plan file unless the requested planning scope is
ambiguous or creating the file would overwrite unrelated existing work.

The persistent implementation plan must include follow-on actions when warranted:

* include a `code-review` follow-on step for non-trivial, safety-sensitive, cross-layer, contract-sensitive,
  persistence/artifact, service/job, endpoint, verification, or UI-behavior changes;
* include a `documentation-refresh` follow-on step when implementation may change durable architecture, rules,
  public behavior, CLI behavior, UI behavior, safety guarantees, runtime topology, project structure, or important
  project state;
* include an `architecture-review` follow-on step when the refactor may change layer ownership, dependency direction,
  runtime topology, service boundaries, or major workflow ownership;
* include additional verification stages when build success alone is not enough.

The plan should be executable by Codex in later runs. Each stage should be suitable for one focused implementation
run and should include its own verification and stop criteria.

## Read First

Read the relevant subset of:

* `AGENTS.md`
* `README.md`
* `docs/PROJECT-GUIDE.md`
* relevant architecture, design, requirements, business-rule, safety-rule, quality-rule, UI, CLI, and implementation-plan documents
  under `docs/`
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
* existing active implementation plans under `.ai/implementation-plans/active/` when the task may overlap them

Do not read every document mechanically. Read what is relevant to the refactor question and state any important
scope limits.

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

Do not create a persistent implementation plan when refactoring is not justified unless the user explicitly asks for
an investigation or cleanup plan.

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
13. Decide whether a persistent implementation plan is warranted.
14. Create or update the persistent implementation plan when warranted.
15. Add follow-on `code-review`, `documentation-refresh`, and/or `architecture-review` stages when warranted.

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

Do not update documentation during planning unless explicitly asked, except for the persistent implementation plan
produced by this skill.

Recommend or include a `documentation-refresh` follow-on stage after implementation when architecture, durable decisions,
public behavior, CLI behavior, UI behavior, safety guarantees, runtime topology, or important project state changed.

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

If a stage changes public behavior, durable formats, safety guarantees, dependency direction, or runtime topology,
mark it as a review stop point before proceeding to later stages.

## Implementation Plan Requirements

The core output is the implementation plan.

It should be detailed in stages: one stage if the refactor is small enough to implement safely
in a single, focused run. Use multiple stages if that makes implementation, testing, review, or rollback safer.

Each stage should be sized for an effective implementation run: small enough to understand, implement, test,
review, and roll back independently.

For each implementation stage, include:

* stage type: implementation, verification, review, documentation, decision, or cleanup;
* goal;
* affected files/classes;
* concrete implementation steps;
* behavior that must remain unchanged;
* tests to add or update;
* verification commands or manual checks;
* risks;
* rollback point;
* stop/review criteria;
* documentation impact, if any;
* follow-on actions, if any.

Prefer stages that are independently buildable and testable.

Do not combine unrelated refactor goals into one stage merely because they touch nearby files.

If a stage is too large, split it into smaller stages before proposing implementation.

## Persistent Implementation Plans

For non-trivial refactors, multi-stage changes, safety-sensitive work, cross-layer changes, or work likely to continue
across sessions, create or update a persistent implementation plan under:

`.ai/implementation-plans/active/`

Use a dated, descriptive filename such as:

`YYYY-MM-DD-short-topic.md`

Creating or updating this plan file is allowed for non-trivial refactors because it is the planning artifact produced by
this skill. Do not change source code or formal documentation unless explicitly asked.

The plan should be detailed enough that a future Codex session can continue without relying on chat memory.

Persistent implementation plans must include:

* status: `Active`, `Completed`, `Superseded`, or `Abandoned`;
* created date;
* last updated date;
* owner/context;
* related docs;
* related skills;
* goal;
* non-goals;
* assumptions;
* current problem;
* desired end state;
* behavior-preserving boundary;
* risks;
* staged implementation plan;
* verification strategy;
* follow-on review and documentation stages;
* review stop points;
* open questions;
* completion log.

Before continuing work from an existing implementation plan, verify that its assumptions still match the current code,
tests, documentation, and git status. If the plan is stale, update it before using it or recommend moving it to
`.ai/implementation-plans/superseded/`.

When the work is completed, recommend moving the plan to:

`.ai/implementation-plans/completed/`

If the plan is abandoned or replaced, recommend moving it to:

`.ai/implementation-plans/superseded/`

Do not treat implementation plans as authoritative architecture. They are execution guidance.

If implementation changes durable architecture, rules, public behavior, safety guarantees, runtime topology, or project
state, the implementation plan should include a `documentation-refresh` stage or follow-up step.

If the implementation involves non-trivial, safety-sensitive, cross-layer, contract-sensitive, persistence/artifact,
service/job, endpoint, verification, or UI-behavior changes, the implementation plan should include a `code-review`
stage or follow-up step.

If implementation may change ownership, dependency direction, runtime topology, or major workflow boundaries, the
implementation plan should include an `architecture-review` stage or follow-up step.

When writing, modifying or moving implementation plans, make sure they surface in Visual Studio in the proper context
and are easily accessible to the user during implementation.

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
7. Implementation plan, divided into one or more stages.
8. For each stage:
   * stage type;
   * goal;
   * affected files/classes;
   * concrete implementation steps;
   * expected behavior-preserving outcome;
   * tests to add or update;
   * verification command or manual check;
   * risks;
   * rollback point;
   * stop/review criteria;
   * documentation impact;
   * follow-on actions.
9. Smallest safe first step.
10. Alternatives considered.
11. Risks and rollback points.
12. Overall verification strategy.
13. Overall documentation impact.
14. Decisions needed from the user, if any.
15. Whether a persistent implementation plan was created, updated, completed, superseded, or not warranted.
16. Follow-on `code-review`, `documentation-refresh`, or `architecture-review` stages included or intentionally omitted.

If refactoring is not justified, say so clearly and recommend the smaller appropriate action.

Do not edit code during planning unless explicitly asked.
