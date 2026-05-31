# Skill: Architecture Review

Use this skill to review architecture, layering, ownership, runtime topology, dependency direction, design drift,
maintainability, and long-term change safety.

This skill is diagnostic. It should identify architectural strengths, risks, drift, unclear ownership,
and recommended next steps.

Do not edit code or rewrite architecture unless the user explicitly asks for implementation work.

## Purpose

The goal is to determine whether the system architecture remains understandable, coherent, safe, testable, and changeable.

This skill should answer questions such as:

* Does each layer own the right responsibilities?
* Are dependency directions still valid?
* Is business or workflow policy leaking into the wrong layer?
* Are infrastructure details leaking upward?
* Is UI code coordinating backend execution?
* Are services, repositories, ViewModels, jobs, and adapters accumulating unrelated responsibilities?
* Are runtime roles and boundaries clear?
* Are safety and verification guarantees owned by the right parts of the system?
* Are abstractions helping or obscuring the design?
* Has design drift accumulated enough to justify refactor planning?
* Does the documented architecture still match the actual code?

This skill is not a normal bug-finding pass. Use `code-review` for concrete bugs, contract flaws, unsafe implementations,
local SOLID/design issues, and test gaps. Use this skill when the concern is architectural shape, ownership, boundaries,
topology, workflow design, or design drift.

## When to Use

Use this skill:

* after a major feature has been added;
* after several smaller changes may have caused design drift;
* before implementing a feature that touches multiple layers, services, runtimes, or subsystems;
* when ownership is unclear between Domain, Application, Infrastructure, Presentation, CLI, services, jobs, adapters, or endpoints;
* when a ViewModel, service, repository, job, controller, handler, projector, adapter, or code-behind file is becoming large or
  difficult to reason about;
* when business logic may be leaking into UI, infrastructure, persistence, or transport code;
* when infrastructure or framework concerns may be leaking into Domain or Application code;
* when runtime topology or deployment boundaries may be unclear;
* when safety, verification, finalization, retry, resume, or cancellation behavior crosses multiple components;
* when a code review identifies structural friction larger than a local code issue;
* before running the `refactor-planning` skill for a broad structural change.

Do not use this skill for every small edit. For small local changes, use `code-review` or normal verification instead.

## Review Mode

By default, this skill is review-only.

In review mode:

* do not edit source code;
* do not silently update documentation;
* do not reorganize files;
* do not propose a large rewrite as the first answer;
* identify architectural findings clearly enough that the user can decide what to do next;
* prefer small, staged corrections where correction is justified.

Only enter implementation mode if the user explicitly asks for changes after the review.

## Read First

Read the relevant subset of:

* `README.md`
* `AGENTS.md`
* `docs/PROJECT-GUIDE.md`
* relevant architecture, design, requirements, business-rule, safety-rule, quality-rule, UI, CLI, and implementation-plan documents
  under `docs/`
* relevant numbered rule catalogs under `docs/`
* `.ai/context/architecture.md`
* `.ai/context/decisions.md`
* `.ai/context/progress.md`
* `.ai/standards/architecture-principles.md`
* `.ai/standards/coding-standards.md` when coding standards affect structural design
* `.ai/standards/service-and-job-design.md` when service, job, endpoint, or background-processing architecture is involved
* `.ai/standards/persistence-and-artifacts.md` when persistence, file artifacts, manifests, logs, or durable outputs are involved
* `.ai/standards/ui-mechanics.md` when Presentation, WPF, commands, view state, or ViewModels are involved
* relevant source and test files
* current git diff/status when available

Do not read every document mechanically. Read what is relevant to the architecture question and state any important scope limits.

## Review Scope

Default to reviewing the architectural impact of the current change or the user’s stated concern.

If the user asks for a general architecture review, inspect the whole solution at a high level first,
then follow high-risk paths in depth.

Use the current diff, recent changes, or stated concern as the entry point, but do not treat changed files as the
full boundary. Architectural drift often appears in callers, registrations, tests, runtime wiring, or adjacent services
that were not directly edited.

Inspect relevant:

* solution and project structure;
* project references and dependency direction;
* namespaces and folder organization;
* dependency-injection registration;
* public interfaces and major abstractions;
* Domain/Application/Infrastructure/Presentation boundaries;
* CLI, service, job, endpoint, adapter, repository, and UI entry points;
* runtime topology and communication boundaries;
* workflow orchestration;
* persistence and artifact boundaries;
* verification/finalization paths;
* tests around architectural seams;
* documentation when it claims architectural guarantees.

For large solutions, prefer depth on high-risk architectural paths over shallow commentary on every file.
If one pass is not enough, divide the review into explicit passes such as layering, runtime topology, workflow ownership,
persistence/artifacts, UI boundaries, and testability.

## Core Architecture Checks

Check whether:

