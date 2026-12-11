# Code Review Checks

Use these checklists as prompts, not as mandatory output sections. Apply only the parts relevant
to the project, changed code, and review scope.

## General Code Review Checks

Check for:

* null handling, invalid-input behavior, missing guards, and incorrect default handling;
* mismatches between names, contracts, return values, docs, tests, and actual behavior;
* unclear preconditions, postconditions, invariants, ownership, or lifetime expectations;
* off-by-one, empty collection, duplicate, missing, already-exists, permission-denied, locked,
  unavailable, malformed, unsupported, unknown, and future-value cases;
* incorrect state transitions, missing state validation, invalid repeated execution, and hidden
  lifecycle ordering requirements;
* idempotency problems where work may be retried, resumed, repeated, cancelled, timed out, or
  partially completed;
* fragile assumptions about ordering, timing, current directory, path casing, culture,
  environment, clock, timezone, duration, timeout, machine configuration, machine-specific
  behavior, or external service behavior;
* equality, comparison, sorting, hashing, dictionary/set-key, version, and numeric precision
  mistakes;
* boundary conversion mistakes between UI, application, domain, infrastructure, persistence,
  serialization, CLI, or external API models;
* configuration/default-value mistakes, especially where missing configuration silently creates
  unsafe or misleading behavior;
* serialization/deserialization, file format, schema, migration, or version-tolerance problems;
* exception handling that hides failure, reports success incorrectly, catches too broadly, or
  loses diagnostic context;
* async/await misuse, blocking waits, unobserved tasks, fire-and-forget work, cancellation-token
  neglect, or conflation of timeout/cancellation/failure;
* resource lifetime, disposal, stream ownership, database context, file handle, lock, timer,
  event subscription, or unmanaged-resource leaks;
* dependency-lifetime problems, including captive scoped services, unintended singletons, or
  services retaining mutable operation/request/user/test state;
* unnecessary buffering of large or unbounded data;
* non-streaming file, network, or database operations where streaming/batching is required;
* race conditions around shared state, files, directories, markers, manifests, migrations,
  persistence, caches, background jobs, queues, or finalization;
* concurrency issues, including unsafe shared mutable state, missing synchronization, deadlocks, and assumptions that code is
  single-threaded when it may not be;
* mutable shared state leaking across operations, requests, sessions, tenants, users, tests, or
  jobs;
* missing validation before irreversible, destructive, externally visible, privileged, or
  expensive work;
* logging, diagnostics, telemetry, or reporting that omit context needed to diagnose failure;
* secret, credential, token, private data, or sensitive path leakage in logs, errors, reports,
  UI, or telemetry;
* tests that assert implementation details instead of observable behavior;
* tests missing important success, edge, failure, cancellation, retry, resume, authorization,
  migration, or boundary conditions;
* code that is hard to read, hard to reason about, or hard to change correctly;
* code logic that happens to work now but is brittle, under-specified, or likely to cause bugs when the next feature is added;
* dead code, duplicated logic, confusing control flow, or unnecessary complexity when it affects
  correctness, readability, maintainability, or change safety;
* brittle logic patterns such as duplicated conditionals, inverted boolean meaning, mixed
  inclusive/exclusive bounds, fall-through defaults, hidden side effects, or partially updated
  state;
* compiler, analyzer, nullable, security, or code-style warnings that indicate real correctness,
  contract, maintainability, or safety issues.

## Comments and XML Documentation

