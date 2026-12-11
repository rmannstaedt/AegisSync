---
name: architecture-review
description: Review all applicable architectural aspects of an entire C#/.NET/Windows solution by default. Use for structural questions about layering, ownership, runtime topology, and change safety. Use a narrower scope only when the user explicitly requests one.
---

# Architecture Review

Use this skill to review architecture, layering, ownership, runtime topology, dependency direction, design drift, maintainability, testability, and long-term change safety.

This skill is diagnostic by default. It should identify architectural strengths, risks, unclear ownership, drift, and recommended next steps. Do not edit code, reorganize files, or rewrite architecture unless the user explicitly asks for implementation work.

## Purpose

Determine whether the system architecture remains understandable, coherent, safe, testable, efficient enough for its expected workload, and changeable.

Answer questions such as:

- Does each layer, project, module, service, worker, UI surface, repository, adapter, controller, handler, job, and ViewModel own the right responsibilities?
- Are dependency directions still valid and intentional?
- Is business, workflow, security, validation, persistence, or UI policy leaking into the wrong layer?
- Are infrastructure, framework, database, filesystem, Windows, UI, transport, or serialization details leaking upward?
- Are runtime roles and trust boundaries clear?
- Are safety, verification, finalization, retry, resume, cancellation, and recovery guarantees owned by the correct components?
- Is UI code coordinating backend execution?
- When state is visible in UI/read models but later decisions read another source, are successful mutations written to the later authoritative source before success is reported?
- Are services, repositories, ViewModels, jobs, and adapters accumulating unrelated responsibilities?
- Are abstractions helping, or are they hiding important guarantees behind indirection?
- Has the design become either too broad or falsely decomposed into too many overlapping small parts?
- Does the documented architecture still match the code?

Use `code-review` for concrete bugs, weak contracts, unsafe implementations, local SOLID/design issues, and test gaps. Use this skill when the concern is architectural shape, ownership, boundaries, topology, workflow design, or design drift.

## When To Use

Use this skill:

- after a major feature has been added;
- after several changes may have caused design drift;
- before implementing a feature that crosses layers, projects, runtimes, services, workers, databases, or UI surfaces;
- when ownership is unclear between Domain/Core, Application, Infrastructure, Presentation, CLI, service, worker, job, controller, handler, repository, adapter, database, or external integration code;
- when a class, service, worker, repository, ViewModel, controller, handler, job, adapter, projector, presenter, or code-behind file is becoming large or difficult to reason about;
- when business logic may be leaking into UI, infrastructure, persistence, transport, or host code;
- when infrastructure or framework concerns may be leaking into Domain/Core or Application code;
- when runtime topology, deployment boundaries, IPC, local/remote execution, background processing, or trust boundaries may be unclear;
- when safety, verification, finalization, retry, resume, cancellation, idempotency, or recovery behavior crosses multiple components;
- when a code review identifies structural friction larger than a local code issue;
- before running `refactor-planning` for a broad structural change.

Do not use this skill for every small edit. For small local changes, use normal verification or `code-review`.

## Optional Project Guidance

This skill defines the review procedure. When the [project companion](references/project-guidance.md) is available, check
its Applicability section against the repository being reviewed and use matching guidance as project context.

## Review Inputs

Inspect solution and project definitions, source code, composition roots, runtime wiring, deployment configuration,
and tests. Consult project documentation, design decisions, engineering standards, and Git history to distinguish
intended architecture, previously verified behavior, and the current implementation.

## Review Scope

**An architecture review covers the entire solution and every applicable architectural aspect by default.** This applies
to a general review request, a whole-solution request, and invocation of this skill without an explicit scope. Review a
subset only when the user explicitly limits the assignment. A recent diff, prior review, active file, or stated concern
can guide the order and depth of checks within the requested scope.

"Review the architecture, with particular attention to worker startup" calls for full coverage with extra depth on
startup. "Review only the worker startup and recovery design" limits the review to that workflow and the dependencies
needed to assess it.

## Whole-Solution Review Procedure

