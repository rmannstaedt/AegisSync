# C# Coding Standards

Use this file when writing, reviewing, or refactoring C# source code, tests, comments, and implementation-adjacent
documentation.

These standards are reusable across C#/.NET projects. They describe engineering expectations for correctness,
safety, maintainability, observability, and future change.

They are not a substitute for project-specific architecture, platform, UI, security, or domain guidance.
Project-specific choices should live in a project profile or companion standards file.

## Applying These Standards

These standards should not be applied mechanically or used to justify unnecessary rewrites.

These standards apply only to projects where they are relevant to the code and project profile. Do not apply
platform-, UI-, storage-, network-, or domain-specific rules to projects where those concerns are not present.

Do not apply platform-, UI-, storage-, network-, database-, or domain-specific standards outside their relevant
scope.

Correctness, safety, data integrity, truthful durable state, cancellation semantics, security boundaries, and
user-visible behavior take priority over style preferences.

A change should be blocked when it can produce false success, hide partial failure, lose diagnostic information,
corrupt durable artifacts, bypass path or trust boundaries, leak operation state across jobs/users/tests, or
make retry/resume/cancellation dishonest.

Mechanical style issues should be handled by formatting, analyzers, or focused cleanup.
Do not mix broad stylistic rewrites into unrelated correctness changes.

When deviating from a standard, document the reason in the code and/or as an architectural note, when the decision
affects future maintenance. Do not depend upon institutional knowledge or implicit understanding of the codebase
to justify a deviation.

## Platform and Framework

* Target .NET 11.
* Use `net11.0` for cross-platform libraries and console projects where possible.
* Use `net11.0-windows` for WPF and Windows-specific projects.
* Keep nullable enabled.
* Treat nullable warnings as meaningful contract signals unless there is a clear reason not to.
* Prefer current .NET APIs and project conventions.
* If the .NET 11 SDK is unavailable, report that clearly. Do not retarget or downgrade the project merely to pass a
  local build.
* Do not add, remove, or upgrade production dependencies without explaining why they are needed and what alternatives
  were considered.

## Code Shape

Apply the repository's [automated review criteria](automated-review.md#review-criteria) to new and modified code.
Keep regression tests with fixes and characterize behavior before structural changes. Review growth in
complexity and repeated logic in context. Do not split a class solely to silence a metric.

* Prefer classes, methods, and modules with one clear reason to change.
* Prefer cohesive design over both god-classes and excessive micro-class fragmentation.
* Keep interfaces narrow, meaningful, and use-case focused.
* Add abstractions only when they clarify ownership, isolate dependencies, protect a policy/detail boundary, create a
  meaningful substitution point, or remove real duplication.
* Do not add interfaces, factories, base classes, or helper layers merely because a pattern suggests them.
* Preserve existing patterns unless there is a clear correctness, safety, testability, maintainability, or ownership
  reason to change them.
* Prefer code that makes the next likely change safer and easier.
* Avoid boolean mode flags, broad optional-parameter sets, or vague “manager/helper” objects when they cause one
  method or class to perform several different jobs.
* Keep orchestration, validation, persistence, transformation, reporting, UI mechanics, and side effects separated
  when mixing them would obscure ownership or make testing fragile.
* Keep code easy to read, reason about, and change correctly.

## Composition and Inheritance

Give shared behavior a clear owner. Choose the simplest design that makes responsibilities, control flow, and the next likely
change easy to understand.

* **Use composition for shared capabilities or independently varying policies.** A focused collaborator can own one operation
  while its callers keep control of their own workflow and state. A scanner and a verification worker can both call the same
  file hasher.
* **Use inheritance for a stable “is-a” family with a meaningful shared implementation.** Each derived type must honor the base
  contract, including its guarantees about outcomes, failures, and lifecycle. A base class can make the design clearer when
  it owns a common workflow or invariant and exposes explicit points for specialization.
* **Use one implementation when only inputs or configuration vary.** Pass the differences as data and keep the shared behavior
  in one place.

Trace a representative call and a likely change to a shared rule. Check who owns state and resource lifetimes, where the
rule is implemented, and how much wiring or override logic a reader must follow. Preserve the existing layer boundaries.

## Dependency Injection and Service Lifetimes

* Use dependency injection as the normal composition mechanism.
* Constructor injection is preferred for required dependencies.
* Large DI constructors are design signals, not automatic findings.
* A large constructor is acceptable when dependencies are coherent, stable, at the right abstraction level, and
  aligned with one clear responsibility.
