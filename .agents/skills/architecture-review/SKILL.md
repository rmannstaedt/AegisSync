---
name: architecture-review
description: Review architecture, layering, ownership, runtime topology, dependency direction, design drift, maintainability, and long-term change safety in C#/.NET/Windows repositories. Use for broad structural questions, not ordinary local bug review.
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

Inspect the source code, project references, runtime wiring, and tests relevant to the architecture question. Consult
available project documentation, design decisions, engineering standards, and Git changes for evidence of the intended
boundaries and behavior. State any important limits of the available evidence or review scope.

## Review Scope

Default to reviewing the architectural impact of the current change or the user's stated concern.

If the user asks for a general architecture review, inspect the solution at a high level first, then follow high-risk paths in depth. Use the current diff, recent changes, or stated concern as the entry point, but do not treat changed files as the full boundary. Architectural drift often appears in callers, registrations, tests, runtime wiring, configuration, persistence, or adjacent services that were not directly edited.

Inspect relevant:

- solution and project structure;
- project references and dependency direction;
- namespaces and folder organization;
- composition roots and dependency-injection registration;
- public interfaces, major abstractions, and ownership of interfaces;
- Domain/Core, Application, Infrastructure, Presentation, host, and test boundaries;
- durable business identities, references, snapshots, lineage, and authoritative state ownership;
- authoritative read/write paths for stateful workflows, including UI projections, external systems, caches, local stores, generated artifacts, and later reporting/billing/audit readers;
- CLI, service, worker, job, controller, handler, repository, adapter, database, and UI entry points;
- runtime topology and communication boundaries;
- workflow orchestration, state transitions, and policy ownership;
- persistence, artifact, logging, and reporting boundaries;
- verification, finalization, destructive action, retry, resume, and cancellation paths;
- tests around architectural seams;
- documentation when it claims architectural guarantees.

For large solutions, prefer depth on high-risk architectural paths over shallow commentary on every file. If one pass is not enough, divide the review into explicit passes such as layering, runtime topology, workflow ownership, persistence/artifacts, UI boundaries, database boundaries, security boundaries, and testability.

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
- If the architecture is acceptable, say so clearly.

## Verification Expectations

Architecture review does not require changing or running code by default.

When practical, verify claims by inspecting project references, DI registrations, namespace/folder boundaries, public interfaces, important call paths, tests around seams, and documentation that claims guarantees.

If build or test commands are relevant and practical, recommend them or run them only if the user requested verification work and the environment permits it. Do not claim verification passed unless it was actually run.

## Output Format

Report:

1. Overall verdict.
2. Architecture strengths.
3. Findings grouped by severity.
4. For each finding: severity, location, problem, evidence, architectural impact, smallest safe change, and whether this should be documented only, code-reviewed, refactor-planned, or fixed immediately.
5. Affected files, projects, layers, runtime areas, or durable formats.
6. Authoritative source / mutation-read matrix for high-risk split-source workflows, when relevant.
7. Documentation/code mismatches, if any.
8. Verification performed or still recommended.
9. Whether `code-review`, `refactor-planning`, or `documentation-refresh` is warranted.
10. Open questions.

Do not rewrite architecture as part of the review unless explicitly asked.