1. **Inventory the solution before drawing conclusions.** Account for every project and component, including test
   projects and deployment tooling that substantiate architectural guarantees. Identify all entry points, runtime roles,
   external dependencies, data and artifact stores, supported execution and deployment modes, and significant workflows.
   Check the actual wiring and configuration alongside the intended design.
2. **Track coverage before and during the review.** Map each applicable architectural area to the projects, roles,
   modes, and workflows it touches. Start with the areas below and add any others the inventory reveals. For each area,
   record the evidence inspected, the conclusion, and any open check. Give a reason when an area is inapplicable.
   Include areas where the review finds the design sound.
3. **Trace workflows across boundaries.** Follow each significant workflow from its entry point through policy,
   state changes, and durable publication to the downstream reader or worker that acts on the result. Inspect the
   normal path and applicable failure, contention, cancellation, restart, and recovery paths. For distributed systems,
   check the supported combinations of processes, machines, identities, address or filesystem namespaces, and storage
   access. Compare what happens in each supported mode with the guarantees claimed for it.
4. **Finish all applicable passes.** Prioritize safety-critical paths for depth and use multiple passes for large
   solutions. Carry the inventory and coverage record across passes until the full scope is addressed. If an applicable
   area remains unreviewed, continue where evidence is available and label any resulting assessment partial, naming
   the unreviewed area and its blocker. Record open runtime verification separately from source review coverage.

### Minimum Coverage Areas

- **Structure and dependencies:** solution and project structure, layer and namespace boundaries, dependency
  direction, composition roots, registrations, interfaces, and ownership.
- **Workflow and safety:** policy ownership, entry points including UI and CLI, state transitions, preconditions,
  verification, finalization, destructive actions, and user-visible outcomes.
- **Identity and state:** identifiers, references, snapshots, lineage, authoritative reads and writes, projections,
  persistence formats, versioning, migration, atomicity, reporting, and cleanup.
- **Runtime and operations:** process roles, communication, deployment, configuration, upgrades, lifecycle, diagnostics,
  logging, observability, and external services.
- **Trust and access:** caller and worker identities, permissions, authorization, privacy, capability boundaries, and
  validation of data crossing boundaries.
- **Resilience and scale:** concurrency, resource and capacity limits, performance, timeouts, outage isolation,
  idempotency, interruption, cancellation, retry, resume, and recovery.
- **Change and verification:** SOLID, cohesion, duplicated and overlapping responsibilities, testability, test coverage
  at boundaries, and agreement between code, tests, and documented guarantees.

## Core Architecture Checks

Check whether:

- the intended architecture is visible in the codebase;
- project and namespace boundaries reflect real ownership;
- dependency direction is valid and intentional;
- Domain/Core remains free of infrastructure, UI, framework, persistence, serialization, transport, logging, dependency-injection, and runtime-hosting concerns;
- Application owns use-case orchestration, workflow policy, validation coordination, result models, and application decisions;
- Infrastructure implements technical details without owning business or workflow policy;
- Presentation owns UI state, user interaction, commands, display concerns, view mechanics, and user-facing validation, but not backend execution;
- host entry points compose and run the system without becoming hidden workflow-policy owners;
- CLI entry points translate user intent into application calls without duplicating application workflow logic;
- repositories remain persistence-focused and do not become application workflow coordinators;
- services and workers remain cohesive and do not become broad `Manager` or `Helper` objects;
- ViewModels do not accumulate application, persistence, infrastructure, database, external-process, or backend-execution responsibilities;
- code-behind remains limited to framework-specific mechanics where applicable;
- validators, projectors, planners, executors, reporters, repositories, adapters, controllers, handlers, presenters, workers, and jobs have distinct responsibilities where those distinctions matter;
- abstractions clarify ownership, boundaries, substitution, lifecycle, policy/detail separation, or test seams rather than hiding important guarantees;
- interfaces are placed in the layer that owns the policy or abstraction, not merely near one implementation;
- dependency inversion protects policy from details rather than adding ceremony;
- cross-cutting concerns such as logging, clocks, configuration, telemetry, retry, cancellation, and correlation are handled consistently;
- durable business state is attached through stable identity/reference paths rather than inferred from mutable or non-unique descriptive fields;
- user-visible successful mutations update the source that downstream workflows actually read, not only a UI projection, external system, cache, or cleanup/reconciliation path;
- tests exercise important seams rather than requiring fragile end-to-end coverage for every policy;
- decomposition creates coherent components rather than a proliferation of overlapping miniature services;
- runtime topology and communication boundaries are explicit, intentional, and safe, including which components may call, command, observe, or mutate which other components.