* A large constructor is suspicious when dependencies span unrelated concerns, reveal hidden orchestration, or make
  the class difficult to test meaningfully.
* Avoid captive scoped services, unintended singletons, or services holding mutable operation state.
* Prefer stateless services unless state is part of the service’s explicit responsibility.
* Operation-specific state must not leak between calls, jobs, sessions, tests, or users.
* Register services with lifetimes that match their state, resource ownership, and intended usage.

## Contracts and Result Models

* Method names, interface names, parameter names, and result names should accurately describe behavior and guarantees.
* Avoid names that overpromise, such as `Verify`, `Ensure`, `Commit`, `Finalize`, `Safe`, `Atomic`, or `Complete`,
  unless the implementation actually provides that guarantee.
* Prefer explicit result models over ambiguous boolean return values when multiple outcomes matter.
* Distinguish success, partial success, failure, cancellation, skipped work, validation failure, and not-found cases
  where those states matter.
* Contracts should define what happens for null, empty, missing, duplicate, malformed, unsupported, unknown, or future
  values.
* Failure information should be durable and detailed enough for later diagnosis.
* DTOs and result models must preserve information needed by later stages.
* Multiple implementations of the same interface must provide compatible behavior.
* Callers should not rely on assumptions that are not expressed by the contract.
* If an operation may be retried, resumed, repeated, cancelled, or partially completed, the contract should make those
  semantics clear.

## Mutability and Public API Shape

* Prefer immutable result models and value objects unless mutation is part of the explicit responsibility.
* Do not expose mutable collections from public contracts unless callers are intended to mutate them. Prefer
  `IReadOnlyList<T>`, `IReadOnlyDictionary<TKey,TValue>`, immutable collections, or defensive copies as appropriate.
* Records are appropriate for immutable data and value-like results. Classes are preferred when identity, lifecycle,
  resource ownership, or controlled mutation matters.
* DTOs used at serialization boundaries should not be mistaken for validated domain models.
* Convert boundary DTOs into validated application/domain types before safety-sensitive use.

## Bounded Signals, Enums, and State

* Use enums or dedicated value types for bounded signals: status, kind, mode, role, phase, severity, action,
  direction, policy, and result categories.
* Do not represent bounded internal signals as strings.
* Do not compare bounded states using string literals in application, presentation, service, or domain logic.
* Human-readable display text should be derived from typed state, not used as the state itself.
* Serialized JSON, logs, CLI text, and UI labels may contain strings, but parsing/formatting must happen at the
  boundary.
* Persisted or wire-format enum strings must be parsed strictly. Unknown safety-affecting values must fail closed.
* Do not let `null`, empty string, missing fields, or `default(TEnum)` silently mean a valid business state unless the
  contract explicitly defines that meaning.
* If an enum can be default-constructed accidentally, either define an explicit non-user-facing
  `Unspecified`/`Unknown` guard value or require explicit construction and test that default values cannot leak into
  behavior.
* State transitions should be explicit for workflow, job, endpoint, task, and UI state machines.
* UI status aggregation may map detailed typed states into simpler typed presentation states, but that mapping must
  be deliberate and tested.

## Strings, Culture, and Time

* Use explicit `StringComparison` or `StringComparer` values for non-trivial string matching, lookup, sorting, and
  prefix/suffix checks.
* Use ordinal comparisons for non-linguistic tokens such as IDs, JSON names, enum text, hashes, protocol values,
  internal keys, and most safety-sensitive boundary checks.
* Use current-culture behavior for user-visible linguistic sorting and display.
* Use invariant culture for durable machine-readable formatting/parsing where applicable.
* Use user culture for UI display.
* Prefer UTC or `DateTimeOffset` for durable timestamps. Do not use local time as durable workflow state unless the
  contract explicitly requires it.
* Use `TimeProvider` or an equivalent abstraction for time-dependent logic that must be tested deterministically.

## Nullability and Validation

* Use nullable annotations honestly.
* Do not silence nullable warnings without understanding the underlying contract.
* Validate external input at boundaries.
* Validate internal invariants where failure would otherwise create misleading state.
* Prefer guard clauses for invalid inputs when they clarify flow.
* Do not use `null`, empty strings, default enum values, or missing values as hidden control signals unless the
  contract explicitly defines them.
