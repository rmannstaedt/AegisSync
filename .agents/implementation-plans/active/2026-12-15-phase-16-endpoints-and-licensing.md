# Phase 16 — Arbitrary endpoints and endpoint-based licensing

- **Status** Active plan. Proposed design, awaiting decisions and implementation.
- **Created and last updated** 2026-12-15
- **Owner** Franz Ruben Mannstaedt · AegisSync
- **Plan** `.agents/implementation-plans/active/2026-12-15-phase-16-endpoints-and-licensing.md`

[Roadmap](../../../docs/AegisSync-ImplementationPlan.md) ·
[Community and Professional licenses](../../../LICENSE)

## Goal

Let an Orchestrator manage an arbitrary number of named endpoints. Each folder pair selects
two of them independently. A single job can contain A → B, B → C and C ↔ A on disjoint roots.
Preserve the reviewable, recoverable two-party transaction for each pair. Sell commercial
capacity by endpoint while keeping personal use, nonprofit operations, education and
evaluation free.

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
  Storefront selection is independent of development, packaging and technical acceptance.

| Deployment | Professional capacity required |
| --- | --- |
| All use within the Community License, any endpoint count | None |
| Two Professional endpoints, one mixed-use endpoint and one Community-only endpoint | Base, three places used |
| Commercial A ↔ B, with any number of folder pairs | Base, one place spare |
| Commercial A ↔ B and B ↔ C | Base, three places used |
| Add D to those three | Base plus one |
| 250 distinct commercial endpoints | Base plus 247 |

## Non-goals

No multi-master merge across three or more roots in a single pair, automatic replication chains,
new deletion policies, auto-discovery, remote shell, arbitrary remote file browser, hosted
checkout integration, licensing server or telemetry. No pricing, release, tag, storefront launch
or installation on customer machines in this plan. Keep the existing safety and performance
backlog. Diagnostics and finished-solution manuals move intact to Phase 17.

## Current problem and refactor verdict

The 0.98 beta stores left and right IDs in `FolderPair`, JSON profiles, plans and two-way bindings.
`EndpointIdentity` already normalizes IDs. Endpoint job roots and path mappings are keyed by ID.
These are reusable. The system still treats a side as a machine in multiple places.

| Current evidence | Consequence |
| --- | --- |
| `ManagedEndpointRoles`, `ProfileValidator`, `RunPreparationDirector`, `PlanExecutionAdmission` | The two fixed identities drive preparation and validation even when a profile contains IDs. |
| `EndpointWorkProtocol` (request schemas 2 and 3), `JobExecutionDispatchProof`, `FileTwoWayBaselineStore` | Arbitrary routes would fail validation or could pick up unrelated evidence if checks were simply removed. |
| `EndpointCoordinatedStagedExecutor`, `EndpointDeepVerificationService`, `OrchestratorControlDelivery`, `OrchestratorJobReconciliationService` | Dispatch, deep checks, control and recovery need the same approved pair identity. |
| `InstalledServiceConfiguration`, service `Program.cs`, installer roles and service registration | Both fixed names, accounts, spools and staging mappings are assumed during setup and startup. |
| `Directory.Build.props`, `installer/AegisSync.iss`, WPF project and `AboutWindow` | Both license texts ship together in `LICENSE` and appear offline. Runtime capacity tracking is pending. |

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
- Under `.agents/context/` read architecture, decisions (especially ADR-017 and ADR-021–023),
  progress and HANDOFF. Under `.agents/standards/` read `architecture-principles.md`,
  `coding-standards.md`, `persistence-and-artifacts.md`, `service-and-job-design.md`,
  `ui-design-standards.md` and `ui-mechanics.md`.
- Use [plan-runner](../../skills/plan-runner/SKILL.md) for execution. Use `architecture-review`,
  `code-review`, `ui-review` and `documentation-refresh` at the checkpoints below. Refer to
  [the previous license plan](../completed/2026-12-11-beta-evaluation-license.md) for package parity.

## Desired end state and ownership

The following design is proposed for approval. The questions below identify the choices that
affect persisted data, permissions, operations or customer terms.

| Owner | Responsibility |
| --- | --- |
| Domain | Normalized immutable endpoint ID, ordered pair and side mapping, instance identity, capacity arithmetic and evidence invariants. No storage, cryptography providers or UI. |
| Application | Registration and retirement rules, pair binding and compatibility, validation, preparation, approval, capacity decisions, jobs and recovery through ports. |
| Infrastructure | Protected atomic storage, identity and signature verification, path translation, work spools, history, reports and migration readers. |
| Orchestrator service | Authorized administration, current registry snapshot, serialized capacity assignment, admission, signing, dispatch, controls, reconciliation and status. |
| Endpoint service | Own its local identity, verify authorized requests and path restrictions, execute approved local work, publish evidence. No commercial policy or assignment decisions. |
| Presentation, WPF and CLI | Show authoritative state, edit drafts, submit operations and present actionable reasons. View models call Application ports. Installer provisions service roles. |
| Licensor | Issue versioned entitlements independently of the shipped application. Keep issuer credentials outside deployments and source control. |