## Ownership and Policy Checks

For each important workflow or rule, identify the owner:

- Domain/Core rule;
- Application policy;
- Infrastructure implementation detail;
- Presentation/UI behavior;
- CLI parsing or translation concern;
- runtime-hosting concern;
- service, worker, job, queue, or scheduler concern;
- persistence, artifact, database, cache, or migration concern;
- transport, endpoint, IPC, or external integration concern;
- reporting or diagnostic concern.

Report unclear or misplaced ownership.

Examples of architecture drift include:

- Infrastructure deciding workflow outcome, validation policy, business rules, authorization policy, or product behavior;
- UI code invoking low-level backend operations directly;
- Domain/Core models depending on storage, serialization, UI, logging, DI, OS, or runtime services;
- repositories performing orchestration instead of persistence;
- application services accumulating unrelated workflows;
- ViewModels coordinating backend execution instead of calling application services or abstractions;
- CLI handlers duplicating application workflow logic;
- tests needing excessive setup because responsibilities are poorly separated;
- repeated rule logic appearing in multiple layers;
- host startup code becoming the only place a workflow can be understood.

## Domain Identity, Lineage, And Reference Integrity

For systems with durable business data, review the data model as part of architecture, not only as persistence detail.

Identify the durable business entities and ask:

- Which entity owns each important fact or state?
- Which stable identifier points to that exact entity?
- Which fields are live references, and which fields are issued-time or event-time snapshots?
- Which external-system identifiers are scoped to an adapter boundary?
- Which records may outlive current catalog, customer, account, schedule, profile, or external-system state?
- Which states are financial, audit, billing, tax, payment, import/export, reconciliation, printed, completed, or finalized states?

Architectural risks to report include:

- applying state by matching names, dates, times, titles, amounts, filenames, or formatted text instead of stable identities;
- using a natural key without documented uniqueness, immutability, validation, and persistence constraints;
- losing identity while moving from draft to issued/final records, domain models to persistence entities, external events to local records, or source rows to reports/PDFs;
- confusing snapshots with references, so old issued documents or reports depend on current mutable catalog or profile data;
- allowing external-system edits to rewrite local audit/billing state after that local state should be locked;
- treating a generated artifact, report row, or UI projection as the owner of business truth;
- missing migration, recovery, or cleanup policy for identity/lineage changes;
- lacking collision tests for same-name/same-date/same-time/same-category/same-amount or other plausible descriptive duplicates.

For financial, tax, invoice, payment, receipt, credit, audit, or finalization paths, weak identity/reference design is normally a Critical architecture finding. The smallest safe correction is usually to introduce or preserve a stable source identity, keep required snapshots for display/history, and update queries/projections so state is applied only through that identity.

## Authoritative State, Projections, And Split-Source Consistency

For systems where the same business concept appears in more than one place, review source-of-truth ownership explicitly. Examples include UI grids, read models, external SaaS records, local databases, caches, search indexes, queues, generated files, reports, exports, previews, and audit logs.

Create a mutation/read matrix for each high-risk workflow:

- operation or command;
- state shown to the user before and after the operation;
- external systems, databases, caches, read models, artifacts, or queues mutated by the operation;
- source later used by consequential readers such as billing, reporting, deletion, finalization, synchronization, export, audit, permissions, or destructive workflows;
- cleanup, reconciliation, retry, or recovery paths;
- failure points between mutation, durable write, UI update, and later read.

Report architectural risks when:

- UI or read-model state can say work is gone, saved, completed, issued, deleted, printed, synced, exported, or verified while a later authoritative reader still sees the old state;
- a command mutates an external system but not the local durable state that downstream workflows use;
- a command mutates local state but leaves an external or generated artifact as the apparent user-facing truth;
- eventual reconciliation, refresh, cache invalidation, or startup cleanup is the only mechanism making immediately user-visible actions safe;
- generated previews, billing documents, reports, exports, permissions, or destructive actions read from a different source than the one just mutated;
- stale rows, orphaned records, deleted external IDs, recreated external items, or cache entries can reappear in later workflows;
- tests cover the command and the reader separately but not the sequence `mutate -> immediately read through downstream workflow`.