* Handle unknown or future enum values safely.
* Do not use strings for bounded internal state. Prefer enums or dedicated typed models.
* Treat raw string status/kind/mode values from JSON, HTTP, CLI, files, or external sources as untrusted until parsed.

## Async, Cancellation, and Long-Running Work

* Async code must preserve truthful completion, failure, cancellation, exception observation, resource disposal, and
  synchronization-context behavior.
* Avoid blocking on asynchronous work with `.Result`, `.Wait()`, or equivalent patterns.
* Avoid fire-and-forget work unless its lifetime, error handling, and cancellation behavior are explicit.
* Use cancellation tokens for long-running I/O, network, database, import/export, scan, hash, copy, verification,
  finalization, service, worker, and endpoint operations.
* Pass cancellation tokens through relevant call chains.
* Cancellation should leave durable state truthful and recoverable where durable state is involved.
* Do not report success for cancelled, partially completed, or unverified work.
* Avoid unobserved tasks and swallowed background exceptions.
* Async methods should return `Task`, `Task<T>`, `ValueTask`, `ValueTask<T>`, or `IAsyncEnumerable<T>` as appropriate.
  Use `async void` only for event handlers.
* Do not use `Task.Run` to hide blocking I/O inside application services. Prefer true async APIs or make the blocking
  behavior explicit at the boundary.
* General-purpose, app-model-agnostic library code should avoid capturing synchronization context unless the contract
  requires it.
* UI code should preserve or explicitly return to the UI context when updating UI state. WPF, WinUI, MAUI, Blazor, web,
  mobile, and other UI frameworks may have different synchronization and dispatching rules; follow the project profile
  and framework conventions.
* Timeout, cancellation, retry, and shutdown are related but distinct concerns. Do not represent all of them as
  generic failure.
* For `ConfigureAwait`, Stephen Toub’s guidance is still the clearest: app-level code generally should not use
  `ConfigureAwait(false)`, while general-purpose library code generally should. That distinction matters in a solution
  that has both WPF code and backend libraries.

## Concurrency and Thread Safety

* Make thread-safety explicit. A type that is safe for concurrent use should say so in its contract; otherwise callers
  should assume instances are not thread-safe.
* Avoid shared mutable state. Prefer immutable snapshots, per-operation state, channels, queues, or explicit
  synchronization when work crosses threads or tasks.
* Do not use unbounded concurrency for file, network, hashing, verification, UI refresh, or endpoint operations.
  Concurrency limits should reflect resource ownership and failure behavior.
* Do not hold locks across `await`.
* Background work must have explicit ownership, cancellation, exception observation, and shutdown behavior.
* Progress and UI refresh events should be ordered, throttled, or versioned when stale or out-of-order updates could
  regress visible state.

## Resource, File, Path, and Stream Handling

These rules apply when a project reads, writes, transfers, imports, exports, verifies, packages, uploads, downloads,
or otherwise handles external resources.

* Use streaming APIs for file hashing, copying, comparison, and verification.
* Small, explicitly bounded metadata files and test fixtures may be read into memory when doing so is simpler and
  safe.
* Treat external resources as fallible and mutable unless the contract proves otherwise. This includes files,
  streams, network resources, database records, queues, caches, external processes, and user-supplied payloads.
* Handle missing files, missing directories, already-existing paths, permission-denied cases, locked files, long
  paths, and transient I/O failures where relevant.
* Consider casing, symlinks, junctions, reparse points, and network-share behavior where relevant to safety.
* Capture file size and modified timestamp before and after reads where file stability matters.
* Treat files that change during scan, hash, transfer, or verification as unstable and not verified.
* Dispose streams, file handles, locks, timers, and other resources correctly.
* Make ownership of streams and disposable objects clear.

### File and Path Handling

* Use streaming APIs for file hashing, copying, comparison, and verification.
* Do not load unbounded or user-supplied file payloads into memory in production paths.
* Normalize and validate paths before safety-sensitive use.
* Do not allow path traversal, unsafe relative paths, unexpected root changes, or bypass of allowlists/restricted roots.

## Hashing, Verification, and Finalization

* When a workflow distinguishes attempted work, copied work, queued work, verified work, committed work, published work,
  or finalized work, those states must remain distinct.
* Do not report verified, committed, finalized, published, or successful work unless the contractually required proof
  actually happened.