* the intended architecture is still visible in the codebase;
* project and namespace boundaries reflect real ownership;
* dependency direction is valid and intentional;
* Domain remains free of infrastructure, UI, framework, persistence, serialization, transport, and runtime-hosting concerns;
* Application owns use-case orchestration, workflow policy, validation coordination, and business/application decisions;
* Infrastructure implements technical details without owning business or workflow policy;
* Presentation owns UI state, user interaction, commands, display concerns, and view mechanics, but not backend execution;
* CLI entry points translate user intent into application calls without becoming workflow policy owners;
* repositories remain persistence-focused and do not become application workflow coordinators;
* services remain cohesive and do not become broad “manager” objects;
* ViewModels do not accumulate application, persistence, infrastructure, or backend execution responsibilities;
* code-behind remains limited to framework-specific mechanics where applicable;
* validators, projectors, planners, executors, reporters, repositories, adapters, and endpoints have distinct responsibilities;
* abstractions make ownership, boundaries, or substitution clearer rather than hiding important guarantees;
* interfaces are placed in the layer that owns the policy or abstraction, not merely near one implementation;
* dependency inversion is used to protect policy from details, not to add ceremony;
* composition roots and dependency injection setup reflect the intended architecture;
* cross-cutting concerns such as logging, clocks, configuration, telemetry, retry, and cancellation are handled consistently;
* tests exercise important architectural seams rather than requiring fragile end-to-end coverage for every policy.
* decomposition creates coherent components rather than a proliferation of overlapping miniature services;
* runtime topology and communication boundaries are explicit, intentional, and safe, including which components may call, command,
  observe, or mutate which other components;

## Ownership and Policy Checks

Check where decisions are made.

For each important workflow or rule, identify the owner:

* Domain rule;
* Application policy;
* Infrastructure implementation detail;
* Presentation/UI behavior;
* CLI parsing/translation concern;
* runtime-hosting concern;
* persistence/artifact concern;
* endpoint/transport concern.

Report unclear or misplaced ownership.

Examples of architectural drift include:

* Infrastructure deciding sync policy, validation policy, business rules, or workflow outcome;
* UI code invoking low-level backend operations directly;
* Domain models depending on storage, serialization, UI, logging, or runtime services;
* repositories performing orchestration instead of persistence;
* application services accumulating unrelated workflows;
* ViewModels coordinating backend execution instead of calling application services;
* CLI handlers duplicating application workflow logic;
* tests needing excessive setup because responsibilities are poorly separated;
* repeated rule logic appearing in multiple layers.

## Runtime Topology Checks

When the system has multiple processes, machines, services, endpoints, or runtime roles, check whether the topology
remains explicit and safe.

Check whether:

* runtime roles are clearly named and documented;
* each runtime role has a clear responsibility;
* communication direction is intentional;
* trust boundaries are explicit;
* endpoint responsibilities are limited and safe;
* remote execution boundaries are respected;
* allowlists or capability boundaries are enforced where required;
* runtime state is not split ambiguously across roles;
* failure, retry, resume, and cancellation semantics are defined at the right layer;
* durable artifacts truthfully represent what happened across runtime boundaries;
* UI/control-surface responsibilities are separated from backend execution responsibilities.

When reviewing file-sensitive, content-sensitive, security-sensitive, remote-execution, sync, backup, restore, migration,
or verification systems, check the topology lens:

* UI or control-surface role;
* coordinator, planner, or master/controller role;
* endpoint, worker, or execution role;
* staged workflow;
* plan-before-execution model;
* allowlists or capability boundaries;
* no arbitrary remote execution unless explicitly intended and safely constrained;
* verification/finalization safety;
* durable reporting of partial failures.

## Workflow and Safety Checks

For systems with staged, durable, or safety-sensitive workflows, check whether:

* workflow stages are explicit;
* planning, execution, verification, finalization, and reporting remain distinct where they need to be;
* no component can skip required safety stages;
* verification success cannot be reported without sufficient proof;
* finalization cannot happen before required checks complete;
* partial failure is represented truthfully;
* cancellation and interruption leave the system in a recoverable and honest state;
* retry and resume behavior is owned by the correct layer;
* safety rules are enforced by code, not only documented;
* destructive actions require the intended authorization or confirmation;
* durable artifacts reflect actual outcomes rather than desired outcomes.

## SOLID and Structural Drift Checks

This skill may report SOLID and local design concerns when they reveal architectural pressure.

Check whether:

* classes or services have accumulated multiple architectural responsibilities;
* constructor dependencies suggest mixed ownership across layers;
* broad abstractions hide important architectural guarantees;
* inheritance or base classes obscure ownership or lifecycle;
* shared helpers erase domain meaning;
* adapters, repositories, services, jobs, and ViewModels remain cohesive;
* dependency inversion protects policy from details;
* abstractions are stable enough to justify their existence;
* concrete implementation details are not leaking across boundaries;
* local structural issues are symptoms of a larger architectural problem.

If the issue is local and code-level, recommend `code-review`. If the issue requires structural change,
recommend `refactor-planning`.

## Over-Fragmentation and False Decomposition Checks

SOLID design should improve clarity, cohesion, substitutability, and change safety. It should not create
a maze of tiny, overlapping classes whose boundaries are technically separated but conceptually unclear.

Check whether:

* the design has been split into many small classes that are not independently meaningful;
* several classes have nearly identical responsibilities, names, inputs, outputs, or lifecycle;
* responsibilities are fragmented across many objects in a way that makes the actual workflow harder to understand;
* abstractions exist because of a pattern rather than because there is a real policy boundary, substitution need, dependency boundary,
  or test seam;
* interfaces have only one implementation and add no clear ownership, boundary, or stability benefit;
* multiple miniature services always change together, are always used together, or cannot be understood independently;
* a concept that should be cohesive has been scattered across validators, handlers, mappers, factories, coordinators, strategies,
  and helpers without a clear architectural reason;
* orchestration code has become complex mainly because it must stitch together too many tiny collaborators;
* the class graph is deeper or wider than the domain problem justifies;
* responsibility boundaries are numerous but blurry;
* inheritance, composition, strategies, or service extraction are being used mechanically rather than to express real domain or
  architectural structure;
* a simpler class hierarchy, cohesive service, discriminated workflow model, strategy family, or bounded component would express
  the design more clearly;
* the design optimizes for isolated unit testing at the cost of conceptual integrity;
* code navigation requires following many trivial indirections before reaching meaningful behavior;
* “single responsibility” has been interpreted as “one tiny operation per class” rather than “one coherent reason to change.”

Report over-fragmentation when the current class structure makes the system harder to understand, harder to change safely,
harder to test meaningfully, or more likely to drift.

Do not recommend merging classes merely because they are small. Small classes are acceptable when they have clear names,
stable responsibilities, useful substitution points, independent tests, or meaningful architectural boundaries.

When reporting false decomposition, identify the underlying concept that appears to have been split apart and suggest
the smallest safe consolidation or refactor-planning step.

## Documentation and Code Correlation

Do not assume the architecture documentation is automatically correct.

Compare the documented architecture against the current code when practical.

Classify mismatches as:

* documentation is stale;
* code has drifted from accepted architecture;
* implementation is partial;
* architecture decision is unclear;
* planned architecture has not yet been implemented;
* code implements behavior that is not documented.

If documentation claims architectural guarantees that the code does not enforce, report that clearly.

If the architecture is acceptable but documentation is stale, recommend `documentation-refresh`.

## Severity Levels

Classify findings as:

* **Critical** — architecture permits or causes likely data loss, corruption, false verification success,
  unsafe destructive behavior, serious security/trust-boundary failure, or severe dependency inversion failure
  that invalidates core guarantees.
* **High** — significant boundary violation, misplaced policy ownership, unsafe runtime topology,
  serious workflow/safety drift, or structural issue likely to block near-term change.
* **Medium** — maintainability concern, unclear ownership, responsibility accumulation, weak abstraction,
  testability problem, or drift that should be planned before it becomes costly.
* **Low** — minor naming, organization, documentation, or clarity issue that does not currently threaten
  correctness or change safety.

Do not inflate severity. If something is acceptable but worth monitoring, mark it as Medium or Low.

## Review Rules

* Lead with the most important architectural risks.
* Use concrete file, project, namespace, type, method, or symbol references where possible.
* Distinguish confirmed issues from suspicions.
* Distinguish architecture findings from code-level bugs.
* Distinguish accepted architecture from proposed or aspirational architecture.
* Do not recommend broad rewrites unless clearly justified.
* Prefer small, incremental corrections.
* Preserve current user-visible behavior unless the user explicitly wants behavior changes.
* Call out tradeoffs and uncertainty.
* Do not propose speculative abstractions.
* Do not report purely subjective design preferences as architecture findings.
* Do not report the same root cause repeatedly across many files; group related symptoms under one finding when they share the same cause.
* Do not manufacture findings to satisfy the review format.
* If a finding is really a local implementation bug, recommend `code-review`.
* If a refactor appears justified, recommend running `refactor-planning` before editing.
* If documentation is stale or inconsistent, recommend `documentation-refresh`.
* If the architecture is acceptable, say so clearly.

## Verification Expectations

Architecture review does not require changing or running code by default.

When practical, verify architectural claims by inspecting:

* project references;
* dependency-injection registrations;
* namespace/folder boundaries;
* public interfaces and implementations;
* call paths through important workflows;
* tests around seams and boundaries;
* documentation that claims architectural guarantees.

If build or test commands are relevant and practical, recommend them or run them only if the user requested
verification work and the environment permits it.

Do not claim verification passed unless it was actually run.

## Output Format

Report:

1. Overall verdict.
2. Architecture strengths.
3. Findings grouped by severity.
4. For each finding:

   * severity;
   * file/project/symbol location where possible;
   * problem;
   * evidence;
   * architectural impact;
   * suggested smallest safe change;
   * whether this should be documented only, code-reviewed, refactor-planned, or fixed immediately.

5. Affected files, projects, layers, or runtime areas.
6. Relevant rule IDs when useful.
7. Documentation/code mismatches, if any.
8. Verification performed or still recommended.
9. Whether `code-review`, `refactor-planning`, or `documentation-refresh` is warranted.
10. Open questions.

Do not rewrite architecture as part of review unless explicitly asked.
