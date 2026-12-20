# AegisSync Architecture Principles

Use this file when making or reviewing changes that affect structure, layer boundaries, ownership,
dependencies, runtime topology, safety guarantees, or maintainability.

AegisSync uses Clean/Layered Architecture, SOLID design principles, MVVM for WPF,
and service-based backend execution.

The goal is not architectural ceremony. The goal is a system whose responsibilities are clear,
safety guarantees are enforceable, and future changes can be made without guessing where behavior belongs.

## Core Architecture

Allowed dependency direction:

```text
Domain has no inward dependencies.
Application -> Domain.
Infrastructure -> Application + Domain.
Presentation -> Application + Domain.
Executable hosts compose Application + Infrastructure + Presentation as needed.
```

Dependency direction protects policy from implementation details.

Higher-level policy must not depend on lower-level technical mechanisms. Lower-level implementation must
not quietly become the owner of business, workflow, or safety policy.

## Layer Ownership

### Domain

Domain contains core domain concepts, domain rules, and invariants only.

Domain must not depend on:

* WPF;
* file-system APIs;
* JSON or JSONL persistence;
* Windows services;
* SMB;
* HTTP;
* named pipes;
* operating-system details;
* logging frameworks;
* dependency-injection frameworks;
* UI or CLI concerns.

Domain should remain understandable without knowing how AegisSync is hosted, displayed, persisted,
transferred, or executed.

### Application

Application owns:

* workflows;
* validation coordination;
* plan generation;
* sync policy;
* orchestration;
* verification coordination;
* finalization policy;
* report/result models;
* application-level safety gates;
* abstractions for external concerns.

Application decides what should happen and in what order.

Application may define interfaces for external capabilities, but it must not depend on concrete
Infrastructure or Presentation implementations.

### Infrastructure

Infrastructure implements technical details, including:

* filesystem access;
* hashing;
* JSON/JSONL persistence;
* manifest and artifact writing;
* endpoint-work artifact stores;
* endpoint-work roots;
* reports;
* OS-specific behavior;
* transport or host integration details.

Infrastructure must not decide sync policy.

Infrastructure may enforce low-level safety mechanics, but it must not become the owner of application
workflow decisions.

### Presentation

Presentation contains:

* WPF Views;
* ViewModels;
* commands;
* UI state;
* profile and folder-pair editing;
* plan review;
* filtering;
* progress display;
* report display;
* UI-specific interaction mechanics.

Presentation depends on Application abstractions rather than concrete Infrastructure.

Presentation may request work, display work, and control user interaction. It must not perform backend
execution work such as transfer, hashing, verification, finalization, durable job execution, or
endpoint processing.

### Executable Hosts

CLI, service host, and WPF executable are composition/execution hosts.

They may reference Application, Infrastructure, and Domain to wire the application.

Executable hosts should compose and run the system. They should not become owners of workflow policy
or domain rules.

## Runtime Topology

```text
FIREBIRD
  AegisSync UI
  AegisSync Service - orchestrator role
  AegisSync Service - endpoint role for FIREBIRD-local roots

AEGIS
  AegisSync Service - endpoint role
```

The UI controls and observes.

The Orchestrator service owns sync policy, approvals, safety gates, durable jobs, preparation
coordination, progress aggregation, recovery, and reports.

Endpoint services own local file stats, enumeration, hashing, verification, finalization, failed
payload handling, and endpoint result artifacts for their assigned roots.

The supported service roles are `orchestrator` and `endpoint`. Architecture work should use
Orchestrator and Endpoint terminology consistently.

Runtime topology and communication boundaries must remain explicit, intentional, and safe,
including which components may call, command, observe, or mutate which other components.

## Runtime Ownership

### UI / Control Surface

The UI may:

* create and edit profiles;
* request scans and plans;
* review plans;
* approve or reject proposed work;
* observe progress;
* display reports and results.

The UI must not:

* perform backend execution;
* bypass Application workflow;
* directly finalize endpoint work;
* silently perform destructive operations.

### Orchestrator Service

The orchestrator service owns approved job execution and coordination.

It may:

* execute approved plans;
* coordinate endpoint-local work;
* submit approved endpoint work;
* track progress;
* collect results;
* produce durable job outcome artifacts.

It must not:

* bypass plan-before-execution;
* bypass suspicious-batch gates;
* treat copy completion as verification;
* invent endpoint success without endpoint proof.

### Endpoint Service

The endpoint service owns endpoint-local execution, verification, and finalization for approved staged work.

It may:

* receive approved work from trusted/paired orchestrators;
* process staged payloads;
* verify local content;
* finalize local endpoint changes;
* report endpoint-local success or failure.

It must not:

* execute arbitrary remote commands;
* accept work from untrusted orchestrators;
* touch paths outside allowlists or restricted roots when such policy is enabled;
* finalize incomplete or unverified staged payloads;
* report success without sufficient local proof.

## Workflow Invariants

These invariants must remain stable unless an explicit architecture decision changes them:

* Plans before actions.
* UI controls; services execute.
* Copy completion alone is not proof.
* Destination-local verification before finalization.
* No silent destructive operations.
* Two-way sync requires baseline state.
* Endpoint services accept work only from trusted/paired orchestrators.
* Endpoint services do not execute arbitrary commands.
* Optional restricted-path policy is available for deployments that need local root scoping.
* Suspicious mass-change plans are blocked or escalated before execution.
* Partial failure must be represented truthfully.
* Durable artifacts must reflect what actually happened, not what should have happened.

## Verification and Finalization Principles

