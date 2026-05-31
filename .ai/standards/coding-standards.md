# AegisSync Coding Standards

Use this file when writing, reviewing, or refactoring source code, tests, comments, and
implementation-adjacent documentation.

These standards exist to protect correctness, safety, maintainability, and future change.
They should not be applied mechanically or used to justify unnecessary rewrites.

## Platform and Framework

* Target .NET 10.
* Use `net10.0` for non-Windows libraries and console projects where possible.
* Use `net10.0-windows` for WPF/Windows-specific projects.
* Keep nullable enabled.
* Treat nullable warnings as meaningful contract signals unless there is a clear reason not to.
* Prefer current .NET APIs and project conventions.
* If the .NET 10 SDK is unavailable, report that clearly. Do not retarget or downgrade the project merely to pass a local build.
* Do not add, remove, or upgrade production dependencies without explaining why they are needed and what alternatives were considered.

## Code Shape

* Prefer classes, methods, and modules with one clear reason to change.
* Prefer cohesive design over both god-classes and excessive micro-class fragmentation.
* Prefer composition over inheritance unless inheritance expresses a real and stable “is-a” relationship.
* Keep interfaces narrow, meaningful, and use-case focused.
* Add abstractions only when they clarify ownership, isolate dependencies, protect a policy/detail boundary, create a meaningful
  substitution point, or remove real duplication.
* Do not add interfaces, factories, base classes, or helper layers merely because a pattern suggests them.
* Preserve existing patterns unless there is a clear correctness, safety, testability, maintainability, or ownership reason to change them.
* Prefer code that makes the next likely change safer and easier.
* Avoid boolean mode flags, broad optional-parameter sets, or vague “manager/helper” objects when they cause one method or class to
  perform several different jobs.
* Keep orchestration, validation, persistence, transformation, reporting, UI mechanics, and side effects separated when mixing them
  would obscure ownership or make testing fragile.
* Keep code easy to read, reason about, and change correctly.

## Dependency Injection and Service Lifetimes

* Use dependency injection as the normal composition mechanism.
* Constructor injection is preferred for required dependencies.
* Large DI constructors are design signals, not automatic findings.
* A large constructor is acceptable when dependencies are coherent, stable, at the right abstraction level, and aligned with one clear
  responsibility.
* A large constructor is suspicious when dependencies span unrelated concerns, reveal hidden orchestration, or make the class difficult
  to test meaningfully.
* Avoid captive scoped services, unintended singletons, or services holding mutable operation state.
* Prefer stateless services unless state is part of the service’s explicit responsibility.
* Operation-specific state must not leak between calls, jobs, sessions, tests, or users.
* Register services with lifetimes that match their state, resource ownership, and intended usage.

## Contracts and Result Models

* Method names, interface names, parameter names, and result names should accurately describe behavior and guarantees.
* Avoid names that overpromise, such as `Verify`, `Ensure`, `Commit`, `Finalize`, `Safe`, `Atomic`, or `Complete`, unless the
  implementation actually provides that guarantee.
* Prefer explicit result models over ambiguous boolean return values when multiple outcomes matter.
* Distinguish success, partial success, failure, cancellation, skipped work, validation failure, and not-found cases where those
  states matter.
* Contracts should define what happens for null, empty, missing, duplicate, malformed, unsupported, unknown, or future values.
* Failure information should be durable and detailed enough for later diagnosis.
* DTOs and result models must preserve information needed by later stages.
* Multiple implementations of the same interface must provide compatible behavior.
* Callers should not rely on assumptions that are not expressed by the contract.
* If an operation may be retried, resumed, repeated, cancelled, or partially completed, the contract should make those semantics clear.

## Nullability and Validation

* Use nullable annotations honestly.
* Do not silence nullable warnings without understanding the underlying contract.
* Validate external input at boundaries.
* Validate internal invariants where failure would otherwise create misleading state.
* Prefer guard clauses for invalid inputs when they clarify flow.
* Do not use `null`, empty strings, default enum values, or missing values as hidden control signals unless the contract explicitly
  defines them.
* Handle unknown or future enum values safely.

## Async, Cancellation, and Long-Running Work

