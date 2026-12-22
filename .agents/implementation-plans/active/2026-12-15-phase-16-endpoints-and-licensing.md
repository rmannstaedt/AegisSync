# Phase 16 — Arbitrary endpoints

- **Status** Planned. Technical stages 16A–E and 16H are pending. 16F and 16G are suspended.
- **Created** 2026-12-15. **Updated** 2026-12-22.
- **Owner** Franz Ruben Mannstaedt · AegisSync
- **Plan** `.agents/implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md`

[Roadmap](../../../docs/AegisSync-ImplementationPlan.md) ·
[Community and Professional licenses](../../../LICENSE)

## Goal

Let an Orchestrator manage an arbitrary number of named endpoints. Each folder pair selects
two of them independently. A single job can contain A → B, B → C and C ↔ A on disjoint roots.
Preserve the reviewable, recoverable two-party transaction for each pair. Make setup
easier to repeat and diagnose. Endpoint registration must work independently of any
commercial system. The [project direction](../../../docs/AegisSync-ImplementationPlan.md#project-direction)
also applies to deployments that retain the original fixed pair.

## Decisions from the owner

- The desktop, CLI and Orchestrator carry no endpoint fee. The Professional base includes three
  endpoints. Each additional endpoint adds one place. Count a reused endpoint once, independent
  of jobs, sides, users, volumes, paths and transfer frequency. Direction changes cost nothing.
- Personal use includes routine synchronization. Nonprofits may run production for free.
  Education and genuine evaluation, including prospective employers, are free. Professional
  operations outside the free categories require paid coverage.
- Permit community forks with credit to Franz Ruben Mannstaedt. Distributed derivatives must
  provide corresponding source under the same Community terms. Reserve commercial distribution,
  derivative products and hosted services for separate agreements.
- The owner adopted Community 1.0 and Professional 1.0 in the root `LICENSE` on 2026-12-15.
  Community-only endpoints do not consume paid capacity. A mixed-use endpoint counts once.
  A Professional grant requires an accepted order, acceptance of the terms and payment.
- On 2026-12-22 the owner retained both licenses and suspended commercial infrastructure,
  payment enforcement and shop integration. The examples below describe the license terms
  only. They are outside the implementation, test matrix and technical release criteria.

| Deployment | Professional capacity required |
| --- | --- |
| All use within the Community License, any endpoint count | None |
| Two Professional endpoints, one mixed-use endpoint and one Community-only endpoint | Base, three places used |
| Professional A ↔ B, with any number of folder pairs | Base, one place spare |
| Professional A ↔ B and B ↔ C | Base, three places used |
| Add D to those three | Base plus one |
| 250 distinct commercial endpoints | Base plus 247 |

## Non-goals

No multi-master merge across three or more roots in a single pair, automatic replication chains,
new deletion policies, auto-discovery, remote shell, arbitrary remote file browser, hosted
checkout integration, licensing server or telemetry. No pricing, release, tag, storefront launch
or installation on customer machines in this plan. Keep the existing safety and performance
backlog. Publish measurements with existing tools. Optional diagnostic commands remain in Phase 17.

## Current problem and refactor verdict

RC1 stores left and right IDs in `FolderPair`, JSON profiles, plans and two-way bindings.
`EndpointIdentity` already normalizes IDs. Endpoint job roots and path mappings are keyed by ID.
These are reusable. The system still treats a side as a machine in multiple places.

| Current evidence | Consequence |
| --- | --- |
| `ManagedEndpointRoles`, `ProfileValidator`, `RunPreparationDirector`, `PlanExecutionAdmission` | The two fixed identities drive preparation and validation even when a profile contains IDs. |
| `EndpointWorkProtocol` (request schemas 2 and 3), `JobExecutionDispatchProof`, `FileTwoWayBaselineStore` | Arbitrary routes would fail validation or could pick up unrelated evidence if checks were simply removed. |
| `EndpointCoordinatedStagedExecutor`, `EndpointDeepVerificationService`, `OrchestratorControlDelivery`, `OrchestratorJobReconciliationService` | Dispatch, deep checks, control and recovery need the same approved pair identity. |
| `InstalledServiceConfiguration`, service `Program.cs`, installer roles and service registration | Both fixed names, accounts, spools and staging mappings are assumed during setup and startup. |
| `Directory.Build.props`, `installer/AegisSync.iss`, WPF project and `AboutWindow` | Both license texts ship together in `LICENSE` and appear offline. Preserve offline access. |

A targeted refactor is justified. Replace global side-to-machine resolution with an immutable
binding per reviewed pair. Keep the two sides, existing planners, signed file transport and
local verification. Removing the fixed-name checks without replacing their safety guarantees
would risk dispatching a reviewed removal to the wrong machine.

## Assumptions and related material

Recheck HEAD, working tree, active plans, live protocol versions and the following before execution.
The new design assumes Windows services, local operator control and file-based endpoint work.
The four existing active plans cover acceptance installation, recovery and the two one-way
directions. Preserve their historical evidence and track the outstanding tests independently.

- `AGENTS.md`, `README.md`, `docs/PROJECT-GUIDE.md` and the [implementation roadmap](../../../docs/AegisSync-ImplementationPlan.md).
- In `docs/` read `AegisSync-Design.md`, `AegisSync-Requirements.md`, `AegisSync-SystemArchitecture.md`,
  `AegisSync-ResumeRecoveryDesign.md`, `AegisSync-AcceptanceInstallation.md`, `AegisSync-Operations.md`,
  `AegisSync-CliReference.md`, `AegisSync-UIConcept.md` and `AegisSync-Performance-Evaluation-Design.md`.
  Follow `AegisSync-NumberedRules-Index.md` through BusinessRules, SafetyRequirements,
  QualityRequirements and UIBehaviour, especially job approval, service ownership and folder pairs.
- Under `.agents/context/` read architecture, decisions (especially ADR-017, ADR-021–024 and ADR-030–031),
  progress and HANDOFF. Under `.agents/standards/` read `architecture-principles.md`,
  `coding-standards.md`, `persistence-and-artifacts.md`, `service-and-job-design.md`,
  `ui-design-standards.md` and `ui-mechanics.md`.
- Use [plan-runner](../../skills/plan-runner/SKILL.md) for execution. Use `architecture-review`,
  `code-review`, `ui-review` and `documentation-refresh` at the checkpoints below. Refer to
  [the previous license plan](../completed/2026-12-11-beta-evaluation-license.md) for package parity.

## Desired end state and ownership

The following design is proposed for approval. The questions below identify the choices that
affect persisted data, permissions, operations or upgrade compatibility.

| Owner | Responsibility |
| --- | --- |
| Domain | Normalized immutable endpoint ID, ordered pair and side mapping, instance identity, and evidence invariants. No storage, cryptography providers or UI. |
| Application | Registration and retirement rules, pair binding and compatibility, validation, preparation, approval, jobs and recovery through ports. |
| Infrastructure | Protected atomic storage, identity and signature verification, path translation, work spools, history, reports and migration readers. |
| Orchestrator service | Authorized administration, current registry snapshot, admission, signing, dispatch, controls, reconciliation and status. |
| Endpoint service | Own its local identity, verify authorized requests and path restrictions, execute approved local work, publish evidence. No commercial policy or assignment decisions. |
| Presentation, WPF and CLI | Show authoritative state, edit drafts, submit operations and present actionable reasons. View models call Application ports. Installer provisions service roles. |

### Identity and durable state

| Authoritative record and producer | Consumers, validity and lifetime |
| --- | --- |
| Administrator provisions an instance. Orchestrator writes a versioned registry with ID, instance binding, editable name, configuration revision, service principal, spool, mapping, staging and trust references. | Resolve by ID and instance. Validate protected configuration before atomic publication. Keep old bindings and retirement records while any job, baseline, report or control depends on them. Protect secrets separately. |
| Job editor saves the pair ID, explicit ordered endpoint IDs and roots in the profile. Preparation captures resolved identities, both root proofs and relevant configuration revisions. | Review, plan revision, approval and admission use this snapshot. A label change preserves identity. A changed route, root, owner or trust binding requires fresh validation and Review. Unrelated registry edits must not invalidate an unaffected pair. |
| Orchestrator commits job receipt, immutable approved pair routes and dispatch proof, then publishes signed requests. | Endpoints verify intended recipient, peer, operation, side, item and path. Persist control targets for each operation. Restart reads committed routes. Never redirect work by using a current display name, profile default or replacement instance. |
| Endpoints publish manifests, progress, source proofs, intents, item states and results. Orchestrator verifies and journals them, then publishes baseline and reports. | Match job, pair, operation, route, side and root identity before use. Progress is advisory. Retain original evidence for recovery, audit and failed-payload inspection. Cleanup requires ownership proof and existing preview rules. |

Validate schema versions and reject unknown, ambiguous, stale or partial state before dispatch.
Publish changes durably before acknowledging them. A crash must leave an old or new valid
generation, or an explicit blocked state. A cleanup or reinstall must never silently
replace an endpoint identity or erase recovery evidence.

## Behavior-preserving boundary

- Keep saved job and pair identities, per-item direction and Skip, filtered folder semantics,
  compatible Refresh choices, checksum and Fast comparisons, verified one-way evidence and
  two-way baseline continuity. Preserve explicit removals, suspicious-change gates, reservation
  and capacity checks for storage, and fresh approval.
- A disconnected endpoint, unavailable drive, untrusted response or ambiguous mapping cannot
  prove absence. Preserve root continuity checks, independent verification, closed staging,
  destination-local checksum before finalization, durable failure evidence and cancellation.
- Preserve endpoint autonomy after dispatch. Removing a registration
  or closing the UI cannot revoke recovery, force success or cause silent resubmission.
  A license never authorizes filesystem access or overrides trust or safety decisions.
- Existing FIREBIRD ↔ AEGIS installations must have an explicit upgrade path. Preserve the
  supported local diagnostic CLI and the ability to inspect historical reports.

## Open questions

Collect the remaining technical decisions together before executing the affected stages.
Only D1 and D2 are active. Characterization in 16A needs neither answer. Resolve both
before provisioning in 16B. Record the owner's answers here.

| Decision and first dependent stage | Recommended answer | Alternative and consequence |
| --- | --- | --- |
| D1 · 16B–C. Who administers registrations and what binds an instance? | A workstation administrator provisions a protected local registry through the Orchestrator. Use a stable installation identity distinct from names, with separate pairing credentials and writer identity per endpoint. One trusting Orchestrator per endpoint initially. | Permit shared administrators or several Orchestrators per endpoint only with explicit isolation of credentials, work roots, reservations and control ownership. |
| D2 · 16B–D. Which upgrades and pair combinations are supported? | Keep two distinct endpoint identities per pair, even on one host. Require a coordinated, drained upgrade. Offer reviewed import of the exact legacy pair and preserve compatible verified history only with proof. | Supporting one endpoint on both sides or rolling upgrades adds separate authorization, overlap and recovery cases. Decide before fixing schemas. |

D3–D5 (offline assignment, enforcement and order variants) are suspended. D6 was resolved
by adopting both licenses. No pricing, sales channel, purchase or certificate decision
is required for any active stage. The previous commercial design and distribution notes
remain available in this file's Git history at `f29d0bc6`.

## Execution control and runner state

**Next stage when requested** 16A · Characterize the existing release. No implementation
or live acceptance is claimed. The only active sequence is **16A → 16B → 16C → 16D → 16E → 16H**.
Never enter 16F or 16G automatically or ask for their decisions. Only an explicit change
of direction by the owner can reopen them.

Use `plan-runner` for requested stages. Carry forward settled decisions. Ask together for the
remaining material choices affecting the requested scope. Independent characterization can
proceed without those decisions. Review the evidence at each stage. Unless a stage says
otherwise, continue automatically when checks pass, the next decisions are resolved and the
next prerequisites hold. Hold dependent work on an unmet gate. Log verification, deviations,
open risks, documentation changes and the next stage after each step.

Each stage inherits the preservation rules above. Update the named documentation and manual
tests as its behavior becomes real. Run the build and focused tests below after each code
change. Roll back to the preceding verified code and compatible test configuration if a stage
fails. For deployed or durable changes, follow the stricter rollback rules below.

## Implementation stages

### 16A — Characterize the fixed pair

**Test and architecture review · Pending · No new decision required**

- Trace fixed names, side assumptions and implicit defaults from profile parsing to cleanup.
  Include service configuration, endpoint trust, plans, CLI, preparation, control delivery,
  deep verification, maintenance, job history, installer scripts and test launch profiles.
- Freeze sanitized RC1 and legacy 0.98 fixtures for omitted and explicit IDs, both directions, a two-way
  baseline, verified one-way history, submitted and interrupted jobs, proofs, reports and a
  denied endpoint. Include an endpoint change between Review and submission.
- Extend `InstalledServiceConfigurationTests`, `EndpointWorkProtocolContractsTests`,
  `RunPreparationDirectorTests`, `TwoWayBaselineTests` and service recovery tests. Prove the
  existing two-host paths succeed and an unbound third ID cannot execute.
- **Gate** Run the baseline suite. Record the producer/reader matrix and fixture provenance
  in this plan. Review the topology with `architecture-review`. No production changes.
  Replace incorrect fixtures before proceeding to 16B.

### 16B — Register and provision endpoints

**Implementation · Pending · D1 and D2**

- Extend Domain topology, Application registry operations, Infrastructure persistence,
  `InstalledServiceConfiguration`, service composition, `installer/Configure-Service.ps1`,
  role templates and `AegisSync.iss`. Provide generic endpoint installation with unique service
  binding, registration, list, rename, health, retirement and replacement. Retain the old pair
  as checked upgrade inputs and development examples.
- Validate canonical IDs, display names, principal, instance proof, spool isolation, path
  mappings and approved staging locations. Protect privileged registration separately from
  ordinary job control. Authenticate pairing before accepting work. Reject collisions, cloned
  identities, unknown credentials, wrong writers, stale registrations and unsafe shared spools.
  Give each endpoint access only to its own work and the required peer evidence and staging.
- Exercise real configuration persistence, authorization denial, concurrent registration,
  interrupted writes, restart and replacement. Prove an unknown endpoint stays unusable and
  an offline endpoint cannot be silently replaced. Keep new routes unavailable to production
  until admission and recovery are complete.
- **Gate** Review trust boundaries and least-privilege mappings. Document the registry and
  installation contract in SystemArchitecture and AcceptanceInstallation. Restore the saved
  configuration only before new work exists. Continue to 16C on configuration and trust tests.

### 16C — Bind profiles, preparation and history to the selected pair

**Implementation and migration · Pending · D1 and D2**

- Update `FolderPair`, `ProfileValidator`, `JsonProfileRepository`, plan readers/writers,
  `RunPreparationDirector`, `PlanRevision`, `TwoWayReviewService`, baseline stores, one-way
  proof lookup and performance history. Separate immutable IDs from mutable display names.
- Import legacy blanks only from recognized old profiles into a confirmed FIREBIRD/AEGIS
  mapping. Preserve profile and pair IDs. Reject unknown, partial, retired or ambiguous
  bindings in new data. Preview migration, back up originals and make repeat imports idempotent.
- Group scan and selective hashing by endpoint, pair context and side. Give each root the correct
  path translation. Validate manifest ownership. Isolate cache entries, transfer estimates,
  baseline generations and Review choices across pairs, including identical relative paths on
  different machines. A changed instance must never inherit deletion authority.
- Test A–B, B–C and C–A with disjoint paths and repeated names. Verify Checksum, Fast,
  folder overrides, filters, Refresh, rename and changing an endpoint between Review and Run.
  Test save, reload, malformed profiles, lost drives and old history without continuity proof.
- **Gate** Compare persisted state and Review with 16A fixtures. Document compatibility in
  Design and ResumeRecoveryDesign. Roll back test profiles from untouched copies. Hold 16D
  on any cross-pair proof reuse or change to a previously approved action.

### 16D — Route signed work and recover it safely

**Implementation and safety review · Pending · D1 and D2**

- Update `PlanExecutionAdmission`, `JobAdmissionService`, `PlanSafetyGuard`, the endpoint
  protocol, `JobExecutionDispatchProof`, staged executor, Mirror and two-way operations,
  file work clients, deep verification, control delivery, reconciliation and cleanup.
- Bind and sign the concrete ordered endpoints, instance revisions, peer, roots and actual
  direction for every operation. Use explicit new versions for changed wire or durable
  meanings. Validate incoming requests and resulting evidence against the same approved
  binding. Reject wrong recipients, replayed results and unsupported versions before mutation.
- Under the admission gate recheck approval, identity, all roots, competing reservations,
  storage aliases, staging and available disk space across the entire job. A shared physical path must
  remain protected even when visible under two endpoint IDs. Block unsafe overlap and
  unprovable routes. Never silently skip an unavailable selected endpoint.
- Persist exact per-operation routes. Address pause, resume, cancellation, retry and recovery
  only to those routes. Bound health polling and fan-out. An unused offline endpoint must not
  block unrelated healthy jobs. Preserve unresolved reservations and existing safety gates.
- Test with real spools and multiple service processes. Include mixed directions, approved
  deletions, wrong peer proof, forged writer, replay, unauthorized roots, interrupted source
  publication, receiver restart during finalization, missing dispatch proof and Orchestrator
  restart after dispatch. Assert exactly one finalization and correct per-endpoint reports.
- **Gate** Run `code-review` and `architecture-review` against stored evidence. Update service,
  safety and recovery docs. Stop on misrouting, unsigned work, loss of restart ownership or
  false success. Drain before restoring any old service set. Continue to 16E when safe.

### 16E — Expose endpoint selection and administration

**Implementation and UI review · Pending · D1–D2 and verified routing**

- Extend the local control contracts and clients, CLI, WPF endpoint administration, profile
  editor, Jobs, New Job, Review, history and reports. Show authorized operations, endpoint
  names, health and unambiguous IDs. Keep credential entry in protected provisioning.
- Provide separate left and right endpoint selectors for each folder pair. Read and save IDs.
  Show endpoint and path together in Review, warnings and approval. Keep the four existing
  column headers. A rename updates current labels without retargeting old reports. Stale
  asynchronous responses must not mutate a different selection or an abandoned edit.
- Exercise add, copy, rename, remove, Save, discard, reopen, Refresh and Run again in
  `ProfileEditorViewModelTests`, wizard, WPF and CLI contract tests. Verify distinct routes
  after reload, missing-endpoint guidance, keyboard access and denied administration.
  Check text and JSON output, exit codes and absence of secrets.
- **Gate** Run `ui-review` and update UIBehaviour, UIConcept, PROJECT-GUIDE and CliReference.
  Roll back clients together with incompatible contracts. Confirm persistence and visible
  state agree. Continue directly to 16H when verification passes.

### 16F — Commercial licensing infrastructure

**Suspended.** No entitlement model, certificate tooling, issuance or import. Continue
to distribute the existing license texts. This stage is outside technical acceptance.

### 16G — Endpoint payment enforcement

**Suspended.** No paid assignments, seat counters, mode selectors or payment checks.
Keep endpoint identity, pairing, operator authorization and storage checks intact.
Neither suspended stage is a prerequisite for 16H.

### 16H — Prepare the release and verify the whole system

**Verification, review and documentation · Pending · Follows 16E**

- Use isolated candidate builds and disposable endpoint identities. Run the full matrix below. Check
  installer registration, upgrades, uninstallation and offline About visibility. Reconcile
  `AGENTS.md`, standards, architecture, requirements, numbered catalogs, CLI, guides, context,
  roadmap and solution navigation with actual supported behavior. Keep unrelated acceptance
  work open. Update the user walkthrough with the actual UI and installer fields.
- Verify the README links to the root `LICENSE`. Check that publish outputs, NuGet packages,
  the installer and the offline About dialog supply both complete licenses from that file.
  A shop account, live purchase or connection to a storefront must not be required for testing.
- **Gate** Record `code-review`, `architecture-review`, `ui-review` and `documentation-refresh`
  results. Distinguish implemented, locally verified, live-accepted and published.
  Hold a defective candidate and preserve evidence. No automatic release, sale, change of
  terms or handoff to Phase 17.

## Risks, review stops and rollback

| Risk | Required evidence before proceeding |
| --- | --- |
| Wrong machine receives an overwrite or deletion | Bind both identities and root proofs through preparation, revision, admission, signing and verification. Swap machines after Review and verify zero dispatch. |
| A mislabeled or compromised endpoint can act for a peer | Reject wrong-principal, wrong-recipient, stale-instance and wrong-route requests and evidence with real file permissions and protected pairing. |
| Cross-version execution reinterprets an old pair | Upgrade matrix below, checked import, no silent fallback and read-only access to retained history. |
| An old installation reconnects after replacement | Reject stale instance evidence. Exercise interrupted retirement, duplicate registration and a restart with pending controls. |
| Polling all configured peers delays a two-party job | Measure with 2, 3 and 250 registered identities. Bound queues, active operations and polling. Compare latency, peak memory and fairness with 16A. No fixed product limit implied by a test size. |

### Proposed compatibility matrix

| Producer and consumer | Handling |
| --- | --- |
| Matched RC1 or legacy 0.98 components | Finish existing work using the original binaries, settings and spools before upgrade. |
| Legacy profile, verified baseline or report read by Phase 16 | Import from a backup only after a mapping preview and validation. Preserve original IDs and history for the same proven roots. Where proof is insufficient, require a fresh comparison and explicit Review. Never infer a deletion from lost history. |
| Matched Phase 16 components | Use explicit, versioned pair bindings and tested capabilities. Check compatibility before preparing or dispatching work. |
| Mixed versions, old uncommitted approvals, unsupported active operations or damaged artifacts | Reject incompatible live work. Drain or recover with the original matched set. Re-prepare old uncommitted plans. Keep evidence, receipts and pending controls. Never reinterpret signed work. |

Before upgrading, block new admissions, confirm quiescence from jobs, queues and endpoint spools,
and back up the matching binaries, protected settings, registry, profiles, baselines, jobs and
reports. Before new work is accepted, restore the matching pre-upgrade set if validation
fails. After commitment, reconcile with the matching new workers before any downgrade. Preserve
post-upgrade history and actual file changes. Restoring stale job state over changed files is
unsafe. Stop and investigate any unresolved operation or incompatible downgrade.

## Overall verification strategy

From the repository root, use a supported .NET 11 SDK and a disposable Windows test environment.
Use [automated acceptance](../../standards/automated-review.md) for all active stages.
Before implementation run `pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode Preflight`.
Build and run focused tests while iterating. Run `pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1`
after each meaningful change or stage, resolve blockers and retain matching review evidence.
Use the full suite for integrated closure. For separate build and test diagnostics use

```powershell
dotnet build AegisSync.slnx -c Release -nodeReuse:false
dotnet test AegisSync.slnx -c Release --no-build -nodeReuse:false
```

For an authorized interactive desktop session, in a fresh PowerShell process run the opt-in suite.

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = '1'
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -c Release --no-build -nodeReuse:false
```

Run Domain tests for normalization and bindings, Application tests for routing, admission
and continuity, Infrastructure tests for actual filesystem publication and signatures, and
Service tests with named pipes, SMB, separate principals, interrupted processes and recovery.
Use CLI, Presentation and WPF tests for errors, navigation and persisted choices. Record skips,
build IDs, test fixtures and sanitized evidence. A simulated fleet cannot establish real network
or permission behavior.

## Final User Test Instructions

**Mandatory release acceptance · Pending.** These steps describe the proposed product after
implementation. They cannot be run against RC1 or 0.98. Update the wording and commands before closure.

1. Prepare four disposable Windows hosts or VMs A, B, C and D. Put the Orchestrator and desktop
   on A. Use matching candidate builds, separate service accounts, isolated shares, staging
   folders, work spools and a fresh jobs root. Keep a backed-up fixed-pair test deployment.
   Use only the isolated test LAN, disposable files and test identities.
2. Install and register A, B and C. Verify endpoint identity, name, writer and health in Settings.
   On the control machine run `aegissync maintenance check --format json` with the default selector.
   Compare the listed endpoint reachability with actual spools. Give each endpoint
   a distinctive name. Use A and B for the same practice copy as the RC1 walkthrough.
   Compare time to first verified copy, repeated setup entries and manual corrections.
3. In Jobs create disjoint pairs `AB` from A to B, `BC` from B to C and two-way `CA` between C and A, using the
   actual mapped folders on those hosts. Put a different `sample.txt` on the sending side of
   each, leaving its counterpart absent. Save, close and reopen. Check both endpoints and
   paths, prepare Review and run. Inspect hashes, source proofs, terminal results, per-pair
   reports and baseline identity. No file may arrive at an unrelated endpoint.
4. Edit one side of the two-way pair and compare again. Exercise Skip, filters and Refresh.
   Rename B and verify the binding survives. Prepare a disposable removal, then change the
   selected endpoint or replace its root before Run. Expect fresh Review and no dispatch.
   Disconnect C. Its required job must block safely. Settle that job, then check the separate A–B job.
5. Register D while A, B and C remain registered. Verify an A–D copy, settle the work,
   retire D and restart the services. Confirm retired D cannot receive new work or
   inherit another instance's history. Existing A–B operations must remain available.
6. Interrupt a large copy after dispatch. Stop the Orchestrator, restart the receiver
   and restore the Orchestrator. Confirm the committed job reconciles exactly once.
   Inspect reports and try Pause, Resume and cancellation on separate active runs.
   Repeat with a mispaired endpoint and expect rejection before unauthorized access.
7. Upgrade the drained fixed pair. Inspect the migration preview, saved names, roots,
   baseline continuity and historical report. Try a mismatched endpoint version. Confirm it
   cannot receive live work. Verify the approved license texts offline in About and installation
   files. Record which terms actually shipped with the candidate.
8. Keep the candidate build ID, sanitized maintenance output, job IDs, reports, per-endpoint
   `working`, `completed` and `failed` evidence and pass/fail results. Drain work, revoke test
   pairings, retire test endpoints and restore isolated VM snapshots after evidence capture.
   Do not clean live jobs, change production registrations or erase unresolved evidence.

## Follow-on reviews and documentation

Record review findings at 16A, 16B, 16D, 16E and 16H. Update the operating and development
guides as interfaces stabilize. Reconcile all stage results with the manual checklist before
archival. Keep pending live acceptance explicit in the roadmap and handoff even if implementation
is complete.

## Completion log

- 2026-12-15 · Created the plan and initial license drafts.
- 2026-12-15 · Owner adopted both licenses. Consolidated them in the root `LICENSE` and
  separated sales-channel checks from technical acceptance. Runtime work starts at 16A.
- 2026-12-22 · Revised the technical plan under [ADR-031](../../context/decisions.md#adr-031---prioritize-deployment-evidence-and-engineering-communication).
  Suspended 16F–G and decoupled technical acceptance from commercial work. No stage executed.