* Copy completion, queue acceptance, API acceptance, database write success, or process exit does not automatically prove
  end-to-end success unless the contract explicitly says so.
* Hash/checksum algorithm choice must be explicit where safety depends on it.
* Hash/checksum contracts must state what was proven.
* Destination-local verification must occur before finalization where required by the workflow.
* Source-changed-during-read cases must not create false success.
* Staged payloads must not be finalized before required payload and metadata are durable.
* Ready markers must not make incomplete work appear complete.
* Finalization must not hide partial failure.
* Retry, resume, and cancellation must preserve truthful durable state.
* A hash proves only the property stated by the contract. A content hash can prove that two byte streams match the
  hash input. It does not prove authenticity unless the hash is protected by a trusted channel, signature, HMAC, or
  equivalent trust mechanism.
* Use SHA-256 or stronger for safety-relevant content hashing unless a compatibility contract requires otherwise.
  Do not use MD5 or SHA-1 for safety/security decisions.
* When adversarial tampering is in scope, use an authenticity mechanism such as HMAC or digital signatures rather than
  an unkeyed checksum alone.

## Errors, Logging, and Results

* Prefer explicit failure reporting over silent success.
* Do not swallow exceptions in ways that hide failure or produce false success.
* Avoid overly broad catch blocks unless they add useful context and preserve truthful outcome reporting.
* Record per-file and per-action errors where practical.
* Do not allow one per-file failure to abort the entire job unless the failure is structurally blocking.
* Keep error/result artifacts inspectable.
* Include enough diagnostic context to understand what failed, where, and why.
* Logs and reports should not contradict durable result artifacts.
* Partial success must be represented as partial success, not success.

## Logging, Observability, and Privacy

* Use structured logs for relevant identifiers and dimensions, such as operation id, request id, correlation id,
  user/account/tenant id, resource id, job id, endpoint id, path/URI, operation, phase, attempt, duration, size,
  algorithm, and result category.
* Choose identifiers that let a developer or operator correlate logs, durable artifacts, UI messages, telemetry,
  and user reports.
* Logs, durable artifacts, and UI messages should use consistent identifiers so a user or developer can correlate
  what happened.
* Do not log secrets, credentials, access tokens, private keys, or file contents.
* Treat file paths and file names as potentially sensitive. Include them when needed for diagnosis, but avoid
  unnecessary duplication and consider redaction for shareable reports.
* High-volume per-file logging should be bounded, sampled, summarized, or written to appropriate artifacts so normal
  logs remain usable.

## Persistence and Artifacts

* Choose artifact formats by consumer and stability requirement: JSON for durable machine-readable state, JSON Lines
  for appendable/event-style records, and Markdown/HTML for human-readable reports.
* Be careful changing artifact formats once real jobs exist.
* Consider versioning and migration for durable formats.
* Durable artifacts should reflect what actually happened, not what should have happened.
* Do not overwrite or discard diagnostic information needed to understand failures.
* Keep generated artifacts deterministic enough to compare and test where practical.
* Preserve compatibility unless a format change is explicit and documented.

## Serialization and Durable Formats

* Use JSON for durable machine-readable state, JSON Lines for appendable event streams, and Markdown/HTML for
  human-readable reports.
* Durable artifacts should include a schema or format version when future migration is plausible.
* Parsing of durable or external JSON should be strict where ambiguity can affect safety: unknown required fields,
  duplicate properties, malformed values, and unsupported enum values must not silently produce valid business state.
* Serialization settings are part of the contract. Changing naming, enum representation, case sensitivity, null
  handling, duplicate-property handling, or required-field behavior is a format change and should be reviewed as such.

## Network and External Process Boundaries

* Network calls are fallible and must have explicit timeout, cancellation, retry, and result semantics.
* Do not create and dispose `HttpClient` per request. Use typed/named clients, `IHttpClientFactory`, or long-lived
  clients with an appropriate connection lifetime.
* Retries must be safe for the operation. Do not retry non-idempotent operations unless the contract makes replay
  safe.
* External process execution must capture exit code, stdout/stderr as appropriate, cancellation behavior, timeout
  behavior, and diagnostic context. Do not invoke a shell or concatenate command strings when structured argument
  passing is available.

## Configuration and Options

* Configuration is external input and must be validated before use.
* Prefer strongly typed options for related settings. Validate options at startup or before first use when invalid
  settings would cause misleading behavior, data loss, security bypass, or late job failure.