* Do added or changed types and public methods follow the [commenting guidance](coding-standards.md#comments-and-xml-documentation)?
* Do affected comments and data-flow descriptions still match the implementation?

## Contract and API Checks

Pay special attention to contracts.

A contract is more than a signature. It includes names, return types, nullability annotations,
exceptions, result models, comments, XML documentation, tests, and caller assumptions.

Check whether:

* interface names, method names, parameter names, and result names accurately describe behavior
  and guarantees;
* method signatures make invalid or unsafe use difficult;
* preconditions, postconditions, invariants, ownership, and lifetime expectations are clear;
* return values distinguish success, partial success, failure, cancellation, timeout, skipped
  work, validation failure, conflict, unauthorized, forbidden, retry-exhausted, and not-found
  cases where those states matter;
* error handling is consistent across related APIs;
* failure information is durable and detailed enough for later diagnosis;
* exceptions versus result objects are used deliberately and consistently;
* cancellation behavior is explicit, including whether cancellation is best-effort, immediate,
  leaves partial state, or creates durable cancellation records;
* retry and idempotency behavior is clear for repeated, resumed, or partially completed work;
* contracts define behavior for null, empty, missing, duplicate, malformed, unsupported,
  unauthorized, unknown, or future values;
* nullable values, empty values, and missing values are handled explicitly;
* enum/default values are safe and cannot silently become valid business state by accident;
* DTOs and result models preserve information needed by later stages;
* contracts are too loose for safe implementation;
* contracts are too narrow or over-specific in ways that force callers to know implementation details;
* abstractions hide implementation details without hiding necessary guarantees;
* callers rely on assumptions not expressed by the contract;
* implementations fulfill both documented and implied contracts;
* multiple implementations of the same interface provide compatible behavior;
* names do not overpromise, such as `Verify`, `Ensure`, `Commit`, `Finalize`, `Publish`,
  `Persist`, `Atomic`, `Safe`, or `Complete`, unless that guarantee is actually provided;
* boolean return values are not hiding important result states;
* optional parameters, default values, overloads, and mode flags cannot accidentally select
  unsafe behavior;
* returned streams, buffers, contexts, handles, entities, or disposable objects have clear
  ownership/lifetime;
* mutable returned objects cannot be modified in ways that break later assumptions;
* returned collections are clearly live views, snapshots, ordered, unordered, distinct,
  mutable, immutable, or caller-owned where that matters;
* async methods do not hide fire-and-forget work behind a completed task;
* synchronous APIs do not secretly block on asynchronous work in risky ways;
* API boundaries do not leak lower-layer concerns into higher layers or force callers to
  compensate for lower-layer ambiguity;
* serialization, persistence, CLI, UI, network, database, or external API models are not
  mistaken for validated domain contracts unless intentional;
* versioning, compatibility, and future extension have been considered for durable or externally
  visible contracts.

If a contract permits unsafe, ambiguous, misleading, or under-specified implementation, report
that as a contract weakness even if the current implementation happens to work.

If an implementation relies on a guarantee not expressed by the contract, report that as a
contract weakness.

If the contract is sound but the implementation violates it, report that as an implementation
bug.

## Local Design and SOLID Checks

This skill should catch local SOLID, code-structure, and design-standard problems.

This is not a full architecture review. It may report local architecture pressure, ownership drift, or
dependency-direction problems, but it should not propose broad architectural rewrites. If the issue is
larger than a local code review finding, recommend running the `architecture-review` or `refactor-planning`
skill.

Check whether:

* classes, methods, and modules have focused responsibilities;
* classes or services are becoming junk drawers for unrelated behavior;
* orchestration, validation, persistence, transformation, reporting, UI mechanics, and side
  effects are mixed in ways that obscure ownership or make testing fragile;
* dependencies are stable, purposeful, and aligned with the class's responsibility;
* dependencies are at the appropriate abstraction level for the class’s layer and responsibility;
* large DI constructors reveal mixed responsibilities, unclear ownership, hidden orchestration,
  missing collaborators, or difficult testing;
* interfaces are narrow, meaningful, role-focused, and not created only for ceremony or mocking;
* abstractions clarify ownership, seams, policy/detail boundaries, or substitution needs;
* callers depend on abstractions where useful, but not on vague abstractions that hide important
  behavior or guarantees;
* high-level policy does not depend on low-level implementation details;
* low-level infrastructure does not make application/domain policy decisions;
* domain or application code is not forced to understand infrastructure, UI, serialization, persistence, CLI,
  or framework concerns;
* UI code does not perform backend execution work;
* ViewModels do not accumulate unrelated backend, persistence, orchestration, or infrastructure responsibilities;
* repositories remain persistence-focused and do not become policy/workflow coordinators;
* services remain cohesive and do not become broad `Manager` or `Helper` objects;
* validators, projectors, planners, executors, reporters, repositories, adapters, controllers,
  handlers, and presenters keep distinct responsibilities where those distinctions matter;
* inheritance represents a real and stable “is-a” relationship;
* composition would be safer, clearer, or more flexible than inheritance;
* base classes do not hide important control flow, state, or lifecycle assumptions;
* shared helpers do not obscure domain meaning or merge unrelated use cases;
* boolean flags, optional parameters, or mode arguments are not causing one method to perform
  several different jobs;
* public methods do not require callers to know a hidden call order;
* mutable state is not retained in services that should be stateless;
* operation-specific state does not leak between calls, sessions, requests, jobs, tenants, tests, or users;
* side effects are explicit and occur at the expected layer;
* command/query separation is respected where it matters for clarity and safety;
* result models and DTOs are not dumping grounds for unrelated concerns;
* domain models contain behavior where useful without depending on infrastructure, UI, or
  framework concerns;
* duplicated logic is not encoding subtly different business rules in multiple places;
* local design makes the next likely change safer and easier.
* code style follows the repository standards.

Prefer findings that affect correctness, testability, maintainability, change safety, or clarity
of ownership. Do not report purely subjective design preferences.

## Domain-Specific Safety Checks

Apply these checks only when the project or changed code has the relevant domain.

Do not apply file-sync, UI, network, database, or distributed-system rules to code where those
concerns are absent.

### File, Content, Sync, Backup, Restore, Publishing, Import/Export, or Verification Systems

Check:

* Does the change weaken checksum/hash/signature proof?
* Is algorithm choice explicit and appropriate for the threat model?
* Are hash/checksum contracts clear about what was proven and what was not proven?
* Can work be reported verified, committed, finalized, published, or complete before the required
  proof actually occurred?
* Can source-changed-during-read, partial-write, interrupted-write, stale-cache, or incomplete
  payload cases produce false success?
* Can staged payloads, ready markers, manifests, plans, reports, or result artifacts become
  inconsistent or visible before required data is durable?
* Are paths, URIs, resource identifiers, allowlists, symlinks, junctions, reparse points, casing,
  and relative paths handled safely where relevant?
* Are large or unbounded payloads streamed or batched rather than loaded into memory?
* Are destructive behaviors guarded by explicit approval and correct scope display?
* Are per-item/per-action failures recorded and visible in durable outputs?
* Do retry, resume, cancellation, timeout, and crash recovery preserve truthful state?

### Security, Tenant, Account, or Privilege-Sensitive Code

Check:

* Are authentication and authorization enforced at the correct boundary?
* Can a caller access, mutate, delete, export, or infer data outside its allowed scope?
* Are trust boundaries explicit for files, network, CLI, plugins, scripts, external processes,
  users, tenants, workspaces, and services?
* Are secrets, credentials, access tokens, private keys, PII, or sensitive paths exposed in logs,
  errors, UI, telemetry, artifacts, or exceptions?
* Are inputs validated before being used in SQL, command execution, paths, URLs, templates,
  serialization, deserialization, reflection, or dynamic dispatch?
* Are privilege changes, destructive operations, external sharing, data export, and permission
  grants explicit and auditable?

### Database, Persistence, Cache, Queue, Event, or Migration Code

Check:

* Are transactions, concurrency tokens, unique constraints, ordering, idempotency, retries, and
  partial failure handled correctly?
* Can a migration lose data, mis-handle existing rows, break rollback assumptions, or silently
  change public/durable meaning?
* Are outbox/inbox, message acknowledgement, duplicate delivery, poison-message, and retry
  semantics explicit where relevant?
* Are cache invalidation, stale reads, write-through/write-behind, and eventual consistency
  represented honestly to callers?

### UI Code

Check:

* Does UI state remain typed, truthful, and stable?
* Can late or out-of-order data regress visible state or overwrite the current selection?
* Does UI code start doing backend execution, persistence, verification, or workflow ownership?
* Are dangerous, destructive, partial, skipped, failed, cancelled, or unverified states visible
  before and after action?
* Are command availability, cancellation, progress, disabled reasons, and errors understandable
  to the user?

## Tests and Verification Checks

Check whether tests cover the behavior at the level where the risk lives.

Look for:

* observable behavior tests rather than implementation-detail tests;
* edge, empty, invalid, duplicate, malformed, unknown, authorization, and future-value cases;
* failure, exception, cancellation, timeout, retry, resume, partial success, and repeated-run paths;
* boundary tests for serialization, persistence, paths, network, database, CLI, UI, and external APIs;
* integration or scenario tests when behavior crosses important layers;
* characterization tests before risky refactoring;
* tests proving that false success, hidden partial failure, and misleading durable state cannot occur.

Do not claim verification passed unless it was actually run. If tests cannot be run, explain why
and state what remains unverified.

When practical, run or recommend relevant commands such as:

* build;
* unit tests;
* integration tests;
* focused test filters;
* static analysis, analyzers, nullable warnings, security checks, code-style checks, or compiler warnings;
* formatting checks;
* migration checks;
* manual scenario checks.

For safety, security, persistence, artifacts, services, jobs, migrations, or verification changes,
ordinary build success is not enough. Identify the behavioral tests or scenario checks still needed.