* Use `async`/`await` correctly.
* Avoid blocking on asynchronous work with `.Result`, `.Wait()`, or equivalent patterns.
* Avoid fire-and-forget work unless its lifetime, error handling, and cancellation behavior are explicit.
* Use cancellation tokens for long-running scan, hash, copy, verification, finalization, service, and endpoint operations.
* Pass cancellation tokens through relevant call chains.
* Cancellation should leave durable state truthful and recoverable where durable state is involved.
* Do not report success for cancelled, partially completed, or unverified work.
* Avoid unobserved tasks and swallowed background exceptions.

## File, Path, and Stream Handling

* Use streaming APIs for file hashing, copying, and verification.
* Never load large file contents into memory.
* Treat filesystem operations as fallible.
* Handle missing files, missing directories, already-existing paths, permission-denied cases, locked files, long paths,
  and transient I/O failures where relevant.
* Normalize and validate paths before safety-sensitive use.
* Do not allow path traversal, unsafe relative paths, unexpected root changes, or bypass of allowlists/restricted roots.
* Consider casing, symlinks, junctions, reparse points, and network-share behavior where relevant to safety.
* Capture file size and modified timestamp before and after reads where file stability matters.
* Treat files that change during scan, hash, transfer, or verification as unstable and not verified.
* Dispose streams, file handles, locks, timers, and other resources correctly.
* Make ownership of streams and disposable objects clear.

## Hashing, Verification, and Finalization

* Hash/checksum algorithm choice must be explicit where safety depends on it.
* Hash/checksum contracts must state what was proven.
* Copy completion alone is not verification.
* Destination-local verification must occur before finalization where required by the workflow.
* Do not report verified success unless the intended content was actually proven.
* Source-changed-during-read cases must not create false success.
* Staged payloads must not be finalized before required payload and metadata are durable.
* Ready markers must not make incomplete work appear complete.
* Finalization must not hide partial failure.
* Retry, resume, and cancellation must preserve truthful durable state.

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

## Persistence and Artifacts

* Prefer JSON, JSON Lines, Markdown, and HTML where appropriate.
* Be careful changing artifact formats once real jobs exist.
* Consider versioning and migration for durable formats.
* Durable artifacts should reflect what actually happened, not what should have happened.
* Do not overwrite or discard diagnostic information needed to understand failures.
* Keep generated artifacts deterministic enough to compare and test where practical.
* Preserve compatibility unless a format change is explicit and documented.

## UI and WPF Code

* Use MVVM for WPF.
* Keep ViewModels focused on UI state, commands, presentation logic, and interaction with Application abstractions.
* ViewModels must not perform backend execution work such as transfer, hashing, verification, finalization, durable job execution,
  or endpoint processing.
* Code-behind should remain limited to WPF-specific mechanics that are awkward or inappropriate in the ViewModel.
* UI should request, control, and observe work; services execute work.
* Preserve user-visible behavior unless a behavior change is explicitly requested.
* Be careful with threading, dispatching, collection updates, command state, progress updates, and cancellation.

## Comments and XML Documentation

* Keep comments selective and useful.
* Explain invariants, safety decisions, framework pitfalls, non-obvious intent, and architectural boundaries.
* Prefer comments that explain why, not comments that narrate obvious code.
* Remove or correct stale comments.
* Do not add decorative, repetitive, or line-by-line narration comments.
* Public contracts should have XML documentation when the guarantee is non-obvious, safety-relevant, durable, or relied on by other layers.
* XML documentation must not promise behavior the implementation does not provide.

## Tests

* Add or update tests for non-trivial behavior changes, bug fixes, parsing, validation, data transformation, contracts, safety checks,
  and architectural seams.
* Prefer tests that assert observable behavior rather than implementation details.
* Include edge cases, failure paths, cancellation paths, retry/resume paths, and boundary conditions where relevant.
* Use characterization tests before refactoring risky behavior.
* Do not rely on build success alone for safety-sensitive changes.
* Keep tests readable and focused.
* Avoid excessive mocking when it hides behavior or makes tests brittle.
* Use integration or scenario tests when behavior crosses important layers or runtime boundaries.

## Build and Verification

Use the narrowest useful build/test command for a change.

Common commands:

```powershell
dotnet build AegisSync.slnx
dotnet test AegisSync.slnx
```

For focused work, prefer narrower commands when available, such as project-level builds or filtered tests.

Documentation-only changes do not require a build unless source or project files changed.

If source files or project files changed, run or recommend the relevant build/test command.

Do not claim verification passed unless it was actually run.

If verification cannot be run, report why and state what remains unverified.