AegisSync safety depends on truthful verification.

The design must preserve these principles:

* Verification must prove the intended content, not merely the existence of a copied file.
* Hash/checksum contracts must clearly state what was proven.
* Hash algorithm choice must be explicit where the safety guarantee depends on it.
* Source-changed-during-read cases must not create false success.
* Staged payloads must not be finalized before required payload and metadata are durable.
* Endpoint-work requests and results must not make incomplete work appear complete.
* Finalization must happen only after required local verification succeeds.
* Failures must be durable enough to diagnose later.
* Retry, resume, and cancellation must leave truthful state.

## Design Principles

Use SOLID to clarify ownership, not to add ceremony.

Good design in AegisSync should:

* make ownership obvious;
* make unsafe behavior hard to express;
* keep workflow policy above implementation details;
* keep implementation details below policy;
* keep UI mechanics separate from backend execution;
* keep verification and finalization guarantees explicit;
* make tests meaningful rather than fragile;
* make the next likely change safer.

Avoid both extremes:

* broad god-classes that own too many responsibilities;
* excessive micro-class fragmentation where a coherent concept is scattered across many tiny, overlapping classes.

A class, service, interface, or abstraction should exist because it expresses a real responsibility, boundary,
policy, substitution point, lifecycle, or test seam.

It should not exist merely because a pattern suggests it.

## Abstraction and Decomposition Principles

A consumer that needs durable evidence must require that capability in its constructor.
For example, maintenance requires `IActiveJobInventory`. A best-effort list in a view can
omit unavailable rows. Substituting it for complete inspection could hide a writer.
Keep one adapter when several roles use the same underlying resource. Specify in the
contract which optional observations may be rebuilt, and exercise behavior shared by
production adapters and test doubles with the same boundary cases.

Before introducing a new abstraction, ask:

* What responsibility does this abstraction own?
* Which layer owns it?
* What policy or boundary does it protect?
* What guarantee does it express?
* What substitution or testing need does it satisfy?
* Would the code be clearer with this abstraction, or only more indirect?

Before splitting a class, ask:

* Are there multiple reasons to change?
* Is there a real boundary between the responsibilities?
* Will the extracted part be independently meaningful?
* Will callers become simpler or more complicated?
* Will the workflow become clearer or more scattered?

Before consolidating classes, ask:

* Do these classes represent one concept that was falsely decomposed?
* Do they always change together?
* Do they have nearly identical inputs, outputs, names, or lifecycles?
* Is orchestration complex mainly because too many tiny collaborators must be stitched together?
* Would a cohesive component, class hierarchy, strategy family, or domain model express the design more clearly?

Small classes are acceptable when they have clear names, stable responsibilities, useful substitution points,
independent tests, or meaningful architectural boundaries.

Large classes are acceptable only when they represent a coherent responsibility and do not mix unrelated policy,
implementation, UI, persistence, and orchestration concerns.

## Dependency Injection Principles

Dependency injection is the normal composition mechanism, but it does not remove responsibility concerns.

Large DI constructors are design signals, not automatic findings.

A large constructor is acceptable when:

* the class is an explicit orchestrator or composition-facing service;
* dependencies are at appropriate abstraction levels;
* dependencies align with one coherent responsibility;
* collaborators are meaningful and stable;
* tests remain understandable.

A large constructor is suspicious when:

* dependencies come from many unrelated layers or concerns;
* some dependencies are only needed by one unrelated method;
* the class is coordinating work that belongs in another service;
* the dependency set reveals mixed ownership;
* the class is hard to test because it has too many behavior axes.

## Design Drift Checks

Apply the [automated acceptance rules](automated-review.md) at each implementation boundary.
One decision has one authority across normal execution, retry and recovery. Trace direct dependencies
and the meaning of the evidence each consumer accepts. A layer check alone cannot establish this.

Before accepting a structural change, check:

* Did Domain gain infrastructure, OS, WPF, transport, JSON, logging, dependency-injection, or filesystem concerns?
* Did Application gain concrete Infrastructure or UI implementation details?
* Did Infrastructure start making sync-policy, validation-policy, or workflow-outcome decisions?
* Did Presentation or WPF code-behind gain transfer, hashing, verification, finalization, persistence, or durable job execution logic?
* Did a ViewModel start depending directly on concrete Infrastructure?
* Did CLI code duplicate workflow policy that belongs in Application?
* Did endpoint code gain arbitrary command execution, bypass trusted-orchestrator authorization, or bypass restricted-path policy when enabled?
* Did orchestrator-side planning/submission bypass suspicious-batch safety gates?
* Did the change preserve the staged workflow and checksum proof model?
* Did a new abstraction make the code clearer, safer, or more testable, or only more indirect?
* Did decomposition create coherent components, or a proliferation of overlapping miniature services?
* Did consolidation improve cohesion, or did it create a broader mixed-responsibility class?
* Did the change make the next likely change easier and safer?
* Did the change preserve runtime topology and communication boundaries?

## Review Escalation

Use the appropriate review mode:

* Use `code-review` for concrete bugs, contract problems, unsafe implementations, local SOLID issues, test gaps, and coding-standard violations.
* Use `architecture-review` for layering, ownership, topology, workflow design, dependency direction, and broad design drift.
* Use `refactor-planning` before implementing structural changes.
* Use `documentation-refresh` when architecture, safety rules, runtime topology, or durable project state changes.

Do not turn an architecture concern into a broad rewrite without a refactor plan.

Do not turn a local code smell into an architecture finding unless it points to a larger ownership or
boundary problem.