* Do not pass raw configuration objects deep into domain or workflow logic. Convert external configuration into
  validated application models at the boundary.
* Defaults must be explicit. Do not let missing configuration silently imply risky behavior.

## UI Code Boundaries

* When a project has a UI, keep UI code focused on presentation state, user interaction, commands, navigation,
  validation display, and coordination with application abstractions.
* UI code should request, control, and observe work. Application, domain, service, or workflow code should execute
  durable work, backend processing, transfer, hashing, verification, persistence, external calls, and finalization.
* UI state should expose typed state plus display text when needed.
* UI bindings should not force business or workflow state to become strings.
* UI state must not regress because of stale, partial, or out-of-order refresh data unless the contract explicitly
  allows that.

## WPF-Specific Code

* For WPF projects, use MVVM unless the project profile defines another pattern.
* Keep ViewModels focused on UI state, commands, presentation logic, and interaction with application abstractions.
* Code-behind should remain limited to WPF-specific mechanics that are awkward or inappropriate in the ViewModel.
* ViewModels should not perform backend execution work such as transfer, hashing, verification, finalization, durable
  job execution, or endpoint processing.
* Preserve user-visible behavior unless a behavior change is explicitly requested.
* Be careful with threading, dispatching, collection updates, command state, progress updates, and cancellation.
* ViewModels should expose typed state plus display text when needed, for example `Status` as an enum and `StatusText`
  for binding.

## Comments and XML Documentation

* Give each authored C# class, interface, enum, and record a short `//` header explaining its responsibility and why it exists. Include nested types, authored migrations, and test helpers.
* Put a short `//` comment above a public method when its purpose or caller expectations need explanation. Cover meaningful side effects and guarantees. A trivial method with a clear name and body can stand on its own.
* Use inline comments to explain non-obvious algorithms, transformations, invariants, data ownership, and ordering decisions. Explain which constraint a future change needs to preserve and why.
* Use concise XML documentation when IntelliSense or generated API documentation needs to expose an important public contract or safety guarantee.
* Review affected comments and data-flow descriptions whenever behavior, data ownership, or sequencing changes. Update or remove stale explanations in the same change.

## Tests

* Add or update tests for non-trivial behavior changes, bug fixes, parsing, validation, data transformation,
  contracts, safety checks, and architectural seams.
* Prefer tests that assert observable behavior rather than implementation details.
* Include edge cases, failure paths, cancellation paths, retry/resume paths, and boundary conditions where relevant.
* Use characterization tests before refactoring risky behavior.
* Do not rely on build success alone for safety-sensitive changes.
* Keep tests readable and focused.
* Avoid excessive mocking when it hides behavior or makes tests brittle.
* Use integration or scenario tests when behavior crosses important layers or runtime boundaries.

## Build and Verification

Use the narrowest useful build/test/verification command for a change.

The project profile should define the common build, test, format, analysis, migration,
and verification commands.

Examples:

```powershell
dotnet build <solution-or-project>
dotnet test <solution-or-project>
dotnet format <solution-or-project> --verify-no-changes
```

* For focused work, prefer narrower commands when available, such as project-level builds or filtered tests.
* Documentation-only changes do not require a build unless source or project files changed.
* If source files or project files changed, run or recommend the relevant build/test command.
* Do not claim build, test, analysis, migration, verification, or manual inspection passed unless that exact
  verification was actually performed.
* If verification cannot be run, report why and state what remains unverified.

## Additional Review Checklist

For safety-relevant changes, reviewers should ask:

* Can this change produce false success, hidden partial failure, misleading state, data loss, or security exposure?
* Are success, partial success, failure, cancellation, skipped work, validation failure, not-found, unauthorized,
  conflict, and retry-exhausted states represented truthfully where they matter?
* Are bounded states typed rather than represented as internal strings?
* Are external inputs parsed, validated, authorized, and converted at the boundary?
* Are resource operations streaming, fallible, bounded, path-safe, transaction-safe, or retry-safe as appropriate?
* Is verification performed at the point required by the workflow contract?
* Are retry, resume, cancellation, timeout, shutdown, and repeated execution semantics explicit?
* Is operation-specific state isolated between calls, jobs, requests, users, tenants, sessions, and tests?
* Are logs and artifacts detailed enough to diagnose failure without leaking secrets or unnecessary personal data?
* Were the narrowest useful build/test/verification commands run or clearly reported as not run?