### Identity and durable state

| Authoritative record and producer | Consumers, validity and lifetime |
| --- | --- |
| Administrator provisions an instance. Orchestrator writes a versioned registry with ID, instance binding, editable name, configuration revision, service principal, spool, mapping, staging and trust references. | Resolve by ID and instance. Validate protected configuration before atomic publication. Keep old bindings and retirement records while any job, baseline, report or control depends on them. Protect secrets separately. |
| Job editor saves the pair ID, explicit ordered endpoint IDs and roots in the profile. Preparation captures resolved identities, both root proofs and relevant configuration revisions. | Review, plan revision, approval and admission use this snapshot. A label change preserves identity. A changed route, root, owner or trust binding requires fresh validation and Review. Unrelated registry edits must not invalidate an unaffected pair. |
| Orchestrator commits job receipt, immutable approved pair routes and dispatch proof, then publishes signed requests. | Endpoints verify intended recipient, peer, operation, side, item and path. Persist control targets for each operation. Restart reads committed routes. Never redirect work by using a current display name, profile default or replacement instance. |
| Endpoints publish manifests, progress, source proofs, intents, item states and results. Orchestrator verifies and journals them, then publishes baseline and reports. | Match job, pair, operation, route, side and root identity before use. Progress is advisory. Retain original evidence for recovery, audit and failed-payload inspection. Cleanup requires ownership proof and existing preview rules. |
| Licensor issues entitlement. Administrator imports it. Orchestrator commits validated capacity, instance assignments and admission decisions. | Persist entitlement ID, revision, edition, covered versions, term and total capacity. Keep the signed original protected. Jobs retain the minimal admission record needed across restart. Exclude private keys and raw certificates from logs, plans, diagnostic exports and reports. |

Validate schema versions and reject unknown, ambiguous, stale or partial state before dispatch.
Publish changes durably before acknowledging them. A crash must leave an old or new valid
generation, or an explicit blocked state. Keep operational data separate from license data.
A cleanup or reinstall must never silently free a place or erase recovery evidence.

## Behavior-preserving boundary

- Keep saved job and pair identities, per-item direction and Skip, filtered folder semantics,
  compatible Refresh choices, checksum and Fast comparisons, verified one-way evidence and
  two-way baseline continuity. Preserve explicit removals, suspicious-change gates, reservation
  and capacity checks for storage, and fresh approval. Endpoint capacity is a separate check.
- A disconnected endpoint, unavailable drive, untrusted response or ambiguous mapping cannot
  prove absence. Preserve root continuity checks, independent verification, closed staging,
  destination-local checksum before finalization, durable failure evidence and cancellation.
- Preserve endpoint autonomy after dispatch. Losing an entitlement, removing a registration
  or closing the UI cannot revoke recovery, force success or cause silent resubmission.
  A license never authorizes filesystem access or overrides trust or safety decisions.
- Existing FIREBIRD ↔ AEGIS installations must have an explicit upgrade path. Preserve the
  supported local diagnostic CLI and the ability to inspect historical reports.

## Open questions

Collect the remaining technical decisions together before executing the affected stages.
Apply the adopted terms. Record implementation choices here. Storefront questions are separate.

| Decision and first dependent stage | Recommended answer | Alternative and consequence |
| --- | --- | --- |
| D1 · 16B–C. Who administers registrations and what binds an instance? | A workstation administrator provisions a protected local registry through the Orchestrator. Use a stable installation identity distinct from names, with separate pairing credentials and writer identity per endpoint. One trusting Orchestrator per endpoint initially. | Permit shared administrators or several Orchestrators per endpoint only with explicit isolation of credentials, work roots, reservations and control ownership. |
| D2 · 16B–D. Which upgrades and pair combinations are supported? | Keep two distinct endpoint identities per pair, even on one host. Require a coordinated, drained upgrade. Offer reviewed import of the exact legacy pair and preserve compatible verified history only with proof. | Supporting one endpoint on both sides or rolling upgrades adds separate authorization, overlap and recovery cases. Decide before fixing schemas. |
| D3 · 16F. How should offline installations reconcile endpoint assignments? | Follow Professional §3 across the holder's deployment. Record assignments locally and let the holder reconcile totals across offline Orchestrators. | Central enforcement or signed allocations would need extra coordination. Confirm the scope of the local diagnostic path separately from managed production. |
| D4 · 16F. What should the product enforce? | Explicit Community purpose declaration with no key or expiration. Offline signed Professional certificate. Refuse an excess assignment or uncovered new Professional operation and retain all existing covered assignments. | Advisory-only enforcement simplifies offline operation but relies entirely on compliance. Choose handling of lost certificates, reinstatement and any grace period. |
| D5 · 16F. Which order variants should certificate validation support initially? | Use the default perpetual grant for the purchased major version, including maintenance and minor updates, with test orders independent of a shop. Keep prices out of code. | Supporting other express order terms requires corresponding validation and recovery cases. Agree on those variants before issuing such certificates. |