For financial, audit, permission, destructive, or externally visible workflows, this is normally a Critical or High architecture finding. The smallest safe correction is usually to declare the authoritative source for each state, update it in the same application workflow before reporting success, make projections/cleanup recovery-only, and add scenario tests for immediate downstream reads after mutation.

## Runtime Topology and Trust Checks

When the system has multiple processes, services, workers, machines, endpoints, queues, scheduled tasks, plugins, external processes, or runtime roles, check whether:

- runtime roles are clearly named and documented;
- each role has a clear responsibility;
- communication direction is intentional;
- independently deployed roles have explicit supported version combinations and reject incompatible versions safely.
- trust boundaries are explicit;
- authorization, allowlists, capability boundaries, and path boundaries are enforced where required;
- remote execution boundaries are respected;
- runtime state is not split ambiguously across roles;
- failure, retry, resume, cancellation, timeout, shutdown, and recovery semantics are defined at the right layer;
- durable artifacts truthfully represent what happened across runtime boundaries;
- UI/control-surface responsibilities are separated from backend execution responsibilities;
- arbitrary remote command execution is absent unless explicitly intended, constrained, authorized, logged, and documented.

For file-sensitive, content-sensitive, security-sensitive, remote-execution, backup, restore, migration, publishing, import/export, synchronization, or verification systems, use the topology lens: control surface, coordinator/planner, worker/executor, staged workflow, plan-before-execution where appropriate, trust/capability boundaries, verification/finalization safety, and durable reporting of partial failures.

## Workflow and Safety Checks

For staged, durable, long-running, destructive, or safety-sensitive workflows, check whether:

- workflow stages are explicit;
- each changed durable artifact has a producer, consumers, and an owner for publication, recovery, and cleanup.
- planning, validation, execution, verification, finalization, cleanup, and reporting remain distinct where they need to be;
- no component can skip required safety stages;
- success cannot be reported without sufficient proof;
- finalization cannot happen before required checks complete;
- later consequential reads cannot observe stale state after a user-visible successful mutation;
- partial failure is represented truthfully;
- cancellation and interruption leave the system recoverable and honest;
- retry and resume behavior is owned by the correct layer;
- safety rules are enforced by code, not only documented;
- reconciliation, refresh, cache cleanup, startup repair, or background recovery is a fallback and not the only correctness path for immediately user-triggered state changes;
- destructive actions require intended authorization, confirmation, or policy approval;
- durable artifacts reflect actual outcomes rather than desired outcomes.

## SOLID, Decomposition, and Structural Drift

Report SOLID and local design concerns only when they reveal architectural pressure.

Check whether:

- classes or services have accumulated multiple architectural responsibilities;
- constructor dependencies suggest mixed ownership across layers;
- broad abstractions hide important architectural guarantees;
- composition gives a shared capability or independently varying policy a clear owner across separate workflows.
- inheritance gives a stable family a clear owner for common behavior and lifecycle, and every subtype honors the base contract.
- shared helpers erase domain meaning;
- adapters, repositories, services, jobs, workers, handlers, and ViewModels remain cohesive;
- dependency inversion protects policy from details;
- abstractions are stable enough to justify their existence;
- concrete implementation details are not leaking across boundaries.

Also check for false decomposition:

- many small classes that are not independently meaningful;
- several classes with nearly identical responsibilities, names, inputs, outputs, or lifecycle;
- separate implementations of one responsibility whose differences are limited to configuration.
- responsibilities fragmented in a way that makes the workflow harder to understand;
- interfaces created only for ceremony or mocking;
- miniature services that always change together and cannot be understood independently;
- orchestration complexity caused mainly by stitching together too many trivial collaborators;
- code navigation that requires following many indirections before reaching meaningful behavior.
- interfaces or dependencies form a deeper or wider hierarchy than the workflow requires;
- seams created for isolated unit tests obscure how the underlying workflow works.

