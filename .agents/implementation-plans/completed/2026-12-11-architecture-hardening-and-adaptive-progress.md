# Implementation Plan — Execution hardening and adaptive progress

- Status: Complete (2026-12-11). The owner accepted the shared-workstation verification gate.
  Physical H: acceptance is pending.
- Created: 2026-12-11
- Last updated: 2026-12-11
- Owner/context: Ruben / Codex, AegisSync 0.91 beta architecture review
- Plan file: `.agents/implementation-plans/completed/2026-12-11-architecture-hardening-and-adaptive-progress.md`

## Goal

Close every finding from the whole-application architecture review. Start by binding execution to the exact
reviewed plan and making overwrites fail safely. Then make dispatch, file finalization, control commands,
and completion recover across process and network interruptions. Use the resulting job state to report
progress and learn realistic ETAs during normal sync, including jobs with 500,000 files or transfers that
run for days or weeks.

## Assumptions and controlling decisions

- The working baseline is AegisSync 0.91 beta on .NET 11. Recheck the checkout, tests, and current artifacts
  before implementation. The four-process topology and layered dependencies are the foundation for this work.
- [Pause](../../../docs/AegisSync-ResumeRecoveryDesign.md#operator-pause-and-resume) interrupts active
  file work on receipt. Pause is durable. Resume can redo an interrupted stage and retains valid completed
  work. The UI distinguishes a pending request from an endpoint acknowledgment.
- Under [FR-041](../../../docs/AegisSync-Requirements.md#fr-041---ui-to-service-control), every user with
  access to the GUI on a shared workstation may submit, stop, clear, and edit jobs. Creator identity does
  not restrict those controls. Normal job approvals and owned-data cleanup rules apply to all operators.
- [Adaptive ETA](../../../docs/AegisSync-Performance-Evaluation-Design.md#28-adaptive-eta-from-normal-runs)
  learns from ordinary execution. Calibration runs and benchmarking are optional development or diagnostic
  work, outside the estimator's prerequisites.
- The owner confirmed there are no historical jobs. Use current-format durable job and queue records
  for the hardened stack. No migration or earlier-job compatibility is required. Retain test evidence.
- The [endpoint recovery plan](../active/2026-06-14-endpoint-autonomous-restore-recovery-plan.md) has completed
  implementation work and still records physical H: acceptance as pending. Preserve its evidence and
  claim no acceptance on its behalf. Run a single plan at a time. Stage 1 can proceed independently when
  requested, and Stage 13 repeats the relevant end-to-end recovery scenarios on the hardened stack.

## Scope and behavior to preserve

The UI remains an operator control surface. The Orchestrator owns policy, approved dispatch, durable run
state, and reports. FIREBIRD transfers and produces source evidence. AEGIS verifies and finalizes locally.
Keep the signed endpoint-work protocol, one-way source protection, explicit destructive approval,
suspicious-batch and destination-space checks, checksum verification, same-volume staging, and
inspectable action history. Preserve supported CLI workflows and existing archived reports.

The scope covers the supported sync modes and existing job workflow. New sync directions, byte-level
resume, more endpoint roles, a persistence replacement, and changes to the runtime or packaging are
outside this plan.

## Findings and completion evidence

| Review finding or product decision | Stages | Evidence required to close it |
|---|---:|---|
| Approved plan can change before dispatch. Unsupported direction and incomplete overwrite preconditions can reach execution. | 1 | A changed revision cannot borrow approval. Invalid actions fail before signing and again before a destination overwrite. |
| Partial group publication and Clear setup can strand or remove accepted work. | 2 | One durable admission per request. Faults and retries yield one group. Reset refuses affected pending work and stale previews. |
| Polling and execution can write competing action events. Weak evidence and report faults can yield inconsistent terminal results. | 3, 5, 10 | One writer per run, read-only status, validated evidence, and one revision for terminal state and both reports. |
| A verified destination move can lose its recorded outcome on restart. | 4 | Each tested crash point recovers the committed result or records an explicit ambiguous outcome without another destructive move. |
| Endpoint publication can stop halfway. A permanent source failure can leave AEGIS waiting forever. | 5 | Repeated publication converges on one operation per role. Failure closes the dependent row and allows siblings and reports to finish. |
| In-memory Pause and Cancel can be acknowledged while autonomous work continues. | 6 | Active I/O is interrupted on delivery. Pending requests survive restart. Paused and cancelled outcomes require acknowledgment. |
| Shared/elevated workstation controls, artifact ownership, and restricted path containment need enforcement. | 3, 7 | All eligible GUI operators can use the job controls. Service artifacts have scoped writers. Actual filesystem paths stay within policy. |
| An unavailable share can prevent startup. One slow job can delay unrelated completions. | 8 | Local controls start with a share offline. Healthy jobs and report publication progress independently. |
| CLI diagnostic executions share a recovery space with the service. | 9 | Orchestrator restart cannot take over a CLI run. CLI status and reports remain usable. |
| Polls replay journals, reopen plans, and cause unchanged waiting-state writes. | 10 | Bounded aggregate and row reads. Zero full plan/journal replay and zero payload opens during steady-state progress refreshes. |
| ETA should learn from normal runs and scale with mixed workloads. | 11 | Cold start, changing rates, large files, tiny files, pause, failure, and restart produce truthful estimates with bounded observation cost. |
| Wizard ownership is split between editing and live observation. HTTP handlers carry workflow policy. | 1–3, 10, 12 | Application owns admission and projections. Draft edits and retained run observation have independent lifetimes and tested handoff. |

## Ownership and lifetimes

| State | Authoritative owner and lifetime |
|---|---|
| Editable review and its approvals | Application review workflow. A draft can change. Submission freezes the exact approved revision, including its action decisions and override. |
| Accepted job/group and maintenance | Orchestrator admission and maintenance. One committed record per request identity. The queue is a delivery mechanism. |
| Published endpoint work and control | Orchestrator. Durable operation identities, authorization, delivery state, and latest operator intent survive process restart. |
| Staging, verified commit, and local result | Endpoint owning that operation. Durable proofs bind to the approved action and attempt. Endpoint telemetry is separate from success evidence. |
| Action transitions, final reports and job status | One logical Application writer per run, driven by the Orchestrator or by the CLI for its own jobs. One revision is published as the terminal result. |
| Live display and ETA | Read-only Orchestrator projections. Rebuildable checkpoints and bounded performance history can be discarded or rebuilt independently of approved work and audit records. |

Application owns policy and state transitions. Infrastructure owns Windows path enforcement, local control
transport, atomic artifact persistence, and durable cursors. Hosts compose and schedule. WPF and CLI
translate requests and display outcomes. Endpoint workers accept only authorized work addressed to them.

## Risks, rollout and execution control

- Before a write-format change, characterize active, failed, and completed current-format jobs in isolated
  fixtures. Keep existing test artifacts available for inspection. Use matching runtime components.
- Introduce versioned writes with readers and recovery tests first. Test restart at each publication
  boundary. Coordinate the Orchestrator and endpoint upgrade before enabling a new work protocol.
  Roll back a stage only after work produced under that stage has settled or a reader for its durable
  evidence is available. Preserve artifacts when recovery is uncertain.
- Use the repository [plan-runner](../../skills/plan-runner/SKILL.md) when implementation is
  requested. Each stage has a focused verification gate. Apply the repository's review stops when changing
  safety guarantees, public contracts, durable formats, or ownership. A failed gate leaves that stage open.
- Use isolated output if the acceptance stack holds build DLLs. Work on disposable job roots. Preserve
  evidence from the existing H: run and preserve user edits.

## Related documentation and skills

- [Project guide](../../../docs/PROJECT-GUIDE.md), [design](../../../docs/AegisSync-Design.md),
  [architecture](../../../docs/AegisSync-SystemArchitecture.md), [roadmap](../../../docs/AegisSync-ImplementationPlan.md),
  and [CLI reference](../../../docs/AegisSync-CliReference.md).
- [Requirements](../../../docs/AegisSync-Requirements.md), [safety](../../../docs/AegisSync-SafetyRequirements.md),
  [UI behavior](../../../docs/AegisSync-UIBehaviour.md), and [quality requirements](../../../docs/AegisSync-QualityRequirements.md).
- [Decisions](../../context/decisions.md), [architecture principles](../../standards/architecture-principles.md),
  [coding standards](../../standards/coding-standards.md), [persistence](../../standards/persistence-and-artifacts.md),
  [service and job design](../../standards/service-and-job-design.md), [UI standards](../../standards/ui-design-standards.md),
  and [UI mechanics](../../standards/ui-mechanics.md).
- Use `code-review` for safety and contract changes, `refactor-planning` for structural splits where
  the current tests reveal additional seams, `architecture-review` for the resulting ownership boundaries,
  `ui-review` for command and progress states, and `documentation-refresh` before closure.

## Runner state

- Next check: Run the [physical H: acceptance](#final-user-test-instructions).
- Last runner update: 2026-12-11. The owner directed closure of the shared-workstation verification
  gate after local verification. Stages 7 and 13 are complete.
- Review stops: The individual stages below name their review and automatic continuation rules.

## Implementation stages

### Stage 1 — Seal approved plans and validate execution inputs

- Stage type: Implementation and verification
- Status: Completed. Review resolved.
- User input required before stage: No
- Review stop: Yes, review approval binding and newly rejected inputs before continuing
- Automatic continuation: No at the review stop

- Put one Application admission/validation path behind single and group submission, file-queue admission,
  and local CLI execution. Use `WizardEngineService`, `NewJobWizardViewModel`, `SubmitProtocol`,
  `OrchestratorPlanSubmissionService`, and the existing plan readers and safety guard as entry points.
  Move workflow rules out of `OrchestratorHttpEndpoints`.
- Give Review a stable approved revision. Freeze its roots, direction, action IDs, decisions, execution
  preconditions, and safety override. Bind the override to the revision and the safety assessment it
  approved. Use a digest of a deterministic representation or stable bytes.
  Under service-owned storage, atomically publish a snapshot and approval reference before making it
  runnable. Check the reviewed revision at submission and on consumption. Worker recovery loads the
  immutable snapshot. The CLI diagnostic path treats its explicit plan submission as approval of those bytes.
- Validate supported modes and action types, safe root-relative paths, unique actions, source metadata, and
  destination size/timestamp preconditions for each overwrite. Retain the existing valid `VerifyOnly` path.
  Revalidate destination preconditions at signed endpoint and local execution boundaries before replacement.
  Require a fresh review when a submission lacks verifiable approval binding.
- **Verify** with `OrchestratorPlanSubmissionServiceTests`, `OrchestratorEngineHttpContractTests`,
  `EndpointWorkServiceTests`, and the CLI suite. Exercise file substitution both before and after acceptance,
  stale override, legitimate generated and imported plans, unsupported direction, and stale or missing
  overwrite preconditions. Assert that rejection produces no authorized destination write.
- **Preserve and close** valid plan review, Ignore decisions, destination-space/suspicious-batch checks,
  and source protection. Roll back the admission change
  as one unit after pending new-format work has settled. Record the versioning and rejected-input behavior
  in the requirements, CLI reference, and Stage 13 instructions.

The implementation binds review and dispatch to a SHA-256 revision of the execution-relevant plan.
Approval edits create a new scratch revision. A version 2 queue record points to its own
`<runId>.approved-plan.json` snapshot under the configured submit root. When a job is created, its
dispatch proof retains the revision and the safety assessment override when used. Stage 2 applies
the owner's current-format decision to queue readers and recovery.

#### Stage 1 result

- **Implementation.** `PlanRevision` and `PlanExecutionAdmission` centralize revision and input
  validation. The wizard and both HTTP submission routes carry the reviewed revision and the
  suspicious-batch assessment displayed in Review. `SubmitProtocol` and the CLI publish sealed
  snapshots. Orchestrator recovery checks the durable revision before redispatch. Endpoint and
  local finalization require and recheck the planned destination size and timestamp.
- **Review.** Snapshot cleanup tolerates an open reader and leaves the artifact for owned
  submit-queue cleanup in that case. The version 2 queue publication and job metadata additions
  are the durable contract for Stage 2.
- **Regression coverage.** Tests cover stale review and approval revisions, draft edits after
  submission, a changed queued or durable plan, missing and stale safety approval, invalid action
  or direction combinations, and destination changes during local verification. Service tests
  exercised the HTTP routes and deferred endpoint completion with the new queue format.
- **Verification on .NET 11.** `dotnet build AegisSync.slnx -nodeReuse:false -m:1 --no-restore` succeeded
  with zero warnings and errors. `dotnet test AegisSync.slnx --no-build --no-restore -nodeReuse:false -m:1`
  passed 1,030 tests across all seven test projects. The four existing opt-in tests were skipped.
  The shell disabled CLI telemetry because registry access is restricted in the managed environment.
- **Delivery.** Requirements, safety rules, system architecture, CLI behavior, and the final
  test path describe the new contract. Physical H: acceptance is still pending.

### Stage 2 — Commit group admissions and fence setup cleanup

- Stage type: Implementation and verification
- Status: Completed. Review recorded.
- User input required before stage: No
- Review: Queue atomicity and cleanup scope verified. No additional decision is required.
- Automatic continuation: Yes after green verification.

- Move group admission to Application. Persist one complete, retry-safe group admission with the sealed
  child revisions from Stage 1 before exposing any of its children to the worker. Use a stable request
  identity that survives client retry. Reject reuse with different content. Make worker claims
  recoverable and idempotent so lost HTTP responses and service restart return or continue the same
  group. A group's children can still have different execution outcomes after admission.
- Use `SetupDataResetService`, `OrchestratorSetupEndpoints`, `FileSystemSetupDataCleaner`, and the group
  and queue stores to enforce one maintenance boundary across admission, claims, active jobs and wizard
  tasks, and cleanup. Bind deletion to a revision of the preview and verified ownership of the exact
  targets. Include accepted pending work in blocker checks. Reject stale confirmation. Record a
  recoverable cleanup outcome on interruption and check entry identity before deleting.
- **Verify** with `OrchestratorEngineHttpContractTests`, `SetupDataResetServiceTests`, and
  `FileSystemSetupDataCleanerTests`. Inject publication failures and dropped replies at each boundary.
  Race claim or admission against reset. Check reused previews, owned scratch and endpoint paths, and
  preservation of source, destination, and unrelated files.
- **Preserve and close** preview-before-delete and separately inspectable child outcomes. Roll back
  the queue writer and reader together after draining pending writes. Record the accepted-queue blocker
  and preview refresh behavior in setup and workflow documentation and manual acceptance.

#### Stage 2 result

- **Admission.** `JobAdmissionService` stages reviewed child plans and envelopes before
  `FileSystemJobGroupStore` publishes `group.json`. The WPF review keeps the same request ID
  across a lost reply. `FileSubmitQueue` checks committed membership before execution, and a
  worker lease serializes recovery and claims for each submit folder. `FileSystemJobStore`
  publishes the initial job and dispatch proof together. The group exposes a failed submission
  for an individual child when a failure was recorded before its job could be published.
- **Cleanup.** The short maintenance gate coordinates queue publication, claim transitions,
  wizard starts, and confirmed cleanup. `SetupDataResetService` rejects accepted and active
  work. The WPF confirmation carries the revision of the displayed scope. The filesystem
  cleaner checks nested entry identities and deletes approved directories only when empty.
  Removing a root requires a valid ownership marker. Journal records remain available under
  `Submit/.aegissync-maintenance/cleanup` after completion or partial cleanup.
- **Regression coverage.** HTTP tests fault the intent, second plan, second envelope, and commit
  writes, drop a successful reply, and recover the same child claim. Tests also cover a failed
  child before job publication, stale and reused previews, admission and claim races, a
  locked file during cleanup, and preservation of source and destination files. Presentation
  tests exercise both retry from the same review and confirmation of an older preview.
- **Verification on .NET 11.** `dotnet build AegisSync.slnx -nodeReuse:false -m:1 --no-restore`
  succeeded with zero warnings and errors. The full `dotnet test AegisSync.slnx --no-build
  --no-restore -nodeReuse:false -m:1` run passed 1,047 tests with four opt-in skips. The isolated
  three-process preparation smoke test passed outside the sandbox after the sandboxed attempt
  timed out at the loopback health check. An intermittent preparation contract test failed on
  an earlier run, then passed five focused reruns and the final full suite. Its assertion now
  reports pair and preflight diagnostics if the failure recurs.
- **Delivery.** The current-format decision is reflected in queue and recovery validation,
  the CLI contract, and the acceptance instructions. The interactive desktop smoke tests and
  physical H: acceptance remain pending.

### Stage 3 — Give each run one state writer and one terminal revision

- Stage type: Implementation, contract verification, and review
- Status: Completed. Review recorded.
- User input required before stage: No
- Review: Evidence admission, transition rules, and report durability verified.
- Automatic continuation: Yes after green verification.

- Route executor observations, startup/deferred recovery, and endpoint reconciliation through one
  serialized, revision-aware Application transition path per run. Use the existing action states and
  event journal. Enforce one durable mutation owner when a host restarts or competing workers open the
  same store. Check the previous state, reject stale transitions, and deduplicate endpoint events by
  durable identity. Move reconciliation out of HTTP GET handlers and schedule it independently.
- Validate the result against the dispatch and approved work before accepting it. Bind the run, operation,
  endpoint role/identity, action, attempt, destination, expected size, and applicable verification proof.
  For destination success, require matching expected and actual checksums with the expected algorithm and
  a durable finalization result. Stage 4 adds explicit finalization intent and commit evidence.
  Reject evidence outside the current contract. Endpoint artifact writer permissions are enforced in Stage 7.
- Give submission, startup recovery, deferred recovery, and cancellation the same completion gate.
  Derive the terminal outcome from all required action outcomes. Write current state and both final
  reports from the same revision, then atomically publish a terminal record referencing that revision.
  A failed report write leaves completion pending and retryable. The group, report readers,
  and UI observe the same published revision.
- **Verify** `OrchestratorJobReconciliationServiceTests`, `OrchestratorJobRecoveryServiceTests`,
  `OrchestratorDeferredCompletionTests`, and HTTP contract tests. Race a stale executor event with
  terminal evidence and repeat reads. Inject mismatched identity/checksum, competing terminal
  observations, and report-write failures for success, failure, and cancellation. Assert durable
  completion with the UI closed and no state change caused by GET.
- **Preserve and close** inspectable JSONL/report formats, verification gates, and existing late-success
  acceptance. If needed, revert transition writer and projection together after retaining the last
  authoritative revision. Document evidence validation and revision/report semantics for Stage 13.

#### Stage 3 implementation

- **Run ownership.** A filesystem lease coordinates writers across Orchestrator processes.
  Submission and recovery open the journal under that lease. The journal adapter rejects stale
  and terminal-state transitions. A new owner discards an incomplete trailing record before
  writing. Status and event routes read the journal.
- **Endpoint evidence.** Reconciliation checks the recorded batch, configured role and location,
  item identity, attempt information, and approved destination and size. Destination success
  requires matching checksums and the approved algorithm. The deferred observer samples the
  current action and up to eight recent items per endpoint, with a plan-size-dependent cadence.
- **Completion.** A single Application path records an intent for the terminal revision. It
  writes current state and both reports before publishing terminal status. Recovery retries
  that revision without redispatch. HTTP and CLI report readers use the published report.
- **Verification on .NET 11.** `dotnet build AegisSync.slnx -nodeReuse:false -m:1 --no-restore`
  passed with zero warnings and errors. The full `dotnet test AegisSync.slnx --no-build
  --no-restore -nodeReuse:false -m:1` run passed 1,061 tests with four opt-in skips.
  The deferred two-pair fixture advanced the clock by 14 days while endpoint work was
  outstanding and verified that status, action state and both reports share the committed revision.
  Tests also covered report failures after success, failure and cancellation, rejected
  endpoint evidence, bounded deferred observation, competing writers, late events, and
  read-only status polling. Physical H: acceptance remains part of Stage 13.
- **Follow-through.** Stage 4 strengthens endpoint finalization at the file-move boundary.
  Stages 10 and 11 cover the bounded progress projection and representative scale measurements.

### Stage 4 — Recover destination finalization across the file move

- Stage type: Implementation and crash-window verification
- Status: Complete (2026-12-11)
- User input required before stage: No
- Review stop: Yes, review crash evidence and handling of ambiguous outcomes
- Automatic continuation: No at the review stop

- In `EndpointWorkService` and `EndpointWorkRecoveryService`, record a durable finalization intent
  after staged checksum verification and before the move. Bind the intent to the work item, attempt,
  verified stage and destination identities, size/hash, authorization, and preconditions. Keep the
  move on the destination volume. Recheck policy and current destination state at commitment.
- On recovery, retry a move only when staging and preconditions still establish it is safe. When the
  final file is present, validate its identity and hash against the intent before completing timestamps
  and outcome recording. If attribution is uncertain or the destination changed, preserve evidence and
  report it for inspection. Consume the same completion evidence in Stage 3.
- **Verify** `EndpointWorkServiceTests` and `OrchestratorJobRecoveryServiceTests`. Interrupt immediately
  before the move, immediately after it, after setting timestamps, and after outcome publication. Repeat
  recovery with the final file unchanged and changed. A previously finalized file may be reconciled, and
  a different final file must be preserved.
- **Preserve and close** checksum and overwrite safety including on retry. Enable intent writes only with
  a verified recovery reader. Roll back after all new intents are settled, preserving any ambiguous state.
  Add the crash windows and inspected artifacts to recovery docs and final acceptance.

- **Evidence.** `EndpointFinalization`, `EndpointWorkService`, and the filesystem and endpoint artifact
  stores share a versioned intent for normal processing and restart. Windows uses a volume/file identity
  and a same-volume rename. Recovery validates the identity and checksum before applying the timestamp.
  Published results survive repeat recovery. Ambiguous overwrites preserve the current files and allow
  sibling rows to proceed. The Windows file identity and timestamp test ran on a disposable directory.
- **Verification.** `dotnet build AegisSync.slnx --no-restore -nodeReuse:false -m:1` passed with no
  warnings or errors. Filtered Application tests passed 65/65 (`EndpointWorkServiceTests`,
  `OrchestratorJobRecoveryServiceTests`), and filtered Infrastructure tests passed 18/18
  (`SystemFileSystemTests`, `EndpointWorkArtifactStoreTests`). The restart matrix covered the four
  crash boundaries and a same-size replacement destination. Physical H: acceptance is pending.

### Stage 5 — Recover partially published endpoint work and close permanent source failures

- Stage type: Implementation and fault-injection verification
- Status: Complete (2026-12-11)
- User input required before stage: No
- Review stop: Yes, review signed protocol and cross-version recovery
- Automatic continuation: No at the review stop

- In `EndpointCoordinatedStagedExecutor`, `FileEndpointExecutionWorkClient`, and the Orchestrator
  recovery path, persist the two expected signed operations and their identities before publication.
  Resume delivery of only the missing request using the same operation identity. Treat a disconnected
  share or uncertain publication as pending and reconcile against durable claims and outcomes. Settle
  any already active operation before terminalizing an unrecoverable dispatch.
- Add durable per-item source failure or cancellation evidence bound to the approved work. AEGIS can
  close the affected item from terminal negative evidence. Successful source proof remains required
  before it verifies and commits a payload. Other items keep processing. Stage 3 derives a truthful
  terminal job state and final reports when the group actually settles.
- **Verify** `FileEndpointExecutionWorkClientTests`, `EndpointWorkServiceTests`, and
  `OrchestratorDeferredCompletionTests`. Lose either publication or its acknowledgment, restart the
  Orchestrator and endpoints, repeat delivery, and exhaust a single copy item's retries. Assert one
  operation per role, no finalized failed payload, successful sibling files, and terminal reports
  without UI polling. Simulate an observation gap measured in weeks and include a clean late success.
- **Preserve and close** endpoint autonomy, retry budgets and source-proof safety. Roll back protocol
  changes only when both roles can interpret all active artifacts or those operations have settled.
  Document progress and failure dispositions for offline, mixed-result, and restarted runs.

- **Evidence.** The file execution client seals both signed requests under the job before the first
  publication. Dispatch recovery reuses the saved identities and signatures, including when some
  rows have already completed. Transient publication failure remains pending. AEGIS reads terminal
  source item evidence associated with its approved proof path and continues healthy siblings.
- **Verification.** `dotnet build AegisSync.slnx --no-restore -nodeReuse:false -m:4` passed with no
  warnings or errors. Filtered Application tests passed 67/67, Infrastructure
  `FileEndpointExecutionWorkClientTests` passed 20/20, and Service
  `OrchestratorDeferredCompletionTests` passed 2/2. Fault fixtures blocked either spool, moved an
  already delivered request into a claim, restarted after a synthetic 21-day observation gap, and
  verified stable delivery. Source failure and cancellation cases preserved successful siblings.

### Stage 6 — Make Pause, Resume, and Cancel durable and acknowledged

- Stage type: Implementation, service/UI verification, and review
- Status: Complete (2026-12-11)
- User input required before stage: No
- Review stop: Yes, review interruption and acknowledgment semantics
- Automatic continuation: No at the review stop

- Replace the in-memory-only job-control path for autonomous work with durable, ordered intent for
  queued jobs, groups and active operations. Gate new claims/rows and deliver authenticated endpoint
  commands independently of telemetry. Reuse the signed `CancelExecutionAsync` path where possible.
  Make repeated or out-of-order commands harmless and load the latest state at restart.
- Interrupt active copy/hash on receipt through cancellable I/O and endpoint-local cancellation
  tokens. Let any committed finalization settle, and acknowledge only when the affected work has
  stopped. Pause preserves retry budgets and valid completed stages. Resume revalidates and restarts
  the interrupted stage where needed. Cancel is terminal after acknowledgments and reports. Keep
  pending controls visible when an endpoint is unreachable.
- **Verify** at the HTTP/worker boundary and in `JobDetailsViewModelTests`. Drive Pause while copy
  and verification are inside I/O, pause before dispatch, restart either role mid-pause, race Pause
  with finalization, and send duplicate or superseded commands. Repeat with a disconnected endpoint.
  Check no new write starts after acknowledgment and Resume continues the same approved run.
- **Preserve and close** ordinary job controls and truthful `Pausing`/`Paused` and
  `Cancelling`/`Cancelled` transitions. Roll back with controls settled and durable intent
  preserved. Update recovery and UI contracts and the operator steps.

- **Evidence.** A local control ledger atomically records group-child intents and rejects superseded
  acknowledgments. A dedicated sender publishes signed ordered endpoint controls. Endpoint observers
  stop active I/O and acknowledge after the work unwinds, retaining completed action state. The
  Orchestrator gates dispatch and finishes cancellation through the existing report writer.
- **Verification.** `dotnet build AegisSync.slnx --no-restore -nodeReuse:false -m:4` passed with no
  warnings or errors. Filtered Application, Infrastructure, Service, and Presentation suites passed
  71, 40, 46, and 85 tests respectively. The new fixtures covered copy/hash interruption, restart
  while paused, resume, terminal cancellation, durable group intent, superseded acknowledgments,
  and presentation of pending states. The installed-stack interruption cases remain in acceptance.

### Stage 7 — Enforce the shared workstation and filesystem trust boundaries

- Stage type: Implementation, Windows boundary verification, and review
- Status: Complete (2026-12-11). The owner accepted the shared-workstation verification gate.
- User input required before stage: No for the accepted authorization model
- Review stop: Yes, review transport, service identities, and artifact/filesystem enforcement
- Automatic continuation: No at the review stop

- Apply the accepted common operator entitlement at an OS-authenticated local Orchestrator boundary.
  Map access to the same eligible Windows users as the installed GUI. Keep the existing application
  commands and DTOs where practical. The recommended transport is an OS-identified local channel
  with Windows ACLs, or authenticated loopback if it gives the same caller and access guarantees.
  Verify the chosen channel in ordinary and shared service launches. Apply authorization equally
  to job submit, edit, stop, and clear. Include the CLI/file submit path in the review so it observes
  the same approved-plan and operator trust boundaries.
- Give the Orchestrator and the corresponding endpoints only their required write rights on job,
  control, proof, and result artifacts. Use endpoint/run-specific verification from Stage 3 and
  enforce trusted writers at the artifact boundary. Keep endpoint pairing separate from
  operator access. Apply `PathAllowlist` at the Infrastructure filesystem boundary using resolved
  identity and checks at open, commit, and cleanup. In restricted mode fail safely if reparse
  points, aliases, or changing path components prevent proving containment.
- **Verify** service, Infrastructure, and real Windows integration tests with two eligible
  workstation users, a caller outside the configured boundary, and separate service identities.
  Check all shared job controls, ordinary test-stack launch, allowed and rejected actual paths,
  junctions/aliases, and preservation of out-of-root files. Run the existing trusted endpoint
  and reset safety suites.
- **Preserve and close** shared job permissions, normal approval and clear rules, and endpoint-local
  authorization. Avoid exporting secrets to the GUI. A rollout rollback uses the known safe local
  configuration while shared deployment is held. Document the concrete Windows principal and
  storage/ACL setup before shared-workstation acceptance.

- **Evidence.** The workstation API uses a Windows named pipe and scoped operator access. The
  authenticated CLI submit option uses the same Application admission path. The shared-mode
  configuration validates the designated artifact writers. Restricted endpoint operations use
  resolved paths and no-follow file handles for payload I/O and verified rename.
- **Verification.** The solution built with no warnings or errors. Filtered Infrastructure,
  Application, and Service suites passed 32, 66, and 45 tests. A real Windows named-pipe test ran
  while the corresponding TCP port was occupied. Filesystem fixtures covered a same-volume
  verified rename, junction rejection and preservation of a file linked outside the restricted root.
  The recorded run used one Windows identity.
- **Verification disposition.** The owner directed closure of the shared-workstation check. The
  deployment scenario with two eligible operators, an excluded caller and three service identities
  is recorded as accepted by the owner. The executed test results are listed above.

### Stage 8 — Keep the Orchestrator useful through endpoint outages

- Stage type: Implementation and availability verification
- Status: Complete (2026-12-11)
- User input required before stage: No
- Review stop: Yes, review service lifecycle or readiness contract changes
- Automatic continuation: No at the review stop

- Start the local control surface from local state. Move endpoint-root access and setup-marker
  creation out of the host startup path in `Program`. Distinguish Orchestrator readiness from
  endpoint reachability. Continue recovering, displaying and accepting applicable local operations
  while a share is unavailable. Retry remote initialization with bounded backoff.
- In `OrchestratorHostedService`, separate ready-job admission/dispatch, endpoint observation and
  report completion using bounded work and durable scheduling. An observation cannot hold the only
  worker until its endpoint's five-minute window expires. Preserve per-run serialization, endpoint
  capacity limits, fairness, and safe shutdown with work remaining pending.
- **Verify** service startup, health and deferred completion tests using an unavailable remote root
  at startup, restart during outage, and at least two jobs where one endpoint is slow. Local status
  must remain available, unrelated jobs must publish reports, and restored roots must resume without
  duplicate writes. Check the normal local stack too.
- **Preserve and close** signed endpoint operation ownership and the existing elapsed-time safety
  contract. Roll back scheduling with the operation records retained. Update startup and diagnostic
  guidance and the offline test steps.

- **Evidence.** Background probes own remote-root marker creation and bounded retry. The local
  Startup Recovery registers nonterminal jobs without opening endpoint roots. Availability
  prevents dispatch and reconciliation from probing a known unavailable root. Batch observation
  yields after a status read, and bounded admission and recovery workers share the durable state.
- **Verification.** The solution built successfully. Service tests passed 54/54 and Application
  tests passed 30/30. The outage fixture used an inaccessible exchange-root path, observed
  local health and job listing, restored the directory, and observed endpoint reachability.
  The existing two-pair fixture completed both job reports independently of UI polling.

### Stage 9 — Isolate CLI diagnostic execution from Orchestrator recovery

- Stage type: Implementation and CLI compatibility verification
- Status: Complete (2026-12-11)
- User input required before stage: No
- Review stop: Yes if CLI defaults, switches, or read paths change
- Automatic continuation: Yes after green verification if the CLI workflow is preserved and no review stop applies

- Give `ExecuteCommand` explicit durable diagnostic ownership and a separate default execution space
  where supported. Service recovery must enforce ownership, even when a caller names a shared root.
  Keep `StatusCommand` and `ReportCommand` able to find both diagnostic and service-owned results
  through documented defaults/options. Require explicit ownership for recovery of current-format
  records. Preserve unsupported or ambiguous records for inspection.
- **Verify** the CLI suite, job-store tests, and `OrchestratorJobRecoveryServiceTests`. Start local
  execution and restart the Orchestrator against overlapping configuration, then verify both commands
  still report the appropriate run and its reports. Check current-format completed records and
  explicit jobs-root behavior.
- **Preserve and close** diagnostic execution and service submission as separate supported workflows,
  with no recovery cross-write. Roll back with both stores preserved and active jobs settled. Update
  the CLI reference and the diagnostic/service coexistence test.

- **Evidence.** New job metadata identifies the owner as Orchestrator or Diagnostic. Startup and
  deferred recovery require explicit Orchestrator ownership before any writer is acquired. CLI
  diagnostic execution has its own default store and supports an explicit root. Status and report
  look up both defaults and support selecting a particular root.
- **Verification.** The solution built with no warnings or errors. CLI, job-store, and recovery
  tests passed 10, 23, and 18 tests respectively. The overlapping-root fixtures kept diagnostic
  and unspecified-owner jobs visible to status while excluding them from Orchestrator recovery.

### Stage 10 — Serve bounded progress snapshots and row deltas

- Stage type: Implementation and scale verification
- Status: Complete (2026-12-11)
- User input required before stage: No
- Review stop: Yes if public query or durable cursor formats change
- Automatic continuation: Yes after green verification if the query contracts remain compatible and no review stop applies

- Extend the Stage 3 projection in `JobExecutionProgressCalculator`, group aggregation, the job
  store and HTTP adapters. Accumulate approved totals during the existing plan pass. Update current
  counts from accepted state changes and worker snapshots. Cache run/group summaries, update only
  changed child contributions, and page row states or deltas by revision/position. Rebuild from
  checkpoints and new events after restart. Keep exact audit and terminal reporting separate.
- Coalesce worker progress from existing copy/hash callbacks and item transitions. Cap publication
  by elapsed time and active operations. Suppress unchanged waiting-state writes and back off
  observation on unreachable endpoints. Let AEGIS consume newly ready or failed source rows
  incrementally, with cursor recovery against durable evidence. Each row still requires its
  proof or terminal source outcome. Preserve immediate durable result and control delivery.
  Adjust WPF observation to fetch the visible run/group summary and bounded row details, with an
  initial 2-second refresh and 5/10/30-second backoff while unchanged. Refresh promptly on operator
  interaction and detach hidden views.
- **Verify** HTTP, progress and Presentation tests and an instrumented fixture with 500,000 planned rows.
  After initial projection, assert zero payload file opens and zero full plan or journal reads in
  steady-state aggregate requests. Count endpoint proof checks, progress writes, and response sizes
  with the UI open/closed. Check paging, cursor expiry, late events, reconnect, checkpoint recovery,
  and visibility changes.
- **Preserve and close** complete durable history, phase/row meaning and final reports. Projections may
  be rebuilt during rollback with the authoritative action history retained. Update progress APIs
  and the scale test instructions. This stage supplies telemetry to Stage 11.

- **Evidence.** `progress.json` and committed queued-child totals serve aggregate requests. The
  read-only `event-page` API accepts byte positions and returns a bounded page. Deferred row
  reconciliation indexes each active plan once within the bounded cache and replays appended
  events. Final reconciliation uses the full journal and terminal endpoint artifacts.
- **Verification.** `LargePlanProgressProjectionTests` served 20 aggregate reads of a 500,000-row
  job while the plan and journal were open with exclusive sharing. The queued-child contract test
  also locks its queued plan. The cursor fixture reopened the store, handled a late page and reset
  an invalid position. The endpoint cursor fixture observed one proof read for the completed row,
  three checks of the waiting row through settlement, and zero extra writes from an unchanged
  waiting pass. The tiny-file fixture retained 64 proofs and wrote two progress snapshots within
  the controlled interval. Endpoint work proceeds independently of the visible or hidden UI, which
  only reads the Orchestrator projection. Real long-running H: timing remains in acceptance.

### Stage 11 — Learn adaptive ETA from actual runs

- Stage type: Implementation and performance verification
- Status: Complete (2026-12-11)
- User input required before stage: No
- Review stop: Yes, review estimate truthfulness and measured overhead
- Automatic continuation: No at the review stop

- Implement the [adaptive ETA design](../../../docs/AegisSync-Performance-Evaluation-Design.md#28-adaptive-eta-from-normal-runs)
  in the Application progress calculator and existing history mechanism. Use phase and folder-pair
  size buckets. Measure Tiny files by time per file. For Small/Large files learn file handling and
  streaming cost separately. Keep active-attempt bytes distinct from durably credited work so a
  retry restores the right remaining work. Estimate sequential and proven concurrent work from its
  actual scheduling and resource relationships.
- Compute deltas from monotonic worker time/generation/sequence, smooth qualifying live costs, and
  persist bounded, idempotent, compatible history from eligible normal work. Match endpoints,
  storage route, hash algorithm and transfer mode. Start cold at `Estimating…`, label history-first
  estimates and favor current data as it arrives. Exclude paused, unreachable and waiting intervals
  from rate samples. Present stale/waiting/finalizing state truthfully. Start with the documented
  active-time half-life and refresh cadences, then tune against measured behavior.
- **Verify** calculator, history and Presentation tests with a deterministic clock and mixed-size
  traces. Include a large file that is still in flight, zero-byte files, a sustained throughput
  change, repeated observations, retry/restart, long downtime and a changed route. Check the same
  scale fixture with ETA enabled and disabled. Record observer I/O, allocation and elapsed
  overhead. Validate on a disposable disk/share covering both many-small-file and multi-GB runs.
- **Preserve and close** safety, completion and report decisions without dependence on estimator
  confidence. The ETA reader can fall back to phase status and measured counts while evolving
  history versions. Document estimate meaning and diagnostic interpretation. The final user
  test starts with empty history and uses a second real run to observe learning.

- **Evidence.** Endpoint timing uses worker generations, sequences, and monotonic sample durations.
  Only durable per-file settlements enter the completed history counters. The estimator tracks
  tentative stream bytes separately and applies the 30-second active-time smoothing half-life.
  It estimates copy and verification independently and uses conservative sequential totals when
  the scheduler has insufficient evidence of independent storage. Schema 2 history matches the
  saved pair, direction, endpoint roles, roots, hash and transfer mode.
- **Verification.** Deterministic tests cover zero-byte work, a live large file, a sustained
  slowdown, duplicate and superseded snapshots, retry, a 21-day gap, learned costs replacing
  a historical seed, and unknown phases. The real local fixture completed a 2 GiB file and
  64 tiny files through both workers and saved a compatible history estimate. A changed root
  received no seed. One detailed run took 12.29 s end to end, with measured large-file streaming
  of 3.44 s for copy and 2.05 s for verification.
- **Scale observation.** The isolated 500,000-row HTTP fixture took 38.7 ms and allocated
  520,752 process bytes with ETA off, compared with 37.7 ms and 609,976 process bytes with ETA on
  across 20 reads. The respective response sizes were 1,269 and 1,315 bytes. These local runs
  measured the observer and did not impose a USB or network throughput threshold.

### Stage 12 — Separate draft editing from retained run observation

- Stage type: Refactor, UI verification, and review
- Status: Complete (2026-12-11)
- User input required before stage: No
- Review stop: Yes, review WPF/MVVM and HTTP/Application ownership
- Automatic continuation: No at the review stop

- In `NewJobWizardViewModel`, isolate the lifetime of an editable draft and its approved submission
  from the lifetime of a retained run observer. Reuse the existing view models, commands and
  observer client seams. Tie subscriptions to view/run identity and cancellation. Clear or drop
  stale callbacks after switching context. Keep `JobsListViewModel` and `JobDetailsViewModel`
  observers of the same job projection.
- Check that the HTTP handlers added or changed in earlier stages only validate transport input,
  delegate to Application workflows, and map responses. Remove duplicated admission and projection
  logic after characterizing its callers.
- **Verify** `NewJobWizardViewModelTests`, `JobsListViewModelTests`, `JobDetailsViewModelTests` and opt-in
  WPF smoke tests. Cover edit/save, discard/reopen, submit, close/reopen a retained run, and switch
  selections while an earlier poll or preparation response arrives. Check the persisted revision,
  settings and rows as well as what is displayed. Observe one run from two UI sessions.
- **Preserve and close** the reviewed Action column, preparation behavior, live State, and access
  to final reports. Roll back the presentation split independently of run persistence. Update
  WPF documentation and the retained Review walkthrough.

- **Evidence.** The retained observer owns its run ID, per-child cursors, and cancellation.
  Draft changes invalidate earlier preparation and submission responses. Detail refreshes use
  the current selection and cancel superseded reads. Windows view code owns timer visibility.
  Admission, status projections and command targeting are Application workflows with thin HTTP
  handlers. Pause, Resume, and Cancel read metadata without opening the plan.
- **Verification.** All 271 Presentation and 16 opt-in WPF tests passed. The two-observer regression
  switches one session to a fresh draft while status is pending and confirms the other session
  independently sees `Run succeeded.`. A detail-selection test discards the old response even
  when the client completes after cancellation. Existing edit, prepare, approval, report,
  and UI smoke scenarios passed.

### Stage 13 — Close the review with integrated verification and documentation

- Stage type: Verification, code/architecture/UI review, and documentation
- Status: Complete (2026-12-11). Integrated verification passed and the owner accepted the Stage 7 gate.
- User input required before stage: No for implementation verification
- Review stop: Yes, final implementation review and delivery of mandatory user test instructions
- Automatic continuation: No, final stage

- Audit the findings table row by row. Run `code-review`, `architecture-review`, and `ui-review`
  at the relevant seams. Check duplicate writers, layer and MVVM boundaries, job and endpoint safety,
  transition provenance, startup/restart behavior, coordinated rollout, and recovery of pending commands.
- **Verify** the full .NET 11 build/test suite, opt-in WPF smoke tests and targeted scale/fault
  scenarios. Record exact commands, fixtures, results, existing skips, throughput overhead, and
  any unverified environment-specific behavior. Repeat the two-pair late-success regression and
  retain artifact evidence for success, failure, cancellation, and report-write retries.
- Refresh the requirements, architecture, recovery, CLI, UI, and performance documentation
  and `.agents/context` once the implementation facts are known. Update the final H: checklist with the
  exact launch and fault-injection paths used. Preserve the prior recovery plan's distinct status
  and record physical acceptance only from actual test evidence.
- **Close** implementation when every finding has verification evidence or explicit owner acceptance
  of an outstanding check. Deliver the required manual acceptance instructions at implementation
  completion and track the physical result as a separate outcome. Preserve user data and prior
  artifacts when evaluating or rolling back the candidate.

- **Review.** `code-review`, `architecture-review`, and `ui-review` checked the end-to-end paths and
  ownership table. Domain remains independent. Application owns admission, execution authority,
  outcome and control policy, and progress. Infrastructure owns durable I/O and Windows enforcement.
  WPF owns draft editing and view observation. Matching Orchestrator, endpoint, and WPF builds
  are required across the durable protocol changes.
- **Integrated verification.** `dotnet build AegisSync.slnx -nodeReuse:false -m:4` passed with zero
  warnings and errors. `dotnet test AegisSync.slnx --no-build -nodeReuse:false -m:1` passed 1,104
  tests with zero skips, using `AEGISSYNC_RUN_UI_TESTS=1`, `AEGISSYNC_RUN_PERF_TESTS=1`, and
  `AEGISSYNC_RUN_DISK_TIMING_TEST=1`. The explicit CLI invocation passed its 10 tests again.
  The documented three-process commands also started with disposable local paths and answered
  `/health` over the local Windows pipe.
- **Finding audit.** Stages 1–2 cover sealed approvals, preconditions, group publication, and
  fenced cleanup. Stages 3–5 cover one writer, endpoint evidence, verified rename recovery,
  partially delivered batches, and failed source work with healthy siblings. Stage 6 covers
  active I/O interruption and durable control. The Windows pipe and restricted-path cases passed
  for Stage 7. The owner accepted the separate multi-account deployment gate. Stages 8–9 cover offline-root startup,
  independent completion and CLI isolation. Stages 10–12 cover aggregate/row observation,
  adaptive ETA, draft lifetime, and the Application/HTTP ownership split.
- **Outcome evidence.** `OrchestratorDeferredCompletionTests` delayed the two endpoints by 14 days
  on a controllable clock. It verified durable completion and two reports before any UI poll,
  plus the distinct failure case when an approved destination changed. The recovery tests inject
  a report-write failure under success, failure and cancellation and require both reports
  and the final record to agree on a single revision. The endpoint crash tests exercise verified
  rename commit boundaries and preservation of an ambiguous replacement.
- **Closure.** The owner's acceptance of the Stage 7 shared-workstation check resolves the
  remaining plan gate. Physical H: acceptance is pending and tracked separately.

## Overall verification strategy

After each source stage, build the solution and run the affected test project(s) with the named
focused classes and the applicable integration scenarios. Use the full commands below for the
final verification. Use isolated output if another stack is running. An unavailable .NET 11 SDK
is a verification blocker to report with the actual error.

```powershell
dotnet build AegisSync.slnx -nodeReuse:false -m:1
dotnet test AegisSync.slnx --no-build -nodeReuse:false -m:1
dotnet test tests/AegisSync.Cli.Tests/AegisSync.Cli.Tests.csproj --no-build -nodeReuse:false -m:1
```

Run the [opt-in WPF commands](../../../docs/PROJECT-GUIDE.md#build-and-tests) with desktop access for
the affected UI stages and final verification. Use deterministic failpoints in the integration
test harness for publication, rename, and report-write boundaries. Use a controllable clock for
multi-week recovery and ETA tests. Instrument the 500,000-row fixture for aggregate read counts,
response size, allocations, and time with progress reporting on and off. Verify steady-state cost
against repeated runs and record any perceptible overhead before marking the finding closed.

## Decisions and open questions

- **Job-data compatibility.** The owner confirmed that current-format durable job data is sufficient.
- **Shared deployment.** The Windows named pipe and scoped artifact writers implement the accepted
  operator access model. The owner accepted the shared-workstation verification check for plan closure.

## Final User Test Instructions

**Post-completion user test: mandatory.** This section is the acceptance checklist for the
completed plan. The runner must update command/launch details against the implementation and
surface it as **How To Test The Completed Plan** in the completion report.

### Setup

1. Use a fresh scratch tree such as `H:\AegisSync-Architecture-Acceptance`. Create two pairs with
   separate left and right folders. Use disposable files only. Include a few multi-GB files for
   pauses and restarts, many small files, and one existing destination file for the overwrite check.
   Record the approved source/destination paths and retain the original hashes for safety checks.
2. Use the [H: launch script](../../../docs/PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h)
   from the repository. It starts the three .NET 11 service windows and the WPF app with isolated
   roots and prints the scratch path. Keep the PowerShell session for the restart commands.

### Actions and expected outcomes

1. **Approval and overwrite.** Prepare and approve a run. Before acceptance, supersede the
   reviewed revision in the isolated fixture. Expect a fresh review to be required. Once
   accepted, change the draft and verify the accepted job still uses its recorded revision.
   Separately change the test destination file after review. Expect the affected overwrite to
   be rejected and the changed file to be preserved. In the harness, exercise a missing
   precondition, unsupported direction, partial group submission, and retry after a lost response.
   Use matching client and Orchestrator builds. Inspect the queued
   `<runId>.approved-plan.json` and its revision before the worker materializes the job's plan.
   For a two-pair run inspect the committed group record and the matching child decisions.
2. **Pause, stop, and restart.** Start a fresh two-pair run. Press **Pause** during a large file copy
   and confirm the worker stops before that file completes. Resume, then repeat during
   verification. Restart the Orchestrator or an endpoint while paused and reopen Review.
   Confirm it remains paused until Resume, with completed files intact. Repeat in a disposable
   run with **Cancel**, watching the request state until the workers acknowledge and reports appear.
3. **Endpoint outage and recovery.** With approved two-pair work, call
   `Restart-AcceptanceService Firebird` during copy and `Restart-AcceptanceService Aegis` during
   verification. To restart the Orchestrator, call `Restart-AcceptanceService Orchestrator`.
   For the share-outage check, use a test endpoint root on an isolated
   share and make that root unreachable during an Orchestrator restart. Check that local job, status,
   and report controls remain usable. Restore the share and reopen Review on the original run ID.
   Leave one clean run for longer than five minutes and confirm **Run succeeded** once every approved
   action and both final reports are durable. Use automated fault fixtures for the exact rename
   commit window, report write failure, and a permanent source failure with healthy siblings.
   Check that the failed row and both final reports are present for the failure case.
4. **Cleanup.** Try **Clear setup** while a job is accepted but queued. Expect it to
   explain the blocker. After all runs settle, preview a narrowly scoped cleanup. Change the
   contents of that test scope from a second session before confirming and expect a fresh preview.
   Confirm a current preview for owned test data only. Check both source and destination data
   and inspect the cleanup result under `Submit/.aegissync-maintenance/cleanup`.
5. **Adaptive progress.** Start a new named test job without matching history. Observe
   **Estimating…**, then separate copy and verification estimates from real work. Use mixed file
   sizes and change the observed speed or disconnect a test endpoint. Check that the reported
   phase and freshness are visible and the countdown resumes only with valid evidence.
   Rerun on the same pair and verify any history-based estimate gives way to live data. Leave the
   500,000-row I/O and responsiveness checks to the instrumented scale fixture, then inspect its
   results with the progress view open and closed.

Inspect the retained Review, Orchestrator job metadata and events, each child's `reports/report.json`
and `reports/report.md`, the endpoint proof/result directories, and the worker logs. Record run IDs,
the paused/terminal state, finalized/failed counts and any differences from the expected hashes.
Use previewed Clear setup for owned scratch artifacts after verification and retain desired evidence.
Preserve the isolated inputs and outputs until test results are recorded.

### Shared-workstation deployment reference

The owner accepted this check for plan closure. To exercise it on an installed shared workstation,
use the [configured Windows identities](../../../docs/PROJECT-GUIDE.md#shared-workstation-control)
with two eligible operators, one excluded account, and three distinct service accounts. From
account B, edit, run, and stop a test job saved by account A. Confirm the excluded account is
denied and both operators use the control pipe for job actions. Check spool writer permissions
against the configured service identities.

## Completion log

- 2026-12-11 — Created the plan and coverage matrix from the architecture review and accepted product
  decisions. Implementation and acceptance stages remain pending.
- 2026-12-11 — Implemented and verified Stage 1. The next stage is blocked at the planned review
  of the version 2 queue contract and legacy resubmission behavior.
- 2026-12-11 — Resolved the Stage 1 review. The owner confirmed that historical job-data compatibility
  is unnecessary. Stage 2 requires version 2 queue records and matching approval revisions in recovery.
- 2026-12-11 — Implemented and verified Stage 2. The group admission and Clear setup review
  did not require a separate approval. Stage 3 started.
- 2026-12-11 — Implemented and verified Stage 3. Stage 4 is ready to run under the existing
  implementation request.
- 2026-12-11 — Completed Stage 4 after the full build and the focused 83-test crash-window and
  filesystem verification. Started Stage 5 under the existing request.
- 2026-12-11 — Completed Stage 5 after the full build and 89 focused dispatch, endpoint, and
  report tests. Started Stage 6.
- 2026-12-11 — Completed Stage 6 after the full build and 242 focused tests. Started Stage 7.
- 2026-12-11 — Implemented the Stage 7 Windows boundaries and passed 143 local tests. Kept its
  separate multi-account verification open and continued with independent Stage 8 work.
- 2026-12-11 — Completed the Stage 8 startup and scheduling changes and passed 84 focused tests.
  Started Stage 9.
- 2026-12-11 — Completed the Stage 9 diagnostic ownership changes and passed 51 focused tests.
  Started Stage 10.
- 2026-12-11 — Completed Stages 10–12, including the 500,000-row projection comparison,
  monotonic timing and history, isolated run observation, and opt-in WPF tests.
- 2026-12-11 — Completed Stage 13 local review, documentation and integrated verification.
  The Stage 7 multi-account deployment gate was pending at that point.
- 2026-12-11 — The owner directed closure of the shared-workstation verification gate. Marked
  Stages 7 and 13 complete and archived the plan. Physical H: acceptance is pending.