### Commercial distribution follow-up

D6 is resolved for the repository. Both license texts are in force for copies supplied under
the root `LICENSE`. Use test entitlements throughout Phase 16. The following commercial
release checks do not block any implementation stage.

- Review the warranty, liability, breach, applicable-law and transfer clauses with Danish counsel.
  Check the mandatory exceptions in [Danish Copyright Act §§ 36–37](https://www.retsinformation.dk/eli/lta/2023/1093/pdf)
  and [EU Software Directive, Articles 4–6 and 8](https://eur-lex.europa.eu/eli/dir/2009/24/oj/eng).
  Preserve mandatory consumer remedies where applicable, including
  [Directive 2019/770, Article 22](https://eur-lex.europa.eu/eli/dir/2019/770/oj/eng).
- Confirm rights for both editions before accepting third-party changes into a commercial build.
  A community-only contribution needs separate clearance for rights outside its grant. Check
  dependency notices, the public project address, the [GitHub terms on forks](https://docs.github.com/en/site-policy/github-terms/github-terms-of-service#5-license-grant-to-other-users)
  and sample source and binary distributions. Describe this model as source-available.
- [Payhip seller terms, section 6](https://payhip.com/terms) describe personal, noncommercial
  end-user rights. Obtain written confirmation of how a separate Professional grant and endpoint
  additions can be sold through that checkout. Check the [buyer terms](https://payhip.com/terms/end-user)
  and retain order-time consent, version and entitlement evidence. If unresolved, keep sales
  through that channel pending or select another shop. Do not treat key delivery as acceptance
  of commercial terms.

## Execution control and runner state

**Next stage** 16A · Characterize the existing release. **Last runner update** None.
Every stage is pending. No implementation or live acceptance is claimed.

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
- Freeze sanitized 0.98 fixtures for omitted and explicit IDs, both directions, a two-way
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
  storage aliases, staging and capacity across the entire job. A shared physical path must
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
  state agree before 16F.

### 16F — Model Community and Professional entitlements

**Implementation and contract review · Pending · D3–D5**

- Implement the approved policy with pure Domain arithmetic and Application decisions.
  Define an issuer-side process separate from endpoint pairing. For the proposed offline
  design, sign a versioned certificate with a dedicated issuer key. Ship verification keys
  only. Define canonical encoding, allowed algorithms, key IDs, rotation, replacement and
  offline recovery. Use test keys only during development.
- Validate holder, entitlement ID, edition, release range, term, positive bounded quantity,
  revision and signature before committing an import. Reissued certificates give the new
  total. Reject stale or conflicting revisions. A failed import keeps the last valid state.
  A valid reduction must identify excess assignments explicitly, never evict arbitrary ones.
- Test Community exemptions, all rows of the capacity table, duplicate imports, additive
  purchases, tampering, malformed counts, overflow, wrong version, key rotation, interrupted
  writes and offline restarts. A license key from a shop is never an endpoint trust secret.
- **Gate** Review expected decisions and audit fields against the license examples. Document
  the entitlement format and issuer procedure. Roll back disposable certificates only.
  Continue to 16G after the contract review passes.

### 16G — Enforce capacity at admission and show it to operators

**Implementation and integration · Pending · D3–D5**

- Add administrator-only mode selection, assignment, retirement, certificate import and
  status through the Orchestrator. Show used, included, extra, available and excess counts,
  holder and covered version in Settings/About and CLI. Give precise remediation without
  exposing secrets. Community requires no paid certificate. Never fall back silently from
  Professional to Community after a verification error.
- Serialize assignment and admission against the same durable state. An existing assigned
  endpoint is reusable by multiple jobs. Check every route before the first commitment of
  a group, including queued, automated, retry and deep-verification entry paths. Revalidate
  uncommitted submissions after changes. Keep local diagnostic scope explicit.
- A fourth place requires an add-on. Reject excess new work before publishing any part.
  Preserve covered work, cancellation, reports, cleanup previews, previously committed retries
  and safe recovery even with an unreadable certificate. Require fresh ownership proof before
  reuse of a retired place. Offline controllers can verify only their local assignments.
  Show that limitation and provide an assignment inventory for reconciliation by the holder.
- Race two claimants for the last place. Test losing the certificate before and after receipt,
  add-on import while offline, duplicate assignments, reassignment, a removed endpoint returning,
  interrupted retirement, unauthorized changes, restart, and a 250-endpoint inventory with
  representative active pairs. Check bounded memory, poll rates, cancellation and responsiveness.
- **Gate** Run service, CLI and UI tests and repeat the trust review. Update BusinessRules,
  Operations and UIBehaviour. On failure suspend new affected admissions while maintaining
  recovery. Do not repair state by deleting the registry. Continue to 16H when verified.

### 16H — Prepare the release and verify the whole system

**Verification, review and documentation · Pending**

- Use isolated candidate builds and test entitlements. Run the full matrix below. Check
  installer registration, upgrades, uninstallation and offline About visibility. Reconcile
  `AGENTS.md`, standards, architecture, requirements, numbered catalogs, CLI, guides, context,
  roadmap and solution navigation with actual supported behavior. Keep unrelated acceptance
  work open. Update the user walkthrough with the actual UI and installer fields.
- Verify the README links to the root `LICENSE`. Check that publish outputs, NuGet packages,
  the installer and the offline About dialog supply both complete licenses from that file.
  A shop account, live purchase or connection to a storefront must not be required for testing.
- **Gate** Record `code-review`, `architecture-review`, `ui-review` and `documentation-refresh`
  results. Distinguish implemented, locally verified, live-accepted and legally approved.
  Hold a defective candidate and preserve evidence. No automatic release, sale, change of
  terms or handoff to Phase 17.

## Risks, review stops and rollback

| Risk | Required evidence before proceeding |
| --- | --- |
| Wrong machine receives an overwrite or deletion | Bind both identities and root proofs through preparation, revision, admission, signing and verification. Swap machines after Review and verify zero dispatch. |
| A mislabeled or compromised endpoint can act for a peer | Reject wrong-principal, wrong-recipient, stale-instance and wrong-route requests and evidence with real file permissions and protected pairing. |
| Cross-version execution reinterprets an old pair | Upgrade matrix below, checked import, no silent fallback and read-only access to retained history. |
| Lost capacity or duplicate assignment after a crash | Atomic protected records, serialized admission, idempotent imports and restarts at each publication boundary. |
| Offline certificate reuse across independent installations | Local enforcement cannot prove global uniqueness. Follow D3. Document the holder's reconciliation duty or require explicit signed allocations. |
| Polling all configured peers delays a two-party job | Measure with 2, 3 and 250 registered identities. Bound queues, active operations and polling. Compare latency, peak memory and fairness with 16A. No fixed product limit implied by a test size. |

### Proposed compatibility matrix

| Producer and consumer | Handling |
| --- | --- |
| Matched 0.98 components | Finish existing work using the original binaries, settings and spools before upgrade. |
| Legacy profile, verified baseline or report read by Phase 16 | Import from a backup only after a mapping preview and validation. Preserve original IDs and history for the same proven roots. Where proof is insufficient, require a fresh comparison and explicit Review. Never infer a deletion from lost history. |
| Matched Phase 16 components | Use explicit, versioned pair bindings and tested capabilities. Check compatibility before preparing or dispatching work. |
| Mixed versions, old uncommitted approvals, unsupported active operations or damaged artifacts | Reject incompatible live work. Drain or recover with the original matched set. Re-prepare old uncommitted plans. Keep evidence, receipts and pending controls. Never reinterpret signed work. |

Before upgrading, block new admissions, confirm quiescence from jobs, queues and endpoint spools,
and back up the matching binaries, protected settings, registry, profiles, baselines, jobs and
entitlements. Before new work is accepted, restore the matching pre-upgrade set if validation
fails. After commitment, reconcile with the matching new workers before any downgrade. Preserve
post-upgrade history and actual file changes. Restoring stale job state over changed files is
unsafe. Stop and investigate any unresolved operation or incompatible downgrade.

## Overall verification strategy

From the repository root, use a supported .NET 11 SDK and a disposable Windows test environment.
Run the relevant test projects after each stage. Use these commands for the full check.

```powershell
dotnet build AegisSync.slnx -c Release -nodeReuse:false
dotnet test AegisSync.slnx -c Release --no-build -nodeReuse:false
```

For an authorized interactive desktop session, in a fresh PowerShell process run the opt-in suite.

```powershell
$env:AEGISSYNC_RUN_UI_TESTS = '1'
dotnet test tests\AegisSync.Presentation.Wpf.Tests\AegisSync.Presentation.Wpf.Tests.csproj -c Release --no-build -nodeReuse:false
```

Run Domain tests for normalization, bindings and counts, Application tests for routing, admission
and continuity, Infrastructure tests for actual filesystem publication and signatures, and
Service tests with named pipes, SMB, separate principals, interrupted processes and recovery.
Use CLI, Presentation and WPF tests for errors, navigation and persisted choices. Record skips,
build IDs, test fixtures and sanitized evidence. A simulated fleet cannot establish real network
or permission behavior.

## Final User Test Instructions

**Mandatory release acceptance · Pending.** These steps describe the proposed product after
implementation. They cannot be run against 0.98. Update the wording and commands before closure.

1. Prepare four disposable Windows hosts or VMs A, B, C and D. Put the Orchestrator and desktop
   on A. Use matching candidate builds, separate service accounts, isolated shares, staging
   folders, work spools and a fresh jobs root. Prepare test-only base and four-place certificates,
   an invalid certificate and a backed-up 0.98 test pair. Disconnect Internet access while
   preserving the test LAN. Never use live data or production credentials.
2. Install and register A, B and C. Verify endpoint identity, name, writer and health in Settings.
   On the control machine run `aegissync maintenance check --format json` with the default selector.
   Compare the listed endpoint reachability with actual spools. Confirm the control roles use
   zero places. Switch to Professional and import the base certificate. Expect three of three
   places assigned. Add a second job for A and B. The total must stay three.
3. In Jobs create disjoint pairs `AB` from A to B, `BC` from B to C and two-way `CA` between C and A, using the
   actual mapped folders on those hosts. Put a different `sample.txt` on the sending side of
   each, leaving its counterpart absent. Save, close and reopen. Check both endpoints and
   paths, prepare Review and run. Inspect hashes, source proofs, terminal results, per-pair
   reports and baseline identity. No file may arrive at an unrelated endpoint.
4. Edit one side of the two-way pair and compare again. Exercise Skip, filters and Refresh.
   Rename B and verify the binding survives. Prepare a disposable removal, then change the
   selected endpoint or replace its root before Run. Expect fresh Review and no dispatch.
   Disconnect C. Its required job must block safely. The separate A–B job remains usable.
5. Attempt to assign D with three places in use. Expect a clear refusal and unchanged assignments.
   Reject a damaged certificate and preserve the valid one. Import the four-place replacement
   twice. Expect capacity four, not eight. Assign D, sync a disposable A–D pair, then retire D
   after settlement. Check that the freed place survives restart. In separate Community test
   profiles verify evaluation, personal, educational and nonprofit use with four endpoints and
   no key. Verify a Community-only endpoint consumes no paid capacity and a mixed-use one counts once.
6. In a separate Professional test run, interrupt a large copy after dispatch. Stop the
   Orchestrator, restart the receiver, simulate certificate loss and restore the Orchestrator.
   Check the committed job reconciles exactly once. Inspect reports and try pause, resume and
   cancellation on an active run. New uncovered work must wait for correction. Restore the
   certificate and verify no duplicate charge or transfer. Repeat with a mispaired endpoint.
   Require rejection before any unauthorized file access.
7. Upgrade the drained 0.98 lab pair. Inspect the migration preview, saved names, roots,
   baseline continuity and historical report. Try a mismatched endpoint version. Confirm it
   cannot receive live work. Verify the approved license texts offline in About and installation
   files. Record which terms actually shipped with the candidate.
8. Keep the candidate build ID, sanitized maintenance output, job IDs, reports, per-endpoint
   `working`, `completed` and `failed` evidence and pass/fail results. Drain work, revoke test
   pairings, retire test assignments and restore isolated VM snapshots after evidence capture.
   Do not clean live jobs, reset production licensing or erase unresolved evidence.

## Follow-on reviews and documentation

Record review findings at 16A, 16B, 16D, 16E, 16G and 16H. Update the operating and development
guides as interfaces stabilize. Reconcile all stage results with the manual checklist before
archival. Keep pending live acceptance explicit in the roadmap and handoff even if implementation
is complete.

## Completion log

- 2026-12-15 · Created the plan and initial license drafts.
- 2026-12-15 · Owner adopted both licenses. Consolidated them in the root `LICENSE` and
  separated sales-channel checks from technical acceptance. Runtime work starts at 16A.