Do not recommend merging classes merely because they are small. Small classes are acceptable when they have clear names, stable responsibilities, useful substitution points, independent tests, or meaningful architectural boundaries.

Identify the cohesive responsibility that was split apart and suggest the smallest safe correction.

## Documentation and Code Correlation

Do not assume architecture documentation is automatically correct. Compare documented architecture against current code when practical.

Classify mismatches as:

- documentation is stale;
- code has drifted from accepted architecture;
- implementation is partial;
- architecture decision is unclear;
- planned architecture has not yet been implemented;
- code implements behavior that is not documented.

If documentation claims guarantees that code does not enforce, report that clearly. If the architecture is acceptable but documentation is stale, recommend `documentation-refresh`.

## Severity Levels

Use these severities:

- **Critical** - architecture permits or causes likely data loss, corruption, false success, unsafe destructive behavior, serious security/trust-boundary failure, severe dependency-direction failure that invalidates core guarantees, or financial/audit state being attached to the wrong durable entity.
- **High** - significant boundary violation, misplaced policy ownership, unsafe runtime topology, serious workflow/safety drift, or structural issue likely to block near-term change.
- **Medium** - maintainability concern, unclear ownership, responsibility accumulation, weak abstraction, testability problem, or drift that should be planned before it becomes costly.
- **Low** - minor naming, organization, documentation, or clarity issue that does not currently threaten correctness or change safety.

Base severity on the evidenced impact and likelihood. For a finding based on a rule, cite its source and identify it
as a safety or correctness invariant, an accepted project decision, an engineering default, or advisory guidance.
Explain the concrete consequence of departing from a default, such as unclear ownership, brittle tests, or higher
change cost. Present purely advisory preferences as optional suggestions.

## Review Rules

- Lead with the most important architectural risks.
- Use concrete file, project, namespace, type, method, configuration, or symbol references where possible.
- Distinguish confirmed issues from suspicions.
- Distinguish architecture findings from code-level bugs.
- Distinguish accepted architecture from proposed architecture.
- Do not recommend broad rewrites unless clearly justified.
- Prefer small, staged corrections.
- Preserve current user-visible behavior unless the user explicitly wants behavior changes.
- Call out tradeoffs and uncertainty.
- Do not propose speculative abstractions.
- Do not report purely subjective design preferences as architecture findings.
- Group repeated symptoms under one root cause.
- Do not manufacture findings to satisfy the format.
- If a finding is local and code-level, recommend `code-review`.
- If a refactor appears justified, recommend `refactor-planning` before editing.
- If documentation is stale or inconsistent, recommend `documentation-refresh`.
- Scope the verdict and any readiness claim to the coverage and guarantees the evidence supports.

## Verification Expectations

Use read-only source and contract inspection as the baseline. Verify claims against the actual project references,
registrations, interfaces, call paths, and tests for each relevant boundary. Record separately what the source
establishes, what existing tests cover, what was exercised in this review, and what needs an environment or test
that is unavailable. For example, a single-machine test covers the conditions it exercised. Check separate-machine
behavior against its own evidence.

When the user requests build or test verification and the environment permits it, run the applicable checks. Record
a build or test as passed only when it actually ran successfully. Name the scenario and evidence needed for any open
verification check.

## Output Format

Report:

1. Reviewed baseline, scope, coverage status, and overall verdict supported by the evidence.
2. Architecture strengths.
3. Findings grouped by severity.
4. For each finding: severity, location, problem, evidence, architectural impact, smallest safe change, and whether this should be documented only, code-reviewed, refactor-planned, or fixed immediately.
5. Coverage of the complete inventory and each applicable architectural area, including sound areas, inapplicable
   checks with reasons, and open areas with blockers. Group related entries when the coverage remains clear.
6. Authoritative source / mutation-read matrix for high-risk split-source workflows, when relevant.
7. Documentation/code mismatches, if any.
8. Evidence examined, verification actually run, and open runtime or acceptance checks.
9. Whether `code-review`, `refactor-planning`, or `documentation-refresh` is warranted.
10. Open questions.

Do not rewrite architecture as part of the review unless explicitly asked.
