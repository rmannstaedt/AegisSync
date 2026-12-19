# Implementation Plan · Whole-solution remediation

- **Status** Completed for local engineering acceptance · live acceptance pending
- **Created** 2026-12-18
- **Last updated** 2026-12-19
- **Owner and context** AegisSync engineering · Ruben sets product and safety policy · Codex implements and verifies
- **Plan file** `.agents/implementation-plans/completed/2026-12-18-whole-solution-remediation.md`

## Goal

The completion entries in this document apply only to the tree accepted by the closing
gate. Closure requires the eight Release suites and independent
whole-solution review to pass for that exact tree. See the [completion log](#completion-log)
for the receipt check and the separate interactive results.

Resolve **all 26** findings from the 18 December whole-solution review of `5f295f70` and both reproduced Service failures. A finding closes only when its specific failure is covered by a regression, the implementation passes the applicable gates and its downstream reader observes the correct result. Severity determines order only.

The local evidence at `artifacts/reviews/AegisSync-Solution-Review-2026-12-18.md` and
`artifacts/reviews/2026-12-18-service-investigation/README.md` contains the review and traces. The obligations below stand independently of those ignored files.

## Non-goals

No installer or deployment, endpoint capacity or licensing changes, protocol redesign beyond the identified contracts, wholesale project split, blind metric reduction, global cleanup, access to real user jobs or automatic alteration of old approvals. Do not waive a finding because a healthy-path test passes.

## Assumptions

Verify the checkout, current docs, decisions, prior stage evidence and active plans before resuming. Base for implementation is `d32b1f12` plus this plan. Keep the existing UI → Orchestrator → FIREBIRD and AEGIS topology. The active endpoint recovery, one-way Mirror and acceptance plans supply additional release checks. Keep their live sign-off separate. Phase 16 remains independent.

Read [AGENTS.md](../../../AGENTS.md), [README](../../../README.md), [project guide](../../../docs/PROJECT-GUIDE.md), [handoff](../../context/HANDOFF.md), [architecture](../../context/architecture.md), [progress](../../context/progress.md) and [decisions](../../context/decisions.md). Use the Design, Requirements, ImplementationPlan, SystemArchitecture, ResumeRecoveryDesign, CliReference, UIConcept, UIBehaviour, BusinessRules, SafetyRequirements and QualityRequirements documents under `docs/AegisSync-*.md`. Check the numbered rule index for each affected behavior.

Apply the architecture, coding, persistence, service/job and UI standards under `.agents/standards` and [automated engineering acceptance](../../standards/automated-review.md). Use [plan-runner](../../skills/plan-runner/SKILL.md) to execute, refactor-planning before structural work, and architecture-review, code-review, ui-review and documentation-refresh as specified below.

## Current Problem

Several components infer final outcomes from partial evidence. In other paths a list for display substitutes for an authoritative inventory, a progress cache hides a real lock, or a shared draft outlives its editor. Protecting the next writer, status query, report and restart requires following each mutation to those readers.

Two additional regressions are mandatory. They extend the coverage of the original findings without consuming any of their IDs.

* **R1 · Temporary wait vanishes.** In `ExclusiveFileLockAllowsTheNextFileAndAppearsInJobStatus(true)`, keep the source locked while another file finishes. In 28 isolated jobs, four of 5,600 ordinary status polls lost all progress. The same run IDs and read stacks recorded three Windows error 2 cases and one error 32 reading progress.json. Locking only the checkpoint during a poll reproduced the gap 20/20 times. The next poll showed the wait again. The original failed assertion alone cannot distinguish the native error.
* **R2 · Failed payload location is stale.** In `FastOverwritePreservesOldFileOnStagedChecksumMismatch`, pause the destination after preservation and before its second item-state write. In both one-way directions and a two-way reverse override, 3/3 reports pointed to the consumed stage while the final endpoint evidence and retained bytes agreed elsewhere. Ordinary timing passed 3/3. Both originals survived and no baseline advanced. Replace the diagnostic delay with a deterministic barrier in the permanent regression.

## Refactor Verdict

Targeted refactoring is justified. Keep the current project graph. Share acceptance policy in Application, narrow required ports and isolate session state. More retries cannot resolve disputed evidence. Raising concurrency alone cannot recover capacity consumed by parked requests. Splitting long classes without moving a specific responsibility would leave the defects intact.

## Desired End State

Only validated and complete evidence advances durable state. Unconfirmed writes stay protected. Independent work continues during contention. Review, CLI, saved profiles, job status and reports agree after a restart. Every active and legacy case has an explicit supported outcome. All rows in the coverage table have dated evidence.

## Correct Ownership / Boundary

| Authority and lifetime | Producer and subsequent readers |
| --- | --- |
| Approved plan revision, route and request ID | Application admission and Orchestrator dispatch write once per approved run. Endpoints validate signatures and scope. Recovery and receipt lookup use the same identities. |
| Per-action proof, wait, preservation and finalization | Endpoint owns the signed batch and its durable journal. Application validates evidence. Orchestrator reconciles validated observations into the action log. |
| Job outcome, report revision and two-way generation | Orchestrator binds intent to plan and terminal evidence, then publishes. Status, history and restart read the same revision. Progress is replaceable telemetry. |
| Editor and Review | Presentation owns per-window drafts and pending requests. Orchestrator owns saved definitions, tasks, reference lifetime and disposition. WPF handles view mechanics. |
| Storage, transport and CLI | Infrastructure implements I/O, atomic publication and typed errors. Hosts translate contracts. Application owns retry classification and sync decisions. |

## Behavior-Preserving Boundary

Preserve ADR-025 through ADR-029. Fast compares relative path, size and modification time only. Deep hashes same-path, same-size pairs upfront. No extra reads of files approved for deletion or of old Fast overwrite targets. Source SHA-256 proof and independent verification of the closed stage remain mandatory for transfers. Respect old signed rules, authorization, optional restrictions, identity checks, staging on the target volume, suspicious-change guards, explicit approval and holding evidence. Retain the previous baseline after failure or cancellation.

Only the endpoint decides expiry. Give each wait at least ten minutes and continue while independent work remains in its batch. After expiry permit **zero** file access for that action, including diagnostics, cleanup, retries and restart. A new approved sync is independent. A timed-out scan blocks the affected pair. Retry busy internal job records for two minutes at about 50 ms intervals outside global admission locks. Never infer absence or release a reservation from an unreadable record.

## Affected Areas

The ledger covers all 26 review findings and both additional service regressions. The completion log records the changes and verification by stage.

| Stage | Original findings | Additional regression | Scope |
| --- | --- | --- | --- |
| 1 | H1 closed | R2 closed | Active writers and failure disposition |
| 2 | H2 closed | | Consistent transfer evidence |
| 3 | H3 closed | | Stable completion and replay |
| 4 | H10 closed | | History safe for deletion decisions |
| 5 | M3, M4 closed | R1 closed | Waits and truthful status |
| 6 | H4, M1, M2 closed | | Endpoint attempts, path policy and record contention |
| 7 | H6, M8 closed | | Parked scans and bounded retry work |
| 8 | M9, M14 closed | | Profile contention and schema validation |
| 9 | H5, M13 closed | | Independent editors and lossless saves |
| 10 | H7, H8, M6 closed | | Preparation ownership, recovery and inventory lifetime |
| 11 | H9, M10, L1 closed | | Submission identity, rejection and claim handling |
| 12 | M5, M7 closed | | Restart settings and diagnostic scan outcomes |
| 13 | M11, M12, L2 closed | | Required capabilities, trust and contract documentation |
| 14 | Verified in the closing gate | Both closed | Integrated proof, documentation and closeout |

## Risks

The highest risk is releasing a writer or crediting a transfer on incomplete evidence. Never replay a possibly committed rename, substitute a name for identity, or turn a missing fact into verified success. Introduce readers before writers for durable changes. Record the version matrix, old and new fixtures and rollback readers before enabling a new writer. Unknown versions stay protected and diagnostic. Use matched service builds until mixed-version safety is proved. Retain the previous generation and original artifacts. Do not roll back to an incompatible writer over newer pending work.

## Execution Control

Use a separate, buildable change for each coherent correction within a stage. Start each with a failing regression or measured baseline. Record the original write, lifetime and next read, the intended owner and one reason to change. Apply the common verification and stop rules to **every** stage. The stage instructions below add specific evidence. Each stage's rollback point is the last verified revision immediately before that change. Preserve live state and evidence on rollback. Keep logically independent changes separable. Commit only when authorized.

## Runner State

**All 14 stages complete on the accepted closing revision.** See the [completion log](#completion-log) for evidence. The [operator checks](#final-user-test-instructions) on matched machines remain pending. Keep the installer on hold.

## Review Stop Points

The implementing agent collects outstanding material decisions before implementation, carries forward agreed answers and records them below. A decision holds affected behavior. No owner code review is required. Review safety, contracts, dependency direction, substitution, duplicate policy and failure semantics before advancing. Recheck public changes and persisted readers explicitly. Stop on lost evidence, a failing gate or a newly discovered material choice. Otherwise continue automatically through the requested scope.

## Implementation Stages

### Stage 1 — Protect live work and preserve the true failure location

**Accepted · Safety and regression · H1, R2.** First add barriers to the real endpoint/host fixtures. Stop after publishing each request, at the first unreadable progress artifact and on each side of the failed-payload move. Keep one two-way direction active. Restart the Orchestrator and attempt an overlapping submission. Test unreachable spools and a definitely rejected request before publication separately.

* Separate pre-publication rejection from uncertain dispatch in `EndpointCoordinatedStagedExecutor`, `FileEndpointExecutionWorkClient`, `OrchestratorPlanSubmissionService` and recovery. Preserve run ownership, action identity, diagnostic and reservation until validated evidence or acknowledged cessation covers every possible writer. Keep healthy file operations within the active job moving. Do not mask failures with a success terminal state.
* Enforce the single-job rule at Orchestrator admission and dispatch and at endpoint claim and recovery, including after process restart. Exercise two clients racing to start, disjoint paths on the same endpoint, disjoint endpoints on one Orchestrator, and competing jobs arriving at one endpoint. A second job must not start. Do not treat retries, same-job pair work or status and cancellation requests as new jobs. Test a multi-pair launch and preserve independent file progress. Maintain path reservations as an additional safeguard.
* Apply D1's per-interruption limit (default 24 hours) to interrupted runs. Persist enough evidence to enforce each original deadline at each endpoint even without the Orchestrator. Recheck before resuming execution. Restart, polling and unsuccessful recovery attempts must never grant a fresh window. If older records cannot establish eligibility, preserve the evidence and prevent automatic execution until eligibility is established. Update the [recovery design](../../../docs/AegisSync-ResumeRecoveryDesign.md#7-automatic-recovery-after-interruption) when implementing this change.
* Keep the endpoint's pre-move failure record in `EndpointWorkService`. Distinguish the durable mismatch cause from the final payload location. Make `EndpointItemEvidence`, live observation and `OrchestratorJobReconciliationService` wait for settled preservation evidence before appending terminal details. Reconcile from endpoint-local evidence across a crash. Never infer a remote path from its suffix.
* Run R2 for all three routes. Compare the endpoint result, action event, report JSON and Markdown, retained bytes, originals and prior baseline. Exercise a restricted endpoint retaining the stage, failed relocation, a crash between writes and a missing terminal record. Verify no second transfer or rename. Stop if an active overlap is admitted, a path becomes stale or a valid failure cannot settle. Update recovery and safety docs.

### Stage 2 — Require one transfer acceptance rule

**Accepted · Contract and verification · H2 · Decision D1.** Put semantic validation in Application's `EndpointCompletionEvidence`. Bind operation, action, side, translated paths, stage, size, algorithm and canonical SHA-256 to the approved digest or corresponding source proof. Let Infrastructure and endpoint stores supply typed observations. Use the same rule in live mapping, `EndpointItemEvidence`, reconciliation, executor and `TwoWayBaselineBuilder`.

Use a common fixture suite for Fast and Deep, both directions, item fallback, signed results, restart and baseline construction. Change one field at a time, including equal short digests, unequal valid digests, wrong route, missing proof and valid namespace translation. Require identical outcomes across readers, no premature success and unchanged scan/hash counters. Verify both D1 labels in Jobs before and after restart, including an offline endpoint. Update business rules, UI, artifact and recovery contracts.

Use a controlled clock to test immediately before, exactly at and after the configured deadline (default 24 hours). Cover an endpoint restarting with the Orchestrator offline, repeated failed recovery, a deliberate pause longer than 24 hours, an uninterrupted long run and an already expired file lock. Prove an expired run never resumes automatically, even after reconnection. Verify that reconciling existing evidence cannot restart file operations and that a fresh, separately approved run remains possible once previous writers are ruled out.

### Stage 3 — Bind completion to immutable evidence

**Accepted · Persistence and recovery · H3 · Decision D1.** In `JobCompletionService`, `JobMetadata`, `FileSystemJobStore`, `JsonlActionEventLog` and `ReportBuilder`, bind the pending revision to the reviewed plan, terminal action snapshot or verified journal prefix, verdict and any settled generation. Validate the entire binding on retry. Only replay publication. Keep diagnostic uncertainty visible and preserve valid partial cancellation reports.



Interrupt every publication step in `OrchestratorJobRecoveryServiceTests`. Retry intact, with a shortened journal, a valid substitute plan reusing action IDs, and a different baseline generation. Require the exact same revision and counts in metadata, both reports and the published generation on intact retry. Block mismatches without transfer or rollback of a published generation. Update ResumeRecoveryDesign and persistence rules.

### Stage 4 — Keep incomplete history from strengthening a deletion

**Accepted · Policy and integration · H10.** Separate display listing from authoritative history in `FileSystemJobStore`, `OneWayReviewHistory` and `TwoWayPlanner`. Record completeness per provable lineage. When a newer write cannot be ruled out, explain the uncertainty and require a decision for affected items. A genuinely unrelated job must not invalidate known history. Preserve explicit choices, approval and Fast's zero content reads.

Store A then B for the same pair. Hide or damage B's summary, remove one side and restore the survivor to A's metadata. Compare Review and Refresh with intact, incomplete, repaired and unrelated histories. Repeat for two edited sides. Stop on any new automatic deletion or silent loss of prior approval. Update Review behavior and the manual.

### Stage 5 — Keep waits visible and terminal counts authoritative

**Accepted · Status and UI · M3, M4, R1.** Add a deterministic HTTP test that opens progress.json exclusively during a source lock and another that simulates a transient replacement gap. In `OrchestratorStatusQueries` and group projection, preserve live `EndpointFileWaits` independently of a missing checkpoint. Represent unavailable telemetry honestly. Queue bounded repair outside polling. Keep the two-minute record policy for authoritative records. A stale progress sample must not outvote a terminal summary.



* Trace `RunPreparationDirector` → `WizardTaskService` → `WizardStepViewModels`. Surface first-file and zero-byte Deep waits even without totals. Update and clear on message-only changes. Exercise two waits, release and expiry. Preserve the Deep activity stream.
* Drop the final checkpoint write in `ProgressTrackingActionEventLog`. Compare list, single, group, retained Review and both reports before and after restart. Bind counts to the completion revision or journal position. Exercise R1 on both endpoints, with no arbitrary sleeps in assertions. Repeat the 28 × 200 poll workload and require zero lost active waits, zero invented failures and no stale notices after release. Update status contracts, UI behavior and recovery docs.

### Stage 6 — Separate payload attempts, blocked paths and internal records

**Accepted · Endpoint I/O · H4, M1, M2.** Capture the Stage 7 cost baseline before changing row traversal. Classify faults at the read, write, identity, proof and intent boundaries in `EndpointWorkService`, its lock handling, `EndpointMirrorWork`, `EndpointFinalization`, `WindowsEndpointPathPolicy`, `SystemFileSystem` and `JsonEndpointWorkArtifactStore`. Match returned and thrown failures. Keep three total attempts for eligible precommit payload faults. Keep offline storage, locks, interruption and internal record contention out of that budget.



Test one failing row before two good rows on each endpoint. Exercise access denial, transient read, persistent write fault, exclusive identity handle, replaced disallowed path, locked intent alone, locked stage alone, locked final file alone and lost rename acknowledgement. Verify the right path, attempts, original deadline and unchanged policy on retry. Test single and batch work, restart after expiry and zero subsequent probes. Stop on policy bypass, replay or starvation. Update SR-JOB, service standards and lock guidance.

### Stage 7 — Release worker capacity and bound repeated work

**Accepted · Scheduling and measured performance · H6, M8.** In `EndpointWorkRunner`, `ScanFileWaits`, volume scheduling and `FileEndpointRunPreparationWorker`, separate waiting work from executing slots. Bound accepted backlog, preserve signed claim ownership, cancellation and original lock journals. Distinguish absent workers from a known queue. Four waiting requests must not exhaust the five-minute pickup budget of a healthy fifth.



Use a controlled clock and five scan requests within one preparation. Park four and let the fifth finish on an idle volume while another job remains blocked. Test release, cancellation, restart and expiry separately. Compare the same large batch with 1, 100 and 1,000 blocked rows near the start and end. Record artifact opens, journal bytes, per-poll work and peak memory before and after. Remove repeated completed-row and whole-lock-set work where measured, using revision-bound cursors or bounded deltas with validated reconstruction. Prove missing or corrupt optimization data cannot skip work. Require evidence of bounded retry cost, no lost terminal rows and no weakened expiry. Update scheduling and quality docs.

### Stage 8 — Protect approved profiles during contention and writes

**Accepted · Admission and persistence · M9, M14.** Through `JsonProfileRepository`, `JobAdmissionService`, `TwoWayReviewService` and dispatch, propagate typed busy results. Release shared gates before retry. Retain the same receipt and recheck all admission conditions on reacquisition. Hold the profile before admission and during child dispatch. Release it unchanged, edited and after the contention budget. Confirm one effective job, responsive status and controls, no competing job start and only a real change invalidates approval.



Align `ProfileValidator`, `OrchestratorEngineEndpoints` and every profile writer with the supported reader version before atomic replacement. Test unsupported create and replace, missing legacy version and valid version 1. Check listing, exact previous revision and successful reload. Stop if a caller can hide a saved definition or bypass stale-revision checks. Update profile API and persistence contracts.

### Stage 9 — Isolate job drafts and preserve unrelated fields

**Accepted · MVVM and persisted settings · H5, M13 · Decision D3.** Move draft lifetime from shared composition state to each Add, Edit or Copy window. Keep shared clients and the separate inline flow. In `App`, `JobsListViewModel`, `JobsView` and `ProfileEditorViewModel`, require a successful identity-matched load and bind save completion to its draft and revision. Keep WPF code-behind visual only. Align editor and server normalization with D3.



Open A, edit B, add C, cancel B, save A and reopen all. Repeat with missing B, delayed load and edits during save. Test a name-only change and a copy with saved endpoint IDs and machine names. Verify visible values, dirty flags, serialized profile, IDs, revisions and next Review. Preserve initial focus, keyboard flow and selection. Stop on any unintended scope change.

Test a two-pair job including a legacy `isEnabled: false` entry. Both listed pairs participate in fresh preparation before and after editing, copying and reloading the job. Reading a job must neither rewrite it nor expand an existing approval. In Review, choose **Skip** for one pair. Verify the skipped pair contributes no executable actions, including filtered descendants, and the other pair is unaffected. Verify the job definition is unchanged and both pairs participate again in a new run. Cover one-way and two-way jobs. Check FR-004, BR-FOLDERPAIR-002 and UI-FOLDERPAIR-002 against the implementation.

Correction to M13. `JsonProfileRepository` already derives the removal policy from the saved sync direction when reading, and the writer stores no separate policy field. Renaming a saved job does not itself switch a report-only policy to Mirror. Keep direction-based reviewed removals and diagnostic plan behavior unchanged. The editor correctly treats every listed pair as active. Address the inconsistent filtering of legacy flags during preparation and the loss of endpoint definitions when the editor sends an empty list on save.

### Stage 10 — Give preparation records an explicit lifetime

**Accepted · Lifecycle and cleanup · H7, H8, M6 · Decision D2.** Separate startup UI reset in `MainWindowViewModel` and `NewJobWizardViewModel` from global operator cleanup. Use a complete cancellable inventory for `WizardTaskService`, `FileSystemWizardTaskStore`, startup recovery and competing-work checks. Reconcile IDs against `PreparationControlLedger`. Distinguish busy, malformed, missing and incomplete display lists. Prevent duplicate ownership without holding a global lock through waits.



Track `RunPreparationDirector` and `FileReviewInventoryStore` references through revisions and pending receipt lookup. Make cleanup preview and execution revalidate identities and all live references. Open desktop B while A scans, waits and holds a combined Review. Verify B cannot start another job or cancel A by opening. Submit A's original revisions. Lock an active task across restart and a competing start request, then release, damage or withhold it. Verify single ownership, cancellation and actionable errors. Test stale preview, unrelated lookalikes, abandoned and referenced sidecars. Require logged abandonment before reclaiming only eligible temporary artifacts. No live or unknown file may be removed. Update UI-EXEC-005, cleanup and recovery guidance.

### Stage 11 — Preserve submission identity and separate claim outcomes

**Accepted · Service, clients and CLI · H9, M10, L1.** Carry committed, definitely rejected before commit, and unknown outcomes through `JobAdmissionService`, HTTP endpoints, `HttpOrchestratorControlClient`, `NewJobWizardViewModel` and `SubmitCommand`. HTTP 409 alone is ambiguous. Permit Refresh and corrections after definite rejection. Keep the exact pending request and durable receipt lookup on uncertainty. Retain the editable Review and inventory binding across changed approvals. Make the request ID recoverable after timeout or unreadable success without corrupting machine output. Preserve caller cancellation.




Separate claim disposition from terminal job result in `OrchestratorPlanSubmissionService` and `OrchestratorHostedService`. Exercise single and group stale reviews, threshold change, Skip then direction edit, committed request with lost reply, one-way and two-way admitted failures. Require no job on definite rejection, one run on retry with the same ID and no admitted job archived as a failed submission. Update API, CLI and Review docs.

### Stage 12 — Restore settings and report partial scans

**Accepted · Configuration and CLI · M5, M7 · Decision D4 for scan behavior.** Use one startup mapping from `RuntimeConfigurationStore` to both completion-sound observers. Through HTTP save false, recreate the service and desktop, verify both stay silent and test the old default. Preserve all unrelated settings.



In `ScanCommand`, consume `ScanService` error and completeness evidence. Display counts and return exit code `2` for incomplete scans. Test inaccessible entries, zero files, cancellation and a complete manifest. Inspect stdout, stderr, footer and refusal by compare and plan. Stop on a misleading success message or loss of the request/exit contract. Update CLI reference, settings docs and user manual.

### Stage 13 — Require the contracts consumers actually use

**Accepted · Structural correction and documentation · M11, M12, L2.** Audit composition before changing interfaces. Extract only necessary capabilities from `IJobStore`, `IEndpointWorkArtifactStore`, `IEndpointExecutionWorkClient` and `IOrchestratorControlClient`. Require writer ownership, complete inventories, proof, intent, revisions, Mirror support and dispatch preconditions at consumers that depend on them, including `ResumableStagedExecutor`. Leave telemetry explicitly optional. Reuse concrete adapters. Share contract tests across real stores and fakes, including opaque byte cursors with non-ASCII input, reset and truncation.



Eliminate the permissive unpaired runtime substitute from `EndpointWorkTrust`. Verify unconfigured, unsigned and foreign work cannot reach local I/O, and properly paired work still succeeds across all host roles. Add focused type headers and XML guarantees for `IEndpointLockJournal`, `IReviewInventoryStore`, `LockPass`, preparation helpers, `OneWayPlanGeneratorTests` and changed boundaries. Explain durable acceptance, absence, cursor lifetime and prohibited reads. Compare comments with tests. Stop if unsupported required operations remain silent. Refresh architecture and service standards.

### Stage 14 — Verify every finding and close the plan

**Accepted · Integrated verification, review and documentation.** Revisit the original ledger by ID against actual code and regression evidence. Require ten high, fourteen medium and two low closures plus R1 and R2. A missing case, unverified workaround, stale receipt or unresolved serious finding keeps its stage open. Run final architecture-review, code-review, ui-review, documentation-refresh and the full gate. Reconcile the walkthrough and pending release tests. Archive only under the repository's plan rules and update the solution entry.

## Overall Verification Strategy

From the repository root in PowerShell, run preflight before each change. Reproduce the defect,
then verify the affected paths. Use the local commit hook for stage acceptance. Keep the fixture
matrix in each stage and apply the [focused verification rules](../../standards/automated-review.md#whole-solution-remediation).
Use the full suite if scope is uncertain, for tooling changes, at Stage 14 and in Windows CI.

```powershell
pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode Preflight
dotnet build AegisSync.slnx -nodeReuse:false
dotnet test tests/AegisSync.Service.Tests -nodeReuse:false --filter "FullyQualifiedName~ExclusiveFileLockAllowsTheNextFileAndAppearsInJobStatus|FullyQualifiedName~FastOverwritePreservesOldFileOnStagedChecksumMismatch"
```

For each stage record its scope, owner, files, tests, before/after outcomes, accepted proposal ID, remaining limitations, docs, deviations and next stage in the completion log. The implementing agent owns fixes and automatic re-review. Use the Windows workflow for deterministic CI. Keep timing, logs, artifacts and private diffs local. Repeat UI tests on a free desktop for UI changes.

## Follow-on Reviews and Documentation

Apply code-review to every implementation stage and architecture-review at least to stages 1–8, 10–11 and 13. Use ui-review for stages 4–5 and 9–12. Review the real artifact producers and downstream readers. A larger method count by itself does not close or open a finding. Revisit exception scope and interface guarantees when composition changes.

## Documentation Impact

Run documentation-refresh alongside each changed contract and again before closure. Update the relevant numbered rules, design, recovery, CLI, user manual, progress, decision log and handoff. Keep the existing implementation roadmap and release plans consistent. Do not mark live acceptance complete based on fixtures.

## Final User Test Instructions

Automated checks are part of the closing gate. The following operator acceptance scenarios remain pending. Use matched builds in an isolated test environment with approved, disposable roots and no real jobs. Preserve the old working set and reports. The implementing agent performs automatable checks.

1. On a free Windows desktop, run the following from the checkout. Expect the interactive suite to execute without skips.
   ```powershell
   $env:AEGISSYNC_RUN_UI_TESTS='1'
   try { dotnet test tests/AegisSync.Presentation.Wpf.Tests -nodeReuse:false }
   finally { Remove-Item Env:AEGISSYNC_RUN_UI_TESTS }
   ```
2. Prepare a Fast pair with one missing file, one changed file and one unchanged file. Change direction on selected rows, then Refresh and Run. Confirm no Fast comparison hashing, visible approved removals, retained selection and checksum evidence on actual transfers. Repeat with Deep, including a same-size mismatch. In the isolated fixture, let another job write one of the same files. Remove its counterpart and restore the survivor to the earlier Fast metadata. Change to two-way and Refresh. Expect an explicit choice on that file. Check that copies under separate roots do not change unrelated decisions.
3. Open an editor for A, then B, cancel B and save A. Reload both. Check only the intended definition changed. Prepare A with changes in two pairs. Choose **Skip** for one pair in Review. Verify only the other pair executes, the saved list stays intact and a fresh run prepares both pairs. Open another desktop during preparation and during Review. Verify the first can still submit. Save sound off, restart and verify the preference.
   - Stop the isolated test Orchestrator while Review is open. Click **Run**, confirm the message and retained choices, restart the service and retry in the same window. Check Jobs and the request receipt for a single accepted run.
   - Close another unsubmitted Review by terminating only its test desktop. Confirm the next attempt needs a new comparison. Use the automated missing-status fixture to check that preparation, Refresh and Run stay blocked while an earlier job status is unknown. Do not remove live records.
   - Close the test desktop after Run is accepted. Confirm the services continue and Jobs shows the terminal result when reopened.
4. In Configuration, confirm the five wait defaults (10, 2, 2, 5, 2 minutes), save a zero lock minimum and check it survives reopening. Use disposable files to confirm that an older approved run retains its own limits. Restore defaults. On FIREBIRD and AEGIS with disposable pairs, lock one source and let another file transfer. Confirm visible waits, unaffected progress and successful recovery on release. Repeat with a destination lock through the approved deadline. Restart after expiry, release the lock and verify no later access for that action. Use the deterministic tests for precise handle counts. Confirm a fresh approved run is independent.
5. Interrupt observation after dispatch and try another job, including one with no overlapping paths or endpoints on the same Orchestrator. Verify it stays blocked while the first job is active. Use controlled fixtures to verify the two legacy status labels and the configured automatic recovery limit independently of deliberate pauses and the per-file lock deadline. Compare the endpoint outcome, action journal, reports, live counters, reservation and next baseline. Use controlled fixtures for damaged evidence and checksum mismatches. Do not damage real job records or payloads.
6. From a test shell run `aegissync scan <isolated-root> --out <new-manifest.jsonl>` with one inaccessible entry. Verify explicit counts and exit code `2`. Check that subsequent planning refuses incomplete input. Retry an uncertain test submission using the original request ID and verify one receipt.
7. Compare Jobs with the Orchestrator's run folder. Check `job.json`, `action-events.jsonl`, `current-state.json`, `reports/report.md` and `reports/report.json`. Confirm the completion revision and terminal counts agree. Check endpoint results and the recorded failure location for any unsuccessful transfers. Save test evidence before retiring test jobs. Release handles and stop only fixture processes. Preview cleanup, verify references and leave unknown artifacts alone. Record pending two-machine and installed-service tests separately from automated completion.

## Recorded Decisions

* **Waits in Settings, stages 6–8 and 12.** Ruben selected whole minutes for file locks (10),
  transfer records (2), job records (2), preparation pickup (5) and the stalled endpoint notice (2).
  Zero allows failure once no independent work remains, or immediate display for the notice.
  Capture new limits for new work. Sign endpoint limits, keep old defaults for legacy data
  and preserve in-flight deadlines. An internal proof or rename record is distinct from a
  payload. Report uncertainty at expiry and preserve evidence. An earlier payload deadline
  always wins. Keep technical polling intervals automatic and recovery in hours.

These decisions are implemented. The operator acceptance scenarios above remain pending.

* **D1 · Legacy evidence, stages 1–3 and 5.** Decision A. Keep unverifiable results distinct from success. Preserve reports and guard the paths until evidence is repaired or the endpoints are confirmed stopped. Show `Verifying...` in Jobs while the old job can still resume. Show `Finished (unverified)` once it cannot restart and outstanding writes are ruled out. Never promote unverified work to a successful baseline.
* **D1 · Automatic recovery of interrupted runs.** Capture the Settings value in whole hours on approval. Use 24 hours by default and for older runs. Zero disables automatic recovery. Exclude deliberate pauses. Each interruption has its own window, starting from the last reliable checkpoint. Only genuine resumption separates interruptions. Do not accumulate independent outages or reset the window on a restart, a failed attempt or an unchanged wait. At expiry no new work can start. Keep reservations until all writers are accounted for. The limit has no effect on a continuously active job or the separate per-file lock deadline.
* **D1 · Desktop independence.** After approval, closing the desktop never interrupts service execution. Verify the Jobs view still shows success for a 122-hour run when the user returns at hour 160. Verify three separate 18-hour interruptions can recover with the default setting, with demonstrable progress in between.
* **Current scheduling scope, stages 1, 7, 8 and 10.** At most one active job per endpoint and one per Orchestrator, even for disjoint endpoint sets. Continue independent operations within the same job. Both forms of multi-job concurrency are separate [backlog items](../../../docs/AegisSync-ImplementationPlan.md#backlog).
* **D2 · Session cleanup, stage 10.** Decision A. An active preparation or Review blocks another start. Reset only the opening desktop. The Orchestrator must establish abandonment, log it and clean up the abandoned session's safe temporary files. Unknown ownership blocks a competing start. An offline client alone does not establish that endpoint work has stopped.
* **D1 · Abrupt interruption.** Anchor the 24-hour limit to the last reliable durable checkpoint when the exact interruption time is unavailable. Periodically checkpoint long operations. Without trustworthy timing, block automatic recovery.
* **D2 · Review lifetime.** Closing or losing the owning desktop, including a power failure, discards its unsubmitted Review. The next session must prepare again. Verify ownership and cessation before reclaiming files. A failed local control request or an Orchestrator restart does not establish that the Windows desktop process exited. If Run cannot be sent, notify the user and retain the Review. After a service restart, retry the same request and recover a committed result without duplicate execution. Verify the Review can also be edited after a definitive rejection in Stage 11. Preserve any committed submission and its receipt.
* **D3 · Folder pairs in named jobs, stage 9.** Every pair listed in a job is active. The job editor has no enable/disable setting. Choose **Skip** for the pair in Review to exclude it from that run only. Remove the pair from the job to exclude it from future runs. Preserve unrelated settings, including endpoint definitions, when editing or copying a job.
* **D4 · Partial scans, stage 12.** Decision A. Explicitly report incompleteness and counts and return `2`. Preserve the separate cancellation outcome.

## Resolved review and commit decisions

Ruben authorized local commits through the hook. Focus independent review on the fix, its tests
and affected behavior, with the entire repository and Git diff available for inspection.
Perform a whole-solution review at closure. Do not push.

## Completion Log

* 2026-12-19 · H7 and H9 closed in `ed613c93` after focused gate `ddc06f090351413a8d4531b41e279bba` matched parent `7aec1200` and tree `aa461ebd4f375531203c971cfefed3d8e8e3247c`. Selected 1,638 of 1,936 discovered cases, without reusing host coverage. All 79 selected Service cases passed in 14 seconds. The other seven suites ran in full. Total 1,622 passed and 16 desktop-only cases skipped. Independent review confirmed receipt precedence and the single and group refusal contracts.
* 2026-12-19 · Stage 14 preflight `cd3d968a36e94b028af7e7d308af889c`. The updated service passed all 43 desktop cases in 63 seconds, including the end-to-end wizard submission. See `artifacts/architecture/desktop/24661cb5cbd34f1aaade31bf12e1a202/desktop.trx`. The closing gate covers all eight Release suites and whole-solution review of the 28 issues. Use the receipt lookup below to verify the exact closing revision. This covers local engineering acceptance only. Live two-machine and installed-service tests remain pending.

* 2026-12-19 · H7 and H9 correction. Both single and group tests reproduced HTTP 409 without a confirmed refusal. JobAdmissionService now translates only a blocked ownership check before staging. Admission still reconciles committed receipts first. The HTTP handler keeps the task, status and detail, adding the matching admission identity. No desktop, CLI, queue, retry or storage policy changed. Build clean in 6.46 seconds. Both HTTP cases passed in six seconds. They assert the route-specific refusal, no staged receipt, successful owner submission with the original ID and exact retry. The group case spans a restart. Keep the two additional report-only admission assertions from the closing proposal in the same fixture. Verify both Review routes, record locks, busy or stale plans and lost responses with the Stage 11 selection. Stage 14 requires another integrated pass.

* 2026-12-19 · Closing review `e022a51a005949b78659bd0d696a6c21` withheld acceptance after all eight suites passed (1,919 passes, 16 desktop opt-ins). Preflight `ff68975053254290a55af44933363e54`. The Stage 10 ownership check blocks another desktop, but Stage 11 did not identify this refusal before queue commitment. Reopen H7 and H9 together. Preserve the refusal code, task identity and receipt precedence for both routes. A disputed or unknown write must keep its original pending request.

* 2026-12-19 · Stages 1 and 4 accepted together in `7aec1200`. Gate `0b662c060b9145ef9bdea8ace0f07e3c` matched parent `c43d7b19` and tree `f5aa58d54bd3990de3fc643360ffc00df411b975`. All 1,935 discovered cases were selected with no reused coverage. The eight Release suites passed 1,919 cases with 16 desktop opt-ins. The 376 Service cases took 4 min 44 s. Independent review confirmed the recovery and copy evidence fixes.
* 2026-12-19 · Stage 14 preflight `48d353859b80482286971e238d1e72a2`. Checked matching reviews, suite results and Git receipts for all 22 remediation commits through `7aec1200`. Matched the regression table to passing cases. Extended the report test with a separate admission check for directory identity alone. Neither a changed root ID nor a changed action time can create a job. Both current and legacy variants passed in five seconds. The solution built without warnings in 14 seconds. All 349 Presentation cases passed, including the distinction between changing direction and approving a plan.
* Desktop run `artifacts/architecture/desktop/88cde80ea9164ce7bd2e370720912e59/desktop.trx` passed 43 of 43 in 59 seconds, including all 16 cases excluded from noninteractive verification. The subsequent changes affect only tests, guidance and the solution's documentation entries. The closing hook runs all suites and the independent whole-solution review. Match its receipt as described below. Keep installed-service, physical interruption and two-machine acceptance pending. The installer remains on hold.
* Review coverage included the nine production project references, both endpoint hosts and Orchestrator wiring, CLI and desktop composition, and the eight suites. Traced the endpoint journal through cancellation and retry, and the published report through Review, Refresh, admission and dispatch. The desktop displays unresolved choices and blocks Run. The Orchestrator owns the history decision. Reviewed the plan-runner guidance on scope, stage checks and final verification. No gate exceptions or baseline changes were needed.

* 2026-12-19 · Stages 1 and 4. Stage 1 review `de5e67efbe6c434face0d5e1beb9b5f2` confirmed both H1 fixes after 1,916 passes and 16 desktop skips, but required H10 in the same correction. Preflight `d91d4f66466a4531a6eb7748a3271832`. Kept both stages open for full coverage. The cancellation test now also checks the surviving rename intent.
* Both current and legacy variants of `ReplacedRootCannotAcquireCopyProofFromAnEditedReport` failed before the change. FileSystemJobStore retains the one-way completion binding. OneWayReviewHistory uses CompletionEvidence and HistoricalWriteScope to validate the report against the approved plan and publication. Only older jobs missing that binding may use ReportBuilder to replay a strict journal. Checked replaced folders, Refresh, original evidence restored, changed finalization time at admission, invalid binding, incomplete journal, dispatch, restart and Mirror queue ordering. Build clean in six seconds, two focused endpoint cases and 16 Service cases passed in 24 seconds. No file content reads for Fast comparison and no rewriting old jobs. Stage 14 and live tests remain pending.

* 2026-12-19 · Stage 1 follow-up to rejection `2f87d0a8c3d446ff8d2371ca038e0290`. Preflight `1b636a8ee23243f4988c25196401d2e2`. Reproduced both remaining H1 failures. Cancellation while queued accessed a displaced file and an interleaved retry hashed a locked entry twice. EndpointLaunchCoordinator still owns the durable interruption clock. EndpointWorkService uses journal-only settlement and acknowledges cancellation on expiry. EndpointPreparationWork supplies the check to ScanFileWaits through ScanRequest for every known retry, including retries without a slot change. No new persistence or dependency. Clean solution build in 12 seconds and 267 endpoint, scan, scheduling and recovery cases passed in three seconds. Stage 1 requires all suites and independent acceptance. H10 stays open for Stage 4. Live acceptance and packaging remain separate.

* 2026-12-19 · Stage 1 H1/D1 recovery window. All five recovered requests queued behind a held volume slot touched payloads when released exactly at the deadline. Four interrupted transfers made three attempts despite expiry on the first failure. The endpoint now checks its latest immutable launch checkpoint before further attempts, after slot acquisition and after a scan yields. Expiry returns to the journal-only settlement path. No new durable state, retry budget or dependency was introduced. All 227 focused endpoint, scheduler and recovery tests passed in three seconds after a clean solution build. These include the nine failing cases, completed proof replay, independent interruptions, park and restart, deliberate pause and continuous execution beyond the recovery window. Stage 1 requires full test selection under the local gate. The independent review covers this correction. Stage 4 remains pending.

* 2026-12-19 · Reopened Stage 1 for H1 and Stage 4 for H10 after closing review `ead51720fad9448aa7cd64051d36dc45`. All 1,906 Release cases passed and 16 desktop cases matched the interactive run. The reviewer identified a recovered request waiting past its deadline in the volume queue and a one-way report substituting the current directory identity after a root replacement. Preflight `c21e6eeda1214a1b94ebd26c369e86fb`. The endpoint must check the retained interruption before payload access after a wait or unsuccessful attempt. Only genuine progress clears the interruption. Historical assertions must agree with the original published actions before they can support a deletion.

* 2026-12-19 · Stage 14 verification proposal after cross-mode acceptance. Preflight `bed8114420f94f4088fe4ea7f7291b3c`. Commit `c43d7b19` passed independent review `453664f5ac1b4586bb41d22ed36d204d` with 1,586 passes and 16 desktop opt-ins from 1,602 selected cases. The 54 Service cases took 64 seconds. The new `QueuedMirrorPreservesReceiptAndDistinguishesBusyFromChangedDefinition` keeps the queue worker stopped throughout the test. It checks a successful retry and both refusal codes while the same job holds the queue. It passed alongside all six original Mirror cases in nine seconds. The solution built without warnings. The plan-runner skill now calls for searching assertions across modes whenever the order of checks changes. Require all discovered tests and whole-solution review of this final proposal. The receipt matching procedure and separate desktop results are recorded below.

* 2026-12-19 · Stage 4 cross-mode correction. Restored the existing Mirror binding check between receipt recovery and active-job exclusion. Two-way history is still validated under the gate after exclusion and again by dispatch. The solution built in six seconds without warnings. All 31 focused cases passed in 25 seconds, including the six Mirror failures, both active-writer cases, sequential locks, changed settings, duplicate requests and rejection at dispatch. The additional dispatch assertion directly checks that the rejected request has no job folder, including immediate rejection. No existing expectations changed.

* 2026-12-19 · Reopened Stage 4 for validation order across modes. Preflight `cf3acf9c68ec425a8e6da296afa91912`. Closing run `f917fae401e84d14bdeb0b17b1cf00fb` caught six failures of one Mirror contract. An identical request must recover the committed receipt, a new submission with a stale saved Mirror direction must report the definition change, and a competing valid submission must report the active job before reading unstable two-way history. The previous focused run covered the profile locks but missed the changed-direction assertion. Select both directions, lock, receipt, setup, group and overlapping-job contracts together.

* 2026-12-19 · Stage 14 final verification proposal. Preflight `1cd44e3cfa304427b2a8f723dfe433cd`. The focused admission correction in `e8c1b65f` passed independent review in `eee6d20b9cdf47ac9aae88149cd44a41`. All 35 selected Service cases passed in 65 seconds compared with 277 seconds for the preceding full Service run. All eight suites reported 1,567 passes and 16 desktop opt-ins from 1,583 selected cases. The dispatch regression now checks the job directory after rejection even if no polling was needed. It passed separately in three seconds. The plan-runner skill records how to check test and review scope, reopen corrections, group related regressions and avoid duplicate verification. Final acceptance requires the entire discovered inventory and the whole-solution review against this exact closing tree. Match the closing receipt as described below.

* 2026-12-19 · Stage 4 admission order. Outside the setup gate the Orchestrator checks the stored Review binding against the saved definition. Under the gate it checks for a committed receipt and active job before reading authoritative history, rebuilding the reviewed plan and validating current profiles. Dispatch independently repeats the evidence check. This removes one redundant history scan from a successful submission. The solution built cleanly in 11.66 seconds. All 11 targeted Service cases passed in 24 seconds, including both prior failures, a race for admission, profile changes, revoked proof, an intervening writer and the worker restart after queue admission. The unchanged busy-response assertions still cover both pending publication and unavailable progress.

* 2026-12-19 · Reopened Stage 4 after `f8cba39542304749b5f603766dbe8dca` reported two failures in 1,921 discovered cases. Preflight `2d004f5d337f4101ab1a9c44510f56c2`. Pending publication and an active writer with unreadable progress each produced a stale Review instead of the required busy response. Job admission must recover the committed receipt first, check the active job before consulting mutable history and still revalidate all evidence before queue commitment and worker dispatch.

* 2026-12-19 · Stage 14 verification proposal after proof revalidation. Preflight `4b269cf948984494b9c76372f68dac1d`. The focused acceptance in `bdbedc8f` used `9baaf81391ba492c9744df7fcd2437a5`. Eight suites reported 1549 passes and 16 opt-in skips. The focused gate selected 1,565 of 1,920 cases with a 32-second Service suite. A separate submission-to-dispatch regression then stopped the worker, admitted a request, removed its prior transfer proof and resumed the worker. Dispatch recorded the rejection before job creation and preserved the survivor. That regression and both settlement scenarios passed. The desktop scenarios were unchanged. Require all cases on the final tree and the independent review of the entire solution before closing the ledger. Verify the final receipt as described below.

* 2026-12-19 · Stage 4 proof lifetime. Preflight `c126da662de44ef5900f280d60a3ad11`. Fast and Checksum both accepted a deletion after the report lost its transfer proof. Preparation and both admission checks now use the same history resolver. The current proof set and uncertain paths must match the captured comparison before execution. Row edits continue to use captured one-way evidence. No user files are rehashed. The HTTP regression checks rejection before job creation, survival of the file and successful submission after restoring the exact stored proof. Rewriting a client report did not restore equivalent evidence, so the control restores the original artifact. The Debug build and all seven targeted tests passed. The focused set includes one-way and two-way history, Skip, combined submission, stale settlement and history measurements.

* 2026-12-19 · Stage 4 reopened for the lifetime of one-way copy evidence. Closing proposal `1b2335b14bfe41039aec68d58c5e36d0` passed 1,902 noninteractive cases. All 16 opt-in cases matched the separate desktop results. Independent review identified that a stored comparison could still use a revoked transfer proof on Run. Use Application's existing history policy against the captured inventories before admitting or dispatching a two-way plan. Preserve the captured observations and explicit choices. Keep closure pending.

* 2026-12-19 · Stage 14 final verification proposal. Preflight `c524dad8083b40b58aff7273669eb1a7`. The settlement correction passed independent acceptance in `1ba0f9b4` with `55a9d0e4461a4aadb7d7618562b4b353`. Eight suites reported 1556 passes and 16 opt-in skips. Both settlement cases also verified that a plan ready to run is rejected as stale when its published evidence changes before submission. The desktop scenarios and their relevant dependencies were unchanged. The final gate requires the full inventory, including both new settlement cases, and independent whole-solution review. Match the closing receipt to the Git parent and tree before relying on completion.

* 2026-12-19 · Stage 4 review `0cf5c251f15b4ffaa0aed8cd29a2cac2`. Preflight `a9c1d4e51dd047ffa41a1e0934198f49`. A copied settlement with a missing root observation failed planning before the fix. Reject malformed terminal rows and incomplete observations as invalid evidence. Removing the left member or setting the right member to null now preserves the generation and requires fresh choices on both Review and Refresh. The Infrastructure fixture consumes the internal evidence projection via test assembly access. The Debug build, 22 baseline tests and both Service cases passed. The selector recognizes the same 1,572 cases and excludes closure changes.

* 2026-12-19 · Stage 4 verification `015910028959462b86c943e136292f2b` selected 1,572 of 1,918 cases. All 24 selected Service cases passed. Eight Infrastructure cases identified a shared fixture which only published a pointer and a job status. Preflight `b9525d8637464c41aa6fce3490b7d23f`. The fixture now saves a two-way plan, approval, terminal rows, report and matching publication evidence, using the same decision projection checked in Review. Kept the original scenario assertions. The solution built cleanly, all 22 baseline tests passed, and both Service interval regressions passed again.

* 2026-12-19 · Stage 4 settlement check. Preflight `940639b4ad11473e9fcd5126a5b0fddf`. The Service regression failed with a no-op baseline and with a finalized copy. Reuse the completion snapshot, decision binding and terminal proof checks from publication. Read the verified interval once per comparison, including on Refresh. Recheck before accepting an existing Review. Missing or contradictory settlement evidence requires fresh choices. The solution built cleanly. All ten targeted cases passed, including settlement recovery and stale admission. Both variants also passed when publication moved inside the shifted interval. The test reuses the established roots for independent report damage checks and confirms restoration. The active selection covers settlement, restart, expiry, root continuity and affected history readers. No shared fixture changed.

* 2026-12-19 · Reopened Stage 4 for H10. Closing attempt `db266c8bc1314bdd8ae2a4ea9257447b` passed 1,900 noninteractive tests and matched the remaining 16 desktop cases. Whole-solution review found a shifted settlement interval could hide a subsequent writer. The correction belongs to Application's settlement check. Match the baseline to the published result before using its dates to filter history. Leave the final plan move and approval pending.

* 2026-12-19 · Stage 14 closing proposal. Preflight `7fc06e0c4f414553b9364b386780c778`. Rechecked the active stage and moved the plan only after independent acceptance of H10. The plan-runner skill now checks proposed paths and test and review triggers separately. Reopen the affected stage on a closing rejection and use focused checks before another integrated run. Preserve required fallbacks for shared fixtures and uncertain coverage. The skill validator passed and all six links and anchors resolved. The desktop suite passed all 43 cases with no skips. Verify the final eight suites and whole-solution verdict against the closing receipt as described below.

* 2026-12-19 · Stage 4 accepted again in `9eb3f3b0`, gate `be7d3c8580ea4ed6b6f7945a06608b52`. All eight suites reported results with 1669 passes and 16 opt-in skips. The independent reviewer accepted the correction. The retry selected 1,685 of 1,916 cases and verified the host evidence from the first full Stage 4 run. Service tests took 227 seconds, including 216 seconds of history scenarios. Clarified the copy-specific path comment at closure. Cross-job cases cover saved one-way and two-way writes, overlapping and disjoint receivers, unrelated actions, missing dates and direction changes through Review and Refresh. Matching inventories skipped history. One Release sample checked 1,000 small stored plans in 1.43 seconds and two published plans with 10,000 actions each in 119 ms. Differing inventories required one listing and no extra metadata reads for these disjoint cases. These are storage-dependent measurements.

* 2026-12-19 · Stage 4 review `46965c11ccb34dc4b5108c07e57748f9` used verified host coverage from `8d1d423f95bd4356a2c2406745f3b8d7` and selected 1,683 of 1,914 cases. Service test time was 218 seconds versus 251 seconds on the first shared host run. Forty-nine history cases accounted for 208 seconds of test time. Preflight `4e1d561202844b52aeee6feee6e4a314`. The Mirror-only mapping regression reproduced a false conflict. The source-only redirection control passed. History now follows dispatch for each type of write. Copies translate full paths while Mirror uses the original relative path under the mapped root. Seven mapping cases passed after correction, including direction changes, fresh Review and Refresh. The Debug solution built cleanly.

* 2026-12-19 · Stage 4 focused re-review `8d1d423f95bd4356a2c2406745f3b8d7` confirmed the shared-host run passed all 1,893 noninteractive cases. Matched all 16 opt-in cases by name to the 43 desktop passes. The reviewer found a nested mapping could change a destination even with identical roots. Preflight `91b84440b2684144826d64a45e3d762f`. The regression exposed four failures and one passing disjoint control. Both own-job and other-job history now resolve individual receivers before filtering against inventory differences. A redirected path cannot prove a copy. Unknown origins require choices. All eight focused mapping, standalone and two-way checks passed with a clean Debug build. No desktop behavior or shared test host changed.

* 2026-12-19 · Stage 4 correction. Four cross-job cases failed before the fix and both disjoint controls passed. Two additional real two-way runs then exposed unnecessary conflicts for a reverse copy to a separate left tree. Review now checks each approved receiving side against both trees. Other jobs can invalidate older evidence for the affected files, never supply positive proof for this pair. The index consumes one action list at a time. Undated writes remain uncertain. Independently ordered later copies can supersede earlier dated writes. The Debug solution built without warnings or errors. All 19 targeted Service cases passed, covering changed directions, fresh comparison and Refresh, overlapping and disjoint one-way and two-way writes, standalone and mapped paths, prior-copy selection and history measurements. Fast recorded zero content hashes. The shared host change requires full deterministic tests before focused independent acceptance.

* 2026-12-19 · Reopened Stage 4 after whole-solution review `a80b08ca0ace40c0a4249bb44e5c1339`. Preflight `2d424b16ebab490dbd246898bc114a05`. Another saved job can write the same file. Check the actual receiver and affected paths before excluding history by job or pair name. Keep the final plan move and whole-solution check for Stage 14 after independent correction acceptance. The changed HTTP host requires an initial full run under the active stage.

* Stage 14 · Follow-up to review `cda0d5aafc0d484cb09fa7ecf64fe137`, preflight `9007ac03074a4634949fc35abfe47f94`. Three more service regressions exposed substituted physical reservations. Replacing the receiver reservation with a same-volume sibling or with the reviewed root hid writes approved under a parent. A mismatched sibling was also accepted when both paths looked disjoint. Both views must now establish the same relationship to the reviewed folders, including the offset from the current receiver. The approved target is resolved in endpoint space. The physical reservation must independently corroborate it. Nesting under either tree, inconsistent identities and unverifiable mappings leave the scope unknown. Direction changes, fresh Review and Refresh cover all three cases.
* The Debug solution built cleanly. All 45 targeted Service cases and all 43 interactive desktop cases passed. The closing gate repeats all eight Release suites and whole-solution review.

* Stage 14 · Follow-up to review `99e4c33c33c349b0a2ec1e3cd8c42a02`, preflight `8221e824af2c4d388d67096f531f0280`. Added HTTP regressions for a standalone parent folder with only a published report, and for a saved pair with the same parent folder and either publication-only evidence or an incomplete job interval. The standalone and undated cases both suggested an unsafe deletion before the correction. The saved publication case already required choices. Standalone reports without dispatch evidence now leave the scope unknown. All saved-pair history uses the same endpoint, root and mapping-revision check before it can apply a relative path, whether the action list was corroborated by the dispatch revision or by a report. Direction changes, fresh Review and Refresh cover each case. The first focused run exposed an unrelated, empty, undispatched job hiding valid history. Explicitly ignore an empty action list only when there is no dispatch, publication, report or sign of activity. The existing latest-copy regression passed again after that correction.
* The Debug solution built cleanly. All 42 targeted Service cases and all 43 interactive desktop cases passed. The closing gate repeats all eight Release suites and whole-solution review.

* Stage 14 · Follow-up to review `0c2fda65b1f04bd7b84a1bb8197e7b93`, preflight `2ee135592f6f49228a7d83c3a5415ca1`. A mapped share alias and a parent folder using different relative names could both hide a standalone write. The same issue reproduced with an uncorroborated physical path and a receiver overlapping the opposite side. The HTTP fixture now supplies the configured namespaces to actual preparation, admission, execution, reconciliation and Review. Historical checks use the receiver's mapping revision, resolve target paths including child mappings and require comparable volume evidence for exclusion. The Windows adapter checks canonical volume identifiers. The Application retains uncertainty for missing evidence or overlapping trees. HTTP checks cover the four regressions through direction changes, fresh Review and Refresh, plus shared-root and genuinely disjoint controls. The alias test uses a local mapping without contacting a remote share.
* The Debug solution built cleanly. All 39 targeted Service cases and all 43 interactive desktop cases passed. The closing gate repeats all eight Release suites and whole-solution review.

* Stage 14 · Follow-up to review `5ef940306d7342a2a069c261834f2970`, preflight `c8a3293707284eb2b6dfc2a93b9df848`. Two overlapping-writer regressions failed when an older dispatch included a null volume reservation or endpoint route. Dispatch validation now rejects missing collections and entries explicitly, so the history adapter can mark uncertainty. Also reproduced a false conflict when a standalone command-line plan used the same relative names in disjoint folders. Only a verified standalone plan with disjoint approved and physically reserved paths is excluded on that basis. A control case sharing the receiver still requires choices. All four scenarios cover direction changes, fresh Review and Refresh.
* The Debug solution built cleanly. All 35 targeted Service cases and all 43 interactive desktop cases passed. The closing gate repeats all eight Release suites and whole-solution review.

* Stage 14 · Follow-up to review `c970a42d413144018a1bf864389da209`, preflight `15765a2cab224db6a34b8c496f60f854`. Both missing publication references and null plan roots reproduced through the HTTP service. Four new regressions failed before the correction. Review now detects a surviving report independently of the dispatch and completion fields, including when the summary is gone. It also checks current state and journal activity before treating an unrelated run as unpublished. A publication can narrow a gap to its corroborated writes. It cannot prove a copy. Invalid roots and null two-way evidence are rejected during decoding, before plan revision computation. With an unknown scope every differing row requires a choice. Direction changes, fresh Review and Refresh cover both null roots and both publication variants.
* The Debug solution built cleanly. All 31 targeted Service cases and all 43 interactive desktop cases passed. The closing gate repeats all eight Release suites and whole-solution review.

* Stage 14 · Follow-up to review `b2e4f297e67b4145ae1b5a4d4be687d8`, preflight `2e7ee63c5e444523a27fb68313424a3c`. Reproduced three failures through the HTTP service. Replacing the job definition and swapping or replacing both roots hid an intervening write. A published pre-dispatch refusal from another definition sharing the roots displaced valid copy evidence. Review now verifies differently labelled dispatched plans against their original dispatch revision, which covers both roots and the entire action list. It can release confirmed unrelated plans one at a time. This avoids trusting even two agreeing labels or paths. The same validated refusal rule applies to ordered jobs and gaps. Direction changes, fresh Review and Refresh now pass for all three cases.
* Expanded `PreparationHistoryMeasurements` with published jobs sharing the roots, using actual dispatch revisions, reports and terminal records. Debug samples took 292 ms for 100 published single-action jobs and 626 ms for two published plans with 20,000 actions combined. The same large plans took 40 ms using the header-only check in the synthetic unpublished case. This extra cost reads plans, never synchronized file contents. Matching inventories skipped history. Measurements depend on system load. The local sample is `artifacts/architecture/desktop/2e7ee63c5e444523a27fb68313424a3c/history.trx`. A duplicate concurrent build hit a compiler file lock. The solution build passed and the separate desktop run used its output.
* The Debug solution built cleanly. All 27 targeted Service cases and all 43 interactive desktop cases passed. The closing gate repeats all eight Release suites and whole-solution review.

* Stage 14 · Follow-up to review `0782c3746406402e897858ee458011f9`, preflight `cbbd5803ad46429d8021adf45bb9e3cd`. Four failing HTTP cases exposed hidden writes when the job and plan retained different halves of the correct identity, both records agreed on substituted labels, or a disputed plan also lost an action. Review checks each identifier independently and confirms the candidate binding against the dispatch revision. A different label on overlapping roots now triggers corroboration for dispatched or published work. The original approval can prove the affected paths without supplying positive evidence for deletion. If the approval cannot establish which files could be affected, all differing files in the pair require choices. Direction changes, new Review and Refresh exercise each variant, including continued use of independent evidence where the scope is known.
* The Debug solution built cleanly. All 23 targeted Service cases and all 43 interactive desktop cases passed. The closing gate repeats all eight Release suites and whole-solution review.

* Stage 14 · Follow-up to review `4de35fa3e06646d680277b85b07e062a`, preflight `58425651c609406c9efa29ce26bfb8a1`. Three HTTP regressions failed before correction. One removed the finish time and changed the plan's pair ID. Two shifted a whole job interval before or after a different writer. The index retains job and pair claims independently of other missing fields, checks the plan and dispatch dates before ordering, and uses the dispatch revision to confirm the affected paths. Positive copy evidence also requires publication and finalization times consistent with the job. All three scenarios now require choices on the affected files through direction changes, fresh Review and Refresh, while an independent copy remains usable.
* The Debug solution built with zero warnings and errors. All 19 targeted Service tests and all 43 interactive desktop tests passed. The closing gate repeats the full suite and the independent review.

* Stage 14 · Follow-up to review `f98c79b23e984b1facdc9183d46e2ae6`, preflight `95dbd29124bd49159c20158c026d2a36`. Reproduced an earlier write incorrectly taking priority after its finish time was advanced beyond the next run. Review considers overlapping intervals together before consuming any path. It requires choices for disputed files, preserves single-writer evidence and only excludes a pre-dispatch refusal with supporting terminal evidence. Both regressions failed before correction and passed afterwards through the real HTTP fixture.
* All 16 targeted Service cases and 43 interactive desktop cases passed. The Debug build succeeded with no warnings or errors. The measurement now records plan bytes. Checking 11,896,912 bytes in two unrelated plans took 23 ms. Checking 673,851 bytes across 1,000 small plans took 1,643 ms with desktop verification also running. Matching inventories still skipped history entirely. The full gate covers the complete proposal.

* Stage 14 · Follow-up to review `dfdd64ac10d544db94474f39f86e9296`, preflight `722bf67387c54953952cf0d956b0e546`. Three new cases demonstrated that changing a newer approval to Ignore, removing its action or moving the completion before creation allowed an older copy to suggest a deletion. Validate the dispatch plan revision before filtering writes. Exclude impossible chronology from ordering. An identity discrepancy can narrow uncertainty to its writes only when the stored revision corroborates them. A surviving report can corroborate an otherwise unreadable job's action scope for display in an open Review. It cannot provide approval or copy evidence.
* All 14 targeted Service cases passed. Tests include Review and Refresh, damage to both the status and plan, plus a larger measurement with two unrelated plans of 10,000 actions each. Checking those plans took 26 ms on this system. The repeat sample for 1,000 small runs took 1,352 ms with parallel desktop verification. These are sample times, not limits. All 43 desktop cases passed again after the correction. The solution built with no warnings or errors.

* Stage 14 follow-up · Whole-solution review `b7ac7fdc21214750b4c70cfe5891ff15` reopened H10 after all eight suites passed. Preflight `86b7b2a98f5949b0ac4ef9547672e91b`. Replacing the newer history record's definition or pair ID with a different nonblank value let an older copy suggest a removal. Both cases failed before the correction.
* Review now checks each summary against the stored plan's run, job and pair identifiers before excluding it. The storage reader projects those fields from the JSON stream. Application treats contradictory claims as gaps for either pair, limits uncertainty to the known writes when possible and requires explicit choices for all differing files when scope is unknown. No user file content is read to repair history.
* Ten targeted Service cases passed. They cover substituted identifiers on either side, changing direction, fresh Review, Refresh, unrelated files, missing or broken records, disputed evidence and the original scan-efficiency measurements. A Debug sample with 1,000 unrelated runs took 978 ms before and 1,032 ms after, including reading each stored plan for identity. These timings depend on storage and plan size. There were zero history listings for matching inventories, one for differing inventories and zero direct unrelated metadata reloads. The solution built cleanly and the repeated 43 desktop cases all passed.

* 2026-12-18 · Stage 14 · Reconciled the original review with 10 high, 14 medium and 2 low findings plus R1 and R2. Compared local receipts with the actual Git parent and tree for every commit from Stage 1 through Stage 13, including tooling and follow-up commits. Each has an independent pass and eight suite results. Earlier in-progress entries below are a history of attempts and corrections.
* Verified all cases of 57 representative test methods in the full Stage 13 gate `7bb6516001e24c72bba00da088d2735e`. The remaining method exercises separate job editor windows. The integrated desktop suite ran all 43 tests with no skips, including that case. Its local TRX is `artifacts/architecture/desktop/2d424b16ebab490dbd246898bc114a05/desktop.trx`. The final hook repeats all eight Release suites including performance cases and requests whole-solution review. The only configured exclusions there are 16 interactive cases exercised by the separate desktop run.
* Reviewed how each producer's evidence is used by subsequent readers, including retries, disputed proofs, delayed settings responses, cleanup and baseline selection. The architecture analyzer guards desktop and service boundaries. For L2, inspected the comments on acceptance, absence, lock expiry and journal durability against the implementation and the contract tests. Updated guidance for older jobs, service restart, submission retry and Refresh when earlier status is unavailable.
* Stage 13 review follow-up. The desktop fake now records direction changes and approvals separately. Tests check the right operation for an individual file or a selection across multiple pairs, a failed direction request, an unchanged direction and a run retry. All 349 Presentation cases passed. Documented HTTP 400 for negative positions and the lower-level journal reset contract. The integrated Debug solution build passed with zero warnings and zero errors.
* Locate the closing receipt under `artifacts/architecture/runs/` by matching `accepted.txt` to `git log -1 --format="%P-%T" <closing-commit>`. Inspect `selection.json`, `suites.json`, `review.json` and the test results there. Physical FIREBIRD and AEGIS acceptance, installed service checks and network interruption scenarios remain separate. No live job roots were used.

#### Representative regression checks by finding

| ID | Test methods |
| --- | --- |
| H1 | `LostPublicationReplyKeepsReservationAcrossHostRestart`, `InconsistentTerminalResultsCannotReleaseAnObservedWriter`, `CancellationWhileWaitingForVolumeCannotRestoreAFileAfterExpiry`, `InterleavedScanRetryCannotOutlastTheRecoveryWindow` |
| H2 | `DigestMustMatchTheOriginalApprovalOrSourceProof`, `ReceiverSuccessRequiresBoundProofAcrossPathNamespaces`, `QueuedWorkWaitsButStoppedWritersWithBadProofFinishUnverified` |
| H3 | `PublicationRetryRequiresTheSameEvidence`, `PublishedBaselineNeedsMatchingCompletionEvidenceAfterRestart` |
| H4 | `OnlyPayloadFaultsConsumeTheFailingRowsAttempts`, `SingleTransferRetriesOnlyPrecommitPayloadAccess` |
| H5 | `EditCopyAndAddKeepSeparateDefinitionsAndRevisionsDuringDelayedLoadsAndSaves`, `ThreeOpenJobWindows_SaveOnlyTheIntendedDefinition` |
| H6 | `FourParkedScansAllowFifthInSameLaunchButNoOtherLaunch` |
| H7 | `WizardTask_SecondDesktopCannotDisruptScanOrSubmitOpenReviewAcrossServiceRestart`, `Submit_WhenServiceIsDownCanRetryRunWithoutLosingReview` |
| H8 | `WizardTask_BusyAtRestartCannotBeOmittedOrSuperseded`, `Inspection_StopsOnLockedMissingOrMalformedRecordsAndHonorsCancellation` |
| H9 | `Submit_OnlyConfirmedRefusalReleasesTheReviewedRequest`, `SubmitGroup_StaleReviewRejectsTheWholeRequest`, `UncertainResponsesNeverAuthorizeANewRequest`, `SingleReviewRefusalIdentifiesTheRequestAndLeavesItAvailableToTheOwner` |
| H10 | `IncompleteCopyHistoryRequiresChoicesOnlyForAffectedFiles`, `DisputedCopyCannotAuthorizeDeletionAfterRestart`, `ReplacedRootCannotAcquireCopyProofFromAnEditedReport` |
| M1 | `RestrictedIdentityAndTransferRecordsExposeTheActualLockedPath` |
| M2 | `RecordAndPayloadWaitsAreIndependentAndPreserveEarlierDeadlines` |
| M3 | `PreparationPublishesDeepWaitsUntilTheLastLockedCounterpartIsReleased` |
| M4 | `DroppedTerminalCheckpointLeavesJournalAndPreviousSampleIntact`, `DeferredGroup_PublishesFinalReportsAndStatusWithoutProgressPolling` |
| M5 | `Configuration_PreservesSilenceAndUnrelatedSettingsAcrossRestart`, `EarlierHealthResponseCannotUndoSavedSoundAndSafetySettings` |
| M6 | `WizardTask_ExitedDesktopDiscardsOnlyItsOwnUnreferencedArtifacts`, `ScratchPreviewRejectsReplacedImportAndPreservesUnownedFiles` |
| M7 | `ScanReportsExactlyWhatItWrote`, `CancellationEscapesWithoutAPartialResultCode` |
| M8 | `RepeatedLockWorkPreservesEveryRow`, `SerializedJournalCostIsLinearIncludingPublicationHeaders`, `RetryHintCannotPublishFromMissingOrChangedSiblingProof` |
| M9 | `LockedDefinitionReleasesGateAndRetainsAdmissionIdentity`, `SequentialMirrorLocksRenewOnlyThePendingGroupRequest` |
| M10 | `Submit_UnconfirmedRequestWritesItsExactIdOnlyToStandardError`, `RejectsIncompleteOrMismatchedSuccess` |
| M11 | `DurableCapabilitiesCannotSilentlyReportAbsenceOrFallBackToUnverifiedDispatch`, `ReopeningJobStoragePreservesWriterExclusionAndCompletionRevision`, `RecoveryFixturePreservesWriterExclusionAndCompletionRevision`, `DesktopJournalUsesOpaqueBytePositionsAndResetsAfterTruncation` |
| M12 | `EveryInstalledRoleRequiresPairing`, `ProcessOneAsync_UnsignedRequestIsRejectedBeforeLocalIo`, `HmacTrust_RejectsUnsignedWrongIdentityAndTamperedRequests` |
| M13 | `LegacyFlagCannotDisableAListedPairAndReviewSkipIsLimitedToOneRun`, `EarlierLoadOrSaveCannotOverwriteTheActiveInlineDraft` |
| M14 | `Profiles_UnsupportedVersionCannotCreateOrHideTheCurrentRevision`, `UnsupportedWritesPreserveLegacyProfileAndCurrentVersionRoundTrips` |
| L1 | `ProcessAsync_ExecutionException_MarksJobFailedAndWritesFailureArtifacts`, `RejectedSubmissionFinishesAfterReportInterruption`, `DestinationMismatchRetainsBothDigestsAndPayloadInPublishedReports` |
| L2 | `ReviewInventoryDistinguishesAbsenceFromAnUnreadableBinding`, `DamagedOrForeignJournalCannotHideAnExpiredWait` |
| R1 | `ExclusiveFileLockAllowsTheNextFileAndAppearsInJobStatus`, `GroupKeepsLiveWaitWithoutCheckpoint` |
| R2 | `FastOverwritePreservesOldFileOnStagedChecksumMismatch` |

#### Stage history

* 2026-12-18 · Stage 13 accepted in local commit `574f9872`, gate `7bb6516001e24c72bba00da088d2735e`. M11, M12, L2 closed. Release gate passed 1,848 tests with 16 skips. Accepted tree `d580549eea28e7a62429275eeca8abb85efc383e`.
* 2026-12-18 · Stage 14 preflight `7b130c42a98343a9b69ba44cc3bfec3e`. Reconcile the 26 findings and R1/R2 with the accepted trees and fresh automated checks. Preserve separate live acceptance and perform independent whole-solution review through the closing commit.

* 2026-12-18 · Stage 13 · M11, M12, L2. Preflight `15d77bf3ad66481ba89b1d78ae021e95`. The Application ports and Service, CLI and WPF composition now require durable job, reservation, proof, intent and paired delivery capabilities. The narrowed desktop roles use one HTTP client. Recovery cannot create jobs. Removed the unpaired authorizer and moved the local endpoint simulator to test support. Clarified intent, lock, inventory and preparation contracts in code and architecture guidance.
* Before the changes four new UI ownership cases failed, a null Review inventory looked absent, and the desktop journal failed the byte cursor contract that the real adapter passed. The same journal cases now pass for both, including non-ASCII lines, truncation and stale positions. File storage reopened through another adapter and the recovery fixture pass shared writer exclusion, interruption, resumption and matching snapshot and completion revision checks. Tests cover configured and missing pairing across all three installed roles. The architecture checks prevent the new storage capabilities from leaking into Presentation.
* Requiring dispatch evidence exposed 13 failing Application cases. Supplied complete path, volume, operation and settlement evidence in their fixtures. A stale plan without its binding retains the reservation. Substituting a plan and matching dispatch still cannot publish the old verdict. A reported row failure survives an executor exception. A lost reply alone cannot invent a row failure. All 647 Application, 349 Presentation, 49 architecture, 40 CLI, 94 Domain, 324 standard Infrastructure and 13 targeted Service cases passed. Added a test for a newer failed health read while an earlier successful request is in flight. The Debug solution built successfully. All 43 interactive WPF cases passed with the narrower client contracts. The architecture ownership policy changed, so the hook requires all eight suites and independent design review.

* 2026-12-18 · Stage 12 accepted in local commit `f14942c0`, gate `e6f3523552f54a7793848be089c0855c`. M5, M7 closed. Release gate passed 1,523 tests with 16 skips. Accepted tree `5dc3e4ba0f058dbbb01d7f336f81c7b365301f1b`.
* 2026-12-18 · Stage 13 preflight `15d77bf3ad66481ba89b1d78ae021e95`. Production composition supplies one real adapter per role. Require complete inspection, durable state, endpoint proof, Mirror and dispatch evidence at their consumers. Keep one physical job adapter and one HTTP client per desktop. Move the local copy simulator to test support. Check for a page cursor expressed as an item count and a null sidecar treated as absent. Start with shared contract checks, then tighten the consumer types without moving sync policy. The accepted Stage 12 tree is the rollback point. Retire the permissive trust substitute. Test byte positions and recovery in real and simulated stores.

* Stage 12 · The independent reviewer found an older health response could overwrite a later save. Both delayed-response cases failed before the fix. Shell health and profile refresh now share the ordering of applied configuration changes with Settings. They retain the saved silence preference and the safety warning for a single new extension after releasing either old response. The solution build and all 347 Presentation tests passed. The first full gate passed 1,832 tests before review, including 313 service tests.

* 2026-12-18 · Stage 12 reproduced the lost sound preference in both service and desktop tests. Scan returned zero for denied entries and omitted counts. Both hosts now load the same runtime sections at startup. The shell holds both sound observers silent until it receives settings. The CLI reports file, byte and error totals and exits 2 on partial scans. The diagnostic manifest remains available. All 115 selected Presentation, five CLI and two service tests passed, including legacy defaults, retained unrelated settings, cancellation and downstream refusal to compare or plan. The shared service host changed to model actual restart, requiring a full gate.

* 2026-12-18 · Stage 11 accepted in local commit `460e40f5`, gate `997b55e4f2be4930a7b91b05e57a69e6`. H9, M10, L1 closed. Release gate passed 1,555 tests with 16 skips. Accepted tree `42357b767558a5ec2b8eec146c0186fe75648d28`.
* 2026-12-18 · Stage 12 preflight `4501701b30c746ee976550e8f76fe4e0`. Service configuration supplies the same startup preferences to both desktop observers. The CLI reports scan error totals, keeps partial manifests diagnostic and preserves cancellation. No sync or checksum rules change.

* Stage 11 · Gate `1f8bb01283a74a6abd40edab2e53b004` identified a test that stopped at the new strict lookup before reaching the intended write fault. The test now inserts both receipt obstructions after lookup, confirms the injected fault and verifies the exact staged counts and successful retry in all four cases.

* Stage 11 · Gate `5e313b34a1d341199f7732aae9fa4301` found that a failed receipt probe could allow a new ID and that an overlapping request could commit after a refusal. Both regressed before the fixes. Admission now shares the first result with identical waiters, handles waiter cancellation independently and treats inaccessible receipt evidence as uncertain. The publication fault still occurs after staging both children. Tests wait for claim release before checking both failure stores. Expanded coverage includes downstream failures and interrupted publication. Build and 43 selected Service cases passed.

* 2026-12-18 · Stage 11 reproduced four desktop retry/Refresh failures, malformed success acceptance and loss of the CLI request ID. The service now serializes same-ID admissions, checks for a committed receipt on rejection and names the exact rejected request. The client verifies every child and retains uncertain requests unchanged. Only a definite rejection allows corrections. Queue disposition is separate from terminal job status, including failed one-way and two-way actions. Build and 123 selected unit/adapter tests plus 35 service cases passed. The CLI retry test now also resends the reported ID after a simulated lost response and checks the original committed run.

* 2026-12-18 · Stage 10 accepted in local commit `0686c603`, gate `b3c3cf40244147a282da6153aa65491f`. H7, H8, M6 closed. Release gate passed 1,531 tests with 16 skips. Accepted tree `6db0a1f3dac8952e2a447453af256f6c68a6333e`. All 43 desktop checks passed separately.
* 2026-12-18 · Stage 11 preflight `9cba5e0cc69b4412bc2abbea2a0b1953`. The Orchestrator owns admission and queue claims. Clients must validate matching receipts or explicit rejection before releasing a pending identity. Tests cover changed safety, uncertain delivery, queue release and failure reports with no change to transfer proof.

* Stage 10 · Gate `7bc30a49e52a486fbd973e53911e440c` exposed the same ordering risk for a standalone Plan task. Reproduced loss of the plan while its task survived. Reclamation now targets only successfully retired records. Valid standalone receipts remain protected. Build passed. A queued submission correctly blocked a competing preparation, so the regression queues it after preparing and verifies that subsequent discard retains it. All seven restart and ownership cases passed.

* Stage 10 · Gate `8792e9c92ed14b37859ae6a9d2312fcc` found that a retained revision could outlive its discarded parent if completed-task cleanup encountered an unrelated file. The extended restart test reproduced the stale reference. Cleanup now removes revision records first and retains parents of surviving revisions. The restart test checks both subsequent discard and preservation of the unrelated file. Build and 36 focused service cases passed.

* Stage 10 · Gate `9d38c1f017ed4b7881307372569557f2` found a second discard could mistake a previously discarded task for a live reference. The extended service test reproduced HTTP 503. Historical task and revision paths are excluded only for discarded Reviews. Submitted paths and accepted runs remain protected. Build and 36 focused service cases passed, including repeated discard across restart.

* Stage 10 follow-up. Gate `fc0837bf2dcf47b9ac01f1bf70f3f495` passed 1,796 tests with 16 opt-in skips. Two review blockers reproduced. Receipt parsing now requires every field exactly once, checks a checksum of the small binding record and protects the preparation on unknown ownership. A control timeout during discard or cancellation leaves the Review open. Explicit caller cancellation still propagates. All 85 focused Presentation and nine Service checks passed.

* The Stage 10 correction run passed all 36 selected service cases. The Stage 7 parked-scan test could cancel its runner after the fifth scan but before a competing claim returned to Incoming. It now waits for that return decision and still verifies the exact final folder and success counts. Both variants passed in six consecutive runs. No change to endpoint execution.

* Stage 10 independent review. Gate `93f6e75eca2b40658fc84431bbdfdd92` passed 1,792 tests with 16 opt-in skips and raised four blockers. All four failed in new regressions before correction. Cancellation delivery now retries unavailable ledgers. Archived unreadable claims carry an explicit null path, while live missing paths block cleanup. The Orchestrator resolves admission receipts under the setup gate before editing or reusing a Review. A missing referenced marker protects the whole preparation. Five focused service cases, 10 submission protocol tests and 84 Presentation cases passed, including a failed and retried title-bar close. The application admission service now owns the shared idle check.

* 2026-12-18 · Stage 11 independent work while the Stage 10 decision is pending. Preflight `5bb5a0499218455f9b56af50469b6de6`. The Application submission service owns claim disposition and the published report owns terminal status. The hosted queue consumer must release an admitted claim even when the job failed. Replace the ambiguous success flag with explicit results, check one-way safety skips and two-way failures, and preserve the independent CLI and UI contracts. Stage 10 remains open.

* 2026-12-18 · Stage 10 in progress · H7, H8 and M6. Three regressions reproduced before changes. Startup issued one global clear, recovery reported complete with a locked preparation and a missing registered task vanished from the active list. Startup now resets only the local draft. `WizardTaskService` and `PreparationControlLedger` protect registered work. `ReviewLifetime` binds the local desktop process, instance and start time to unsubmitted revisions and recognizes committed receipts across restarts. `FileReviewArtifacts` records file identities and protects derived plans, imports and sidecars through revisions and cleanup. Known process exit is logged before reclamation. Missing, unreadable and mismatched records never imply idle work.
* Stage 10 checks. `dotnet build AegisSync.slnx -nodeReuse:false --no-restore` succeeded. The focused Application, Infrastructure and Presentation runs passed 11, 24 and 83 tests respectively. The 31 focused Service cases passed after correcting fixture assumptions. The Windows pipe test kept one desktop and two folder pairs through a stopped service, a retry and a further restart. It observed one admission and the same two child IDs. The two Presentation regressions first reproduced an escaping transport timeout and an unusable Run command. Run can now repeat an unavailable space check and still requires successful checks before submission. A local pipe connection attempt times out in five seconds without changing accepted jobs or file-lock waits. WPF opt-in checks passed 43/43.
* Decision on unknown status. Block preparation, Refresh and Run until every job's state is known. Keep the existing Review. The 130-case exploration exposed ten failures. Eight passed on targeted reruns. Both missing and damaged history cases now assert refusal before scanning or admission, compare existing inventories independently, and verify choices after repair. A failed Refresh initially emptied the grid. The wizard now retains its rows, filter and choices while preventing stale execution, and 73 wizard tests passed. Admission binds earlier revisions of the same draft to the committed receipt.

* 2026-12-18 · Verification policy · Local commit `7ba34274` passed independent review and 1781 tests (16 skips), gate `cb5c2c0c68944d7f85ca4096bbf41675`. A changed shared service fixture still requires full checks. Focused corrections require verified consecutive rejections, unchanged fixture bytes and the original full pass. Offline checks cover altered evidence, missing verdicts, a changed host and two successive corrections.

* 2026-12-18 · Stage 9 accepted in local commit `0dd6d29b`, gate `36d0abbdbac640fa88a6781e185a70bc`. H5, M13 closed. Release gate passed 1,499 tests with 16 skips. Accepted tree `7bb4d0d7038f4ac449e1360b91a99c9c91ebb392`.
* 2026-12-18 · Stage 10 preflight `c7d65e3b453c409c8d1d049c24bbfc60`. Establish complete preparation ownership and protect Review evidence through cancellation and cleanup.

* 2026-12-18 · Stage 9 review correction. Independent review identified a
  gap in the legacy-pair scope checks for Deep reports. Verified both stored
  flag values through local and endpoint comparison, summary, the service's
  reported mismatch and both persisted report formats. Seven Application
  checks and four Service scenarios passed, along with the solution build.

* 2026-12-18 · Stage 9. Preflight skipped a listed legacy pair and both service
  modes accepted an incomplete request. All three red cases now pass. Profile
  reads leave the saved bytes intact and fresh preparation checks exact pair
  membership. The two-pair tests apply Skip to a subtree, verify execution on
  the first pair only, and prepare both pairs again after reload, rename and copy.
  Each Jobs window has an independent editor. Saves preserve endpoint machine
  names, IDs and revisions. The Presentation suite passed 335 cases and
  preflight passed seven. Both end-to-end Service cases passed. The solution
  built and all 43 WPF checks passed with `AEGISSYNC_RUN_UI_TESTS=1`, including
  three open Add and Edit windows, a single save, cancellation, reopen and focus.

* 2026-12-18 · Stage 8 accepted in local commit `4c95753f`, gate `793e7c5a3be74a1d892c7daa8eeb5761`. M9, M14 closed. Release gate passed 1,774 tests with 15 skips. Accepted tree `992c270774cb248cdff0b8e59af2a8a4aee9229b`.
* 2026-12-18 · Stage 9 preflight `ce07bf4744224d70b50987221a0b451b`. Separate each window draft and preserve saved endpoint data. Make Skip the per-run choice on fresh preparation.

* 2026-12-18 · Stage 8 third review corrections. The second fallback passed
  1,770 tests with 15 skips. The normal plan reader had an internal wait under
  which all admission retry activity disappeared. A required admission reader
  now surfaces locked reviewed and replayed staged plans immediately. Tests
  advance the HTTP timer under sequential plan and staged-plan locks, check
  the same receipt, cancel in flight and reject renewal without activity.
  The test-only archival move hit Windows access denial once and now retries
  transient contention for at most two seconds. Solution build and 19 focused
  service cases passed.

* 2026-12-18 · Stage 8 second review corrections. The first fallback ran 1,766
  tests successfully with 15 skips. Re-review found the streaming report header
  timeout and sequential record waits needed separate coverage. A stalled TCP
  listener now proves both report header deadlines. Two real exclusive profile
  locks plus a manually fired transport timer exercise renewal for an active
  request and cancellation while the second record is still busy. The read-only
  wait query does not repeat submission. Build and all 15 focused cases passed.

* 2026-12-18 · Stage 8 independent review corrections. Pausing an admission
  immediately after gate release reproduced the competing commit. Reserve
  the retry slot before the protected read, keep delays outside the gate and
  release ownership on all exits. The owned HTTP transport now allows 210 s
  for a three-minute job-record setting on single and grouped admission.
  A timer probe also checks the unchanged 150 s control timeout and caller
  cancellation. Locked dispatch failures remain visible from a fresh group
  store and through status after moving the queue evidence. All 11 selected
  service cases and the solution build passed. The fixture change requires
  the full gate fallback.

* 2026-12-18 · Stage 8 verification. Real exclusive profile handles exposed five
  failures across six Mirror admission and two-way dispatch cases. The expired
  dispatch case now also checks the reason. Unsupported creates and replacements
  previously succeeded. Both the HTTP client and repository now reject them.
  The solution built and all seven HTTP cases and five repository checks passed,
  covering retries outside the setup gate, contention reporting, competing starts,
  committed receipt reuse, unchanged and edited definitions, legacy version
  defaulting, the winning revision, reload and a subsequent valid edit.

* 2026-12-18 · Stage 7 accepted in local commit `cbb6846b`, gate `5c01062af138494dab05b60f9bc96e88`. H6, M8 closed. Release gate passed 1,492 tests with 15 skips. Accepted tree `cc3a7b7a12ffb2d02125ac1e7d60420543e860a1`. Includes the additional scan safeguard after `143ca684`.
* 2026-12-18 · Stage 8 preflight `bb5f05fe547f4e28b399a50edb0d1e00`. Recheck admission on typed profile contention and refuse incompatible writes before replacement.

* 2026-12-18 · Stage 7 follow-up after `143ca684` (1,492 passed and 15 opt-in skips,
  gate `839deee8877a47c3aba967eb46e4c9d3`, tree `d500cebbc969d5e12a2db5e94907e08fc4990b71`).
  Preflight `f48021141d534e7280bb73d68ada7b75`. The isolated expired-scan test found one
  progress traversal before a recovered deadline. Endpoint scans now count selected work
  during the journal-protected pass. Zero traversals after expiry and one on a fresh
  operation. The independent CLI estimate and mandatory drift check remain. Build and
  all 24 focused scan and progress tests passed.

* 2026-12-18 · Stage 7 gate `ac2165e250bd46188aa4f00171608589` caught a role mismatch.
  Reproduced an AEGIS observation rejected by the Orchestrator configured with FIREBIRD
  as its local identity. Compare the signed request using the dispatch reader's pattern.
  Check both signer configurations, tampering, two-way root settlement and ownership.
  Keep endpoint-side authorization unchanged. The scan fake opens a fresh revision-bound
  session on restart.

* 2026-12-18 · Stage 7 H6 and M8. Reproduced four failed checks before the change.
  Four parked scans starved a fifth for both cancellation and release, a single lock
  reread all 32 rows, and resuming a managed observation kept resetting its pickup budget.
  Bound the runner to four executing workers by default plus 32 retained sessions.
  Yield before waiting, reacquire before volume ownership, drain on cancellation.
  A live same-launch checkpoint within two heartbeat periods defers an unclaimed
  timeout. A stale claim or another launch does not. The original signed time bounds
  managed pickup. Testing covered release, cancellation, exclusivity and restart.
* Same Release `AEGISSYNC_WAIT_STRESS=1` workload as Stage 6. With 1, 100 and
  1,000 blocked rows at either end of 2,000, warm sender and receiver polls read
  respectively 1, 100 and 1,000 states and the same number of proofs. At one early
  lock sender allocation fell from 6,995,584 to 90,352 bytes, receiver from 5,271,912
  to 73,968. Peak test process working set was 99,209,216 bytes versus 103,354,368.
  The previous late receiver already skipped the prefix. Its allocations increased
  at 1,000 locks from 12,669,608 to 14,912,312 bytes. Work still includes request
  authorization and a complete evidence pass before publishing a retried batch.
* Scan transition bytes in the fixture were 300, 30,000 and 300,000 versus
  240, 2,350,599 and 235,005,999. A separate disk test wrote 566,476 bytes including
  all headers for 2,000 transitions with 120-character details. All 21 Infrastructure
  journal and pickup tests passed, including legacy reconstruction, revision, missing
  head or log, altered, extra and truncated records. A corrupt cursor cannot conceal
  expired rows or authorize payload access. A missing or altered sibling proof blocks
  successful publication. Solution build and 641 Application tests passed.

* 2026-12-18 · Stage 6 accepted in local commit `74f2c3aa`, gate `0189c09352aa4a8e88e376434b8fbf4f`. H4, M1, M2 closed. Release gate passed 1,742 tests with 15 opt-in skips. Accepted tree `422dc647d18a757610913a1ad79478334dcfda4f`. The desktop suite also passed 42/42.
* 2026-12-18 · Stage 7 preflight `c053a83ea0d14748aa3729bd6a22b40d`. Free parked capacity without giving up ownership. Measure the same 2,000-row sender, receiver and scan workloads against the Stage 6 baseline.

* 2026-12-18 · Stage 6 gate `c324a9d4bcf64fda835a19fea0072802` passed 1,736 tests.
  Independent re-review found that reconciliation could bypass a pending proof wait.
  Four sender/receiver restart combinations advanced the action prematurely. Two result
  fallback cases read the proof prematurely. The shared settlement check now defers
  that action while the endpoint decides, even with a successful peer. A stopped
  writer cannot supply success from an unsettled row. All six regressions passed,
  plus three overwrite cases for identity, metadata and checksum access before intent.
  Solution build passed with no diagnostics.

* 2026-12-18 · Stage 6 gate `8c958c639c254d638485916a6f0950fd` stopped before re-review.
  GroupKeepsLiveWaitWithoutCheckpoint caught a FileNotFoundException while the test was
  acquiring its exclusive handle to progress.json during publication. Synchronize acquisition
  and the test move across temporary publication gaps and sharing violations. The same
  single and group assertions then passed 4/4 in Service.Tests Release, on both endpoints.

* 2026-12-18 · Stage 6 initial gate `04d35e1a70844920b508d628a96a9406` passed 1,731 tests
  with 15 opt-in skips. Independent review blocked four cases. Reproduced all four, then
  passed five endpoint cases (SingleTransferRetainsTwoFailedAttemptsAcrossALockAndRestart,
  ExpiredSuccessfulProofIsNeverReopened and DeniedOverwriteIdentityBeforeIntentDoesNotBlockLaterRows)
  and all three DesktopDisconnectedFor160HoursSeesSuccessAfter122HourUninterruptedRun cases.
  Persist single attempt counts and approved job read budgets separately. Check proof expiry
  before reading even on saved success and classify pre-intent overwrite access. Address the
  advisory on managed observation pickup deadlines in Stage 7 with the queue tests.

* 2026-12-18 · Stage 6 gate candidate. EndpointPayloadAccess counts repeatable errors, including
  returned access failures, outside rename and proof publication. Windows path and identity
  contention and busy transfer records retain the resource, diagnostic and earlier deadline.
  Settings supplies five waits through configuration, admission, claims, jobs and signed work.
  Updated service standards, recovery, SR-JOB, CLI, UI, operator and project guidance.
  Debug solution build clean. Release Application suite passed 624/624 including all six
  original failing cases, record and payload expiry, policy changes and lost acknowledgement.
  Infrastructure filters SystemFileSystemTests, FileEndpointExecutionWorkClientTests and
  FileEndpointRunPreparationWorkerTests passed 116/116. Windows permitted attributes on a
  held file, so the test exercises the conflicting identity and data opens. SettingsViewModelTests
  passed 19/19 and the interactive WPF suite passed 42/42. The three 160-hour service scenarios
  passed with a Settings edit after submission. The first test edit correctly failed stale
  revision validation before the test reloaded Configuration. The shared fixture requires full
  gate fallback. Stage 7 owns scan scheduling and retry cost, Stage 8 owns admission retry.

* 2026-12-18 · Stage 6 pre-change measurements. Six thrown access-denied and transient or
  persistent stream faults returned Running and blocked two good rows on both endpoints.
  `AEGISSYNC_WAIT_STRESS=1` with Application.Tests Release filter RepeatedLockWorkPreservesEveryRow
  measured a retry pass over 2,000 rows. The sender read 2,000 states and 2,000 proofs each time.
  The receiver did the same with early locks, or one state and proof per lock at the end.
  For 1, 100 and 1,000 locks, the in-memory artifact probe serialized 240, 2,350,599 and
  235,005,999 bytes of scan journal data including release for either placement. Process
  peak working set was 103,354,368 bytes. A one-lock sender retry allocated about 7 MB,
  a 1,000-lock retry 15.7 MB. These are isolated test-process measurements.

* 2026-12-18 · Stage 5 accepted in local commit `df6bb341`, gate `0e93e991130f441e8d02b98886468bb8`. M3, M4 and R1 closed. Release gate passed 1,453 tests with 15 opt-in skips. Accepted tree `2f222402086d9a2ec117f0656e5048f73eaa26e1`. The Jobs desktop subset passed 8/8. Revisit the missing-entire-child case in Stage 14.
* 2026-12-18 · Stage 6 preflight `30f2fa4d60964e0095e02d7295d66014`. Measure retry costs before changing traversal. Endpoints own attempt accounting and lock expiry. Infrastructure identifies native resource and operation failures.

* 2026-12-18 · Stage 5 initial gate `d0f0345c8d5f47418e9e57aca532907a` passed 1,445 tests
  with 15 opt-in skips. Independent review identified the Jobs progress bar and a group fallback
  which could show a partial total. Five new Presentation cases failed, then all 332 passed.
  Jobs binds indeterminate progress and shows a notice while totals are unavailable. Fallback
  aggregation requires complete child measurements. Restored test cancellation propagation.
  Added LargePlanProgressProjectionTests to the gate. All three passed alongside both restart cases.
  With the plan and journal inaccessible, 20 HTTP polls of 500,000 rows took 36.1 ms with
  adaptive ETA and 52.0 ms without it. The separate missing-checkpoint case recovered.

* 2026-12-18 · Stage 5. The first Deep wait and wait-only changes failed 3/3 Presentation cases,
  single and grouped HTTP lost live waits 4/4 times under an exclusive progress handle, and both
  stale-checkpoint tests reported zero finalized instead of one. RunPreparationDirector and WizardTaskService
  already transported the waits. CompareStepViewModel now displays and clears them separately from counters.
  Jobs and retained Review show notices independently of measured totals. OrchestratorStatusQueries
  projects terminal counts from published completion metadata. JobProgressRepairQueue rebuilds stale
  samples under the run writer lease with bounded journal pages and records the completion revision.
  An additional real lock denying progress replacement delayed completed reports beyond 45 seconds.
  FileSystemJobStore now retries optional progress publication at the next flush or repair. The
  authoritative record policy is unchanged.
* Verification on Windows .NET 11. Build clean. Application 602/602, Presentation 327/327 and
  desktop 42/42 passed. The focused service cases passed 8/8 including zero-byte and nonempty
  Deep counterparts locked together then released separately, two endpoints reporting waits,
  replacement gaps and final reports under a denied progress replacement followed by host restart.
  The expiry, retention and injected dropped-write tests passed. Reproduce the stress workload
  with `AEGISSYNC_WAIT_STRESS=1` and the ExclusiveFileLockAllowsTheNextFileAndAppearsInJobStatus
  filter in Service.Tests. Across 28 jobs with 200 polls each, observed 0/5,600 lost waits
  (originally 4), no invented failures and no stale waits after release. Updated the status API,
  UI and recovery guidance.

* 2026-12-18 · Stage 4 accepted in local commit `73d1f900`, gate `93ffbb9f6103430b840f67d6a85edae0`. H10 closed. Release gate passed 1,434 tests with 15 opt-in skips. Accepted tree `10dd53255b9851cb7dbd1352e030eb716f9666ac`. If history measurements are extended to malformed records, delegate through IReviewHistoryStore as the HTTP tests do.
* 2026-12-18 · Stage 5 preflight `6132a4db2e3849a6a60be8d4b81bf00b`. Application owns status projection and bounded repair. Endpoint observations own live lock messages and durable terminal metadata owns counts. Presentation displays wait changes independently of the progress denominator.

* 2026-12-18 · Stage 4 re-review `52f1f25c7915467dba169299e5102b58` found a separate load path
  for intact summaries and malformed plans. Both HTTP cases reproduced the missing Review plan.
  The history adapter now normalizes malformed records without changing cancellation or execution.
  Both reruns passed, asserting all three expected rows require choices when scope is unknown.

* 2026-12-18 · Stage 4 gate `5c3365c21408456e952dac5e00405428` passed 1,434 tests with 15 opt-in skips.
  Independent review found ambiguous duplicate plan properties and unsupported versions in damaged history.
  Both failed the expanded HTTP regression before the fixes. Both now require choices until history is
  repaired and Refresh clears the warning. The two HTTP cases and 45 storage and JSON tests passed.
  The manual now explains that unresolved rows need a direction before Skip becomes available.

* 2026-12-18 · Stage 4 reproduced H10 through the HTTP service. A malformed newer record
  let an older copy classify a restored survivor. A missing record prevented planning.
  Removing a job or pair ID also hid a possible write. FileSystemJobStore now exposes gaps
  separately from display summaries through IReviewHistoryStore. Application uses surviving
  plans to narrow the affected scope, persists uncertainty with each immutable Review
  and recomputes it on Refresh. Unrelated paths keep their own proof. With neither summary
  nor plan, the scope is unknown. Tests cover two edited sides, a missing counterpart,
  correction of the record, retained manual copy-back, unrelated writes and no Fast hashes.
  Build clean, 41 Application, 51 Infrastructure and 16 Service tests passed. Updated UI
  behavior and the manual. The Jobs list and strict reservation checks retain their contracts.

* 2026-12-18 · Stage 3 accepted in local commit `7762b67a`, gate `72c05b5e3148471ab192ce3e1d25017b`. H3 closed. The build, 1,459 tests and focused independent review passed with 15 opt-in skips. Accepted tree `2ca6160ac38b619376b18f5ec6b827d2e4808f25`. Stage 13 should document the exact pending-record comparison on IJobStore.WriteCompletionAsync for adapters.
* 2026-12-18 · Stage 4 preflight `bff8bad36f334eaa8922c066d79f9660`. Infrastructure reports gaps in the history index. Application determines which writes could affect Review. Preserve explicit choices and keep Fast metadata-only.

* 2026-12-18 · Stage 3 re-review `a9d9cea2ec1449fbac5e1e0d7f2d4694` passed 1,459 tests with
  15 opt-in skips. Reproduced journal truncation during terminal progress repair and a
  broken link to the original rejection when the journal changed between interrupted
  diagnostic attempts. Restrict tail repair to appendable jobs and keep the first decision
  linked while checking the exact latest record on replacement. Solution build and nine
  restart cases passed. The two rejection cases passed again with a stale writer check.

* 2026-12-18 · Stage 3 focused gate `44da58d4e9cd4f0096a04e9ebdec6998` passed 1,456 tests
  with 15 opt-in skips. The 40 selected Service tests took 35 seconds versus 120 seconds
  for Stage 2's full Service run. Separately verified report streaming at 10k, 100k and 500k
  rows with one journal pass each. Reproduced both independent findings. CLI writer acquisition
  now preserves pending journals, and recovery recognizes a diagnostic revision linked to a
  rejected submission after another interruption. Missing marker and missing original both
  hold admission. Settlement lookup now distinguishes absence from access failure. All ten
  CLI execute cases and both rejection cases passed. Updated the CLI and recovery references.

* 2026-12-18 · Stage 3 reproduced seven Application failures at the intent, current state,
  Markdown, JSON and metadata boundaries and four Service failures after baseline publication.
  A changed terminal row, time, verdict or plan could reuse the original revision. Missing and
  damaged journals or settlements could stall recovery or let it publish success. Application
  now binds the plan and terminal projection to one decision. Infrastructure preserves the
  journal and original disputed intent, and publishes matching totals and revision identifiers.
  The new restart tests inspect both reports, current state, metadata, the generation and
  subsequent Review. No recovery transfer or repeat root probe. Build clean, 67 Application,
  22 baseline and 36 targeted Service tests passed. See the recovery design and SR-JOB-007.

* 2026-12-18 · Stage 2 accepted in local commit `baba8372`, gate `09526f87df364e0e8ceade885b00fadc`. H2 closed. Release build and all 8 suites passed, 1,673 tests and 15 opt-in skips. Separate desktop check passed 42/42. The focused reviewer confirmed the durable rejection marker and fresh choices after disputed settlement. It suggested optional nested folder coverage and a named predicate if recovery grows. Accepted tree `27610bd5bbdd94dc7a17a1516a093cd5cbb2b675`.
* 2026-12-18 · Stage 3 preflight `4bf2acece1534b59ab04e52acd28d1f5`. Application owns binding the saved decision to its reviewed plan, terminal rows and generation. FileSystemJobStore owns atomic publication. Jobs and the next Review must observe a consistent decision without replaying writes.

* 2026-12-18 · Stage 2 gate `f382a3e656304a53955e58a027b2212c` passed 1,671 tests with
  15 opt-in skips. Reproduced both independent findings. Interrupted rejection publication
  kept a job Running, and a disputed baseline automatically created an empty folder and root.
  Submission now records rejection before dispatch at creation. Recovery requires that
  evidence for a failed intent with no assignments. Review leaves independent folders
  unresolved and creates parents for approved copies. All 33 focused Service cases passed.
  Rechecked the negative case by withholding and restoring the rejection marker on restart.

* 2026-12-18 · Stage 2 full fallback `e7db28c11ed6455e9ca993d1a269603d` passed all 267 Service
  cases but exposed eight Infrastructure fixtures with a generation and no settling job.
  Published the matching run through FileSystemJobStore in TwoWayBaselineTests and reran
  all 22 baseline cases successfully. Existing behavioral assertions retained.

* 2026-12-18 · Stage 2 gate `0147890d3bec4178b40fc3f0bfaf9262` passed 1,666 tests and
  skipped 15 opt-in cases. Reproduced four failures from the review. Missing and empty
  dispatch proofs released a pending endpoint copy, an unreachable uncontacted destination
  acquired a wait timer and an already-published generation from a disputed job proposed a
  deletion. Validate dispatch shape before pending recovery and distinguish an unknown
  request from observed work. Brought the Stage 3 baseline-consumption safeguard forward
  because it protects Stage 2's new diagnostic outcome. Compared the exact same interruption
  with an intact and a truncated journal through restart, reports and a fresh Review.
  The disputed generation remains for diagnosis and requires fresh choices. All 29 targeted
  Service cases and 58 Application cases passed. Stage 3 still owns immutable publication.

* 2026-12-18 · Stage 2 gate `42ef221b70204905994ab5f4d54ddfe8` passed 1,664 tests, 15 optional
  skips. Reproduced both independent findings. A consistent but conflicting pending Fast digest
  published as Completed and an undelivered destination showed an elapsed wait. Use the same
  report snapshot for read-only endpoint reconciliation after cessation and start waits on a
  request or real progress. The two counterexamples now pass, together with all 23 targeted
  Service cases and 55 Application recovery cases. No new file operation during publication.

* 2026-12-18 · Verification policy preflight `aee2ae049ddb4a328c157046518e7377`.
  Local tooling commit `d79df1d6` passed the full gate `d84efd46f13e473d869ab03637e66254`,
  including 1,573 cases, 15 WPF opt-in skips and independent review. Earlier reviews identified
  aliasing and named theory-row controls. Added syntax checks and negative fixtures for both.
  A local Release trial selected and matched five Service cases across two classes, including
  all theory rows. Keep independent review for changes to coverage. Use one acceptance pass
  through the commit hook. No remote action.

* 2026-12-18 · Stage 2 review `7395ed5567884b42a6ced785a88064f3` passed 1,659 tests
  with 15 optional skips. Review identified missing sender outcomes, old pending intents without
  proof and premature retirement of wait indicators. Reproduced 16 failures in the 17 queued,
  silent and restart Service cases. Bound observations to routed work and retained them until
  request retirement. Required sender evidence for completed batches, rechecked pending success,
  and retained an invalid intent as disputed under a new diagnostic revision. All 17 passed.
  Three Application success fixtures supplied only a receiver. Added the sender proof and
  verified all 55 reconciliation and recovery tests. Stage 2 changes the shared HTTP fixture
  and therefore requires full fallback. The immutable snapshot binding remains in Stage 3.

* 2026-12-18 · Stage 1 accepted again through the full pre-commit gate. Commit `02cf92f1`
  and receipt `1f1892eff0b240af8b0a9c6c5a284326` cover the isolated Stage 1 tree with the additional restart,
  cancellation and lock regressions. 1,573 passed and 15 opt-in tests skipped across eight
  Release suites. The earlier opt-in WPF run passed 42/42. The full commit hook performs
  acceptance on the exact staged proposal. Use it at the authorized local stage boundaries.
  Stage 2 now has its own independent review.

* 2026-12-18 · Further Stage 1 pre-commit corrections. Reviews `db80810d9f824d1eb49d4a62ed3918b9`,
  `026ae16041944a86a9c385fd4605b5a2` and `80d7ce1df2ff43ab93199dd90b6131c6`
  respectively found rowless Mirror and operator cancellation gaps, incoming dispatch
  cancellation, and a resolved lock outliving its successful handoff. Reproduced each case.
  Require the successful Mirror source batch and source row before projecting receiver
  success. Cover an explicit two-way folder creation with a dependent child copy. Route both
  cancellation forms through the same settlement and inspect the durable proof before parking
  or expiring a prior lock. Test receiver rename, unchanged proof time, no new payload access,
  no renewed recovery, Orchestrator reconciliation and signed order of mixed rows.
  The combined working tree passed 589 Application tests and the prior focused service
  rerun passed 33 tests.

* 2026-12-18 · Ruben authorized local commits at accepted stage boundaries with the full
  pre-commit gate. No push. Pre-commit review `f6790cc5c3b4463fbfa547e201e7915c` reopened
  Stage 1 after the original acceptance of tree `30dacc73`. Four new regression cases failed
  before the correction. Endpoint recovery now writes recovered ownership before requeueing,
  retains the conservative deadline while parked and recognizes an already published source
  proof at expiry without payload access. Orchestrator reconciliation now disputes contradictory
  Mirror rows before recording progress or dispatching dependent work. Recheck the staged
  proposal separately from the active Stage 2 changes.

* 2026-12-18 · Stage 2 gate `f4f1fb197f2a4fea89eb6de79f8d3494` passed 1,644 tests with
  15 opt-in skips. Full independent review found a late settlement request, invalid JSON row
  handling and contradictory but individually plausible Fast digests. It could not cover
  the entire cumulative proposal. Ruben authorized local commits of accepted stages through
  the full hook. Do not push. Four new tests failed before correction. Recheck all writers
  after settlement preparation, read terminal envelopes independently and match the journal
  proof to the validated receiver on both incremental and complete replay. Application passed
  582 tests and the focused service rerun passed 11. Verify real endpoint startup as well.

* 2026-12-18 · Stage 2 corrections after independent review. Supersede older history before
  excluding disputed runs and require verified transfer evidence for each usable copy.
  Cancellation still checks every routed queue. Distinguish invalid item records from an
  unreachable store. After expiry, report invalid evidence without touching payloads.
  Retire requests on one matching terminal envelope even if its item rows conflict. Preserve
  that dispute for the Orchestrator. Exercise silent Mirror and two-way queues over HTTP.
  Solution build clean, 582 Application, 105 targeted Infrastructure and 63 targeted Service
  tests passed. The first restart fixture polled metadata before admission and now waits for
  the published job. Carry the reviewer suggestion about segregating journal capabilities
  into Stage 13. Independent re-review remains required.

* 2026-12-18 · Stage 2 gate `29d44a9b37194d1389516eb2615750a6` passed the Release build and
  1,634 tests with 15 opt-in skips. WPF passed 42/42 separately. Independent review blocked
  acceptance on history reuse, cancellation while a request remains outstanding, malformed
  evidence, expired item processing and recovery between result publication and claim retirement.
  Correct these before advancing.

* 2026-12-18 · D1 clarification for Stages 3 and 4. If a two-way settlement was published
  before a crash and a damaged journal prevents proof of completion, preserve the baseline
  for diagnosis and show `Finished (unverified)` after all writers stop. Require a fresh
  comparison and explicit choices for affected deletions. Never roll back a published generation.

* 2026-12-18 · Stage 2 implementation under verification. Application checks signed dispatch,
  route, translated stage and final path, source handoff, length and SHA-256. A verified
  finalization carries transfer proof into the action report. Jobs, run details and reports
  distinguish `Verifying...` from the terminal `Finished (unverified)`. Show elapsed minutes
  after two minutes without an observed update. This display threshold is an implementation
  choice and does not change any timeout. Settings, Review, deletion and hashing costs are unchanged.
  The first ten live fixtures reproduced eight false successes. The expanded
  `FileEndpointExecutionWorkClientTests` passed 90/90, including 54 variants with reversed routes,
  translated views and item fallback. Application passed 580/580 after updating test executors
  to provide real finalization fields. The focused service run covering `TwoWayServiceTests`,
  restarts and the new `QueuedWorkWaitsButStoppedWritersWithBadProofFinishUnverified` matrix
  passed 88/88. Reconnect after two injected source outages now tests the contradictory state.
  The first full run exposed an unrelated saved row masking a known failure plus two obsolete
  fixtures. Corrected the reader to preserve a failed batch in that case, moved the simulated
  endpoint request out of the queue before asserting cessation, and supplied actual per-item
  results. Focused reruns passed. Pending independent acceptance.

* 2026-12-18 · D1 clarification from Ruben for Stage 2. Once every endpoint confirms it has
  no work left, missing or contradictory transfer evidence immediately means
  `Finished (unverified)`. Do not start a second waiting interval, issue more work or
  publish a baseline. Queued work, a crash, silence and a deadlock do not establish
  cessation. Continue waiting and show the duration of a prolonged wait for an endpoint.
* 2026-12-18 · Stage 2 preflight `5946c8c8071142fc97a91607704da91d`. Seven of 11 initial
  `EndpointCompletionEvidenceTests` cases reproduced H2. Short, nonhex, overlong and
  space-padded equal values were accepted. Matching MD5, SHA-512 and empty algorithm labels
  were also accepted. Application owns semantic proof validation. The endpoints supply
  durable results and proof files and Infrastructure reads them. Preserve Fast and Deep
  comparison costs and all transfer and finalization safeguards.

* 2026-12-18 · **Stage 1 accepted, H1 and R2 closed.** `pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode Accept`
  exited 0 on `d32b1f12066d7c2a2f43d3777cc3e486a5802f06-30dacc73cceeabb57a8079bfe2c3505ef69699e2`.
  Local run `artifacts/architecture/runs/c3519ca0b33e43d797453427f9cd0955` contains the exact
  receipt, Git proposal, reviewer verdict, architecture checks, inventory and eight Release
  suites. 1,562 passed, 15 opt-in skips. The separate WPF run passed 42/42. Debug build
  passed with zero warnings. All 24 focused restart cases passed. The independent reviewer
  verified the last two injected outages and suggested also testing reconnection in Stage 2.
  Keep matched builds. No installed-service or live two-machine test and no commit.
  Stage 2 begins with common proof validation and the D1 job display.

* 2026-12-18 · Stage 1 focused review `8a2ce143ef47452b8a2ce797ab6cc4f7` passed 1,560
  Release tests with 15 optional skips. The source could go offline after checking terminal
  artifacts. Both newly injected disconnections reproduced dispatch, one before and one
  during the item read. Required evidence reads now check availability on each side.
  Endpoint replay and reconciliation share the exhausted failure rule.

* 2026-12-18 · Stage 1 focused review `0ec6fadcba904797ba96bdd18b98e117` passed 1,554
  Release tests with 15 optional skips. Four more regressions showed that settled failures
  in item state before batch publication could disagree with the receiver or journal.
  Recovery now resolves both sides for each approved copy before appending any transitions.
  A present batch row takes precedence over saved state. A retryable failure remains distinct
  from a settled one. The two positive controls verify those distinctions.

* 2026-12-18 · Stage 1 focused review `2f1d53288ea146dcae98081f7de99166` passed 1,547
  Release tests with 15 optional skips. Five restart cases reproduced contradictory results
  for previously settled actions. Compare endpoint outcomes with the replayed journal before
  projecting any transition. Source success alone is compatible with a later receiver failure.
  A contradiction retains ownership and cannot renew the interruption or start a removal.
  Two further cases reproduced a failed source row combined with a successful receiver row
  or state before replay. Both must hold dependent work even without a prior journal event.

* 2026-12-18 · Stage 1 focused review `1de216b045d84598bf8a71f57c46fa76` passed 1,543
  Release tests with 15 optional skips. A terminal failure without a destination path could
  fall back to older saved success. Reproduced that case plus a wrong relative path and size.
  Validate the terminal batch before any transitions and prefer its rows across roots.
  Only an absent row permits item fallback. An already finalized copy with duplicate results
  also blocks dependent work. Zero-warning build and focused tests passed (9 restart cases,
  567 Application, 36 execution client). Independent acceptance pending.

* 2026-12-18 · Stage 1 focused review `c617cd4dfa9947a28fdbcdee7c01fa73` passed 1,542
  Release tests with 15 optional skips. The remaining blocker reproduced with a single
  terminal batch claiming both success and failure for one copy, a saved successful row and
  a pending directory removal. The executor was invoked once. The shared Application reader
  now treats any duplicate action ID as disputed before any projection or fallback. Check
  the interruption anchor, absence of synthesized success and zero dispatch on restart.

* 2026-12-18 · Stage 1 review `0f4fd789e0d446b982596e726111c691` passed 1,537 Release tests
  with 15 optional skips. All four blockers reproduced in five cases. Preparation now publishes
  definitive scan failures separately from retryable terminal writes. Recovery checks one
  dispatch owner per pass, even after fresh progress. All routed terminal evidence must agree
  before using saved item state. Future copy and Mirror times cannot grant a new window.
  Rejected submissions retain the approved hours. The first correction raised an exception
  for an unexpected operation ID. The revised reconciliation outcome carries an explicit
  dispute with no synthesized events. Debug build, 567 Application tests and 27 deferred
  completion tests passed. Exact proposal acceptance pending.

* 2026-12-18 · Stage 1 review `27f0b53ab9344d24a03bcdbea730ee92` passed 1,528 Release tests
  with 15 optional skips. All 42 WPF tests ran separately with desktop tests enabled. The reviewer
  blocked four cases, reproduced in Application and Infrastructure. Endpoint and Orchestrator
  now distinguish original work times from proof replay and batch publication. Signed control
  history separates deliberate pauses from a missed Resume and later outage. Mirror policy
  rejection releases the launch. Execution-time root observations require unambiguous cessation.
  The Debug solution build passed with zero warnings, as did Application (566) and the execution
  client suite (36). Independent acceptance remains pending.

* 2026-12-18 · Stage 1 review `082569abbc9141629bbaa7121189364e` passed 1,508 tests with 15 optional
skips. Independent review blocked five paths. Reproduced nine endpoint failures and a late Mirror
dispatch. Routed rejected and completed requests through common settlement. Preserved signed pause
revision ordering and retried acknowledgements from the working claim. EndpointPublicationGuard
rechecks delivery eligibility for execution and two-way verification.

* 2026-12-18 · Stage 1 scope clarification, preflight `663af514cbdf4700b6bf887b20649311`. Ruben confirmed
per-interruption timing and newly approved runs only. Settings, group receipts, queue, job metadata
and signed endpoint requests now carry recovery hours. Independent controlled-clock regressions
reproduced cumulative downtime in endpoint and Orchestrator recovery. Both passed after clearing
the interruption on durable progress. The disconnected desktop case passed at 0, 24 and 36 hours
with a simulated 122-hour service run and a new client at hour 160. Fresh Jobs view model, Settings
validation, WPF binding, persisted configuration reload and signature changes passed focused checks.
Full acceptance remains pending.

* 2026-12-18 · Stage 1 direct review `750298e0e7534ee5bce687c121482081` on tree `8bce5ad9`
passed the build and 1,500 noninteractive tests with 15 optional skips. Full review blocked
four additional recovery paths. Reproduced nine failures in the real worker, job store and
hosted submission queue. Bound pause exclusion to the signed Resume timestamp. Retain the
working claim on access failure and retry the journal separately once the request moves.
Persist the interruption before recovered Created jobs become Running. Atomically mark
abandoned claims and carry their submission time through admission and durable job creation.
Existing store doubles now accept the optional interruption timestamp. Debug build, 549
Application tests, ten SubmitProtocolTests and four OrchestratorDeferredCompletionTests for
Created and orphaned submissions passed. Await fresh full acceptance.

* 2026-12-18 · Stage 1 direct review `bfb276a069d744b0867b85f5f72e760a` read the Git diff, changed
files and unchanged dependencies on tree `e7ba1ec6`. The Release suite passed 1,490 cases with
15 optional skips. The reviewer blocked six recovery paths. Reproduced each before correction.
FileEndpointExecutionWorkClient now distinguishes prepared and attempted requests. A restarted
HTTP fixture settles a failed source without sending its destination and admits the next launch.
EndpointLaunchCoordinator keeps the original interruption deadline through parked retries.
TwoWayRunVerification can only reuse saved settlement after expiry. EndpointWorkService releases
claims on terminal replay. JobCompletionService requires a lifetime inspector for routed work.
EndpointSourceFailureReader rejects disputed results. Application passed 545 tests and six
focused Service cases passed. Added conservative checks for legacy and malformed dispatch entries.
Full acceptance pending.

* 2026-12-18 · Stage 1 review tooling, preflight `422ad28df3b44abb9e81ca8eebef6516`. The oversized request
and an interactive approval failure reproduced before correction. The installed Codex CLI with explicit
Windows MXC isolation and noninteractive read-only settings read the diff and source. A native probe
verified all 62 changed paths against the parent and proposed tree, read an unchanged file and a new
file, denied write access and left the checkout fingerprint intact. The gate now lets the reviewer
read the full solution, Git refs and prior review evidence directly. Offline gate and hook fixtures
passed including partial staging, new working objects and transformed files. Repeat full acceptance.

* 2026-12-18 · Stage 1 verification checkpoint. A crash fixture first reproduced a probe of a stage after an administrator revoked its path access. Shared `EndpointPayloadPaths` checks now prevent that probe, preserve the mismatch and report an unconfirmed location. Expired recovery uses journal evidence only. `dotnet build AegisSync.slnx -nodeReuse:false --no-restore` succeeded. Local `pwsh -NoProfile -File tools/architecture/Invoke-Gate.ps1 -Mode CI` run `44bc677ae9f541e6abcd9aa4a36931f0` passed the Release build, all eight test inventories, architecture checks, performance cases and gate self-tests. 1,490 passed, including 200 Service cases, with 15 opt-in WPF skips. No desktop or live two-machine acceptance was performed. The large-class, constructor and branching signals still require independent review. This run issues no acceptance receipt. The 42 current source files alone exceed the review input limit. Stage 1 is unaccepted pending the above decision. No other stage has started.

* 2026-12-18 · Stage 1 additional evidence. The Service fixture now restarts the HTTP host over the same spools after loss of either publication acknowledgement. Both cases retain reservations and finish the original transfer. A two-way case injects an unreadable progress sample while one direction is locked. The other direction finishes, an overlapping job is rejected and the baseline advances only after the remaining transfer. Continuous work and a three-day pause both survive the 24-hour boundary. Three ambiguous restart cases, two live observation cases and their cancellation checks failed before requiring consistent terminal evidence in Application. Recovery, live status, control, launch ownership and reconciliation now share `EndpointCessationEvidence`. Solution build passed with zero warnings. Application passed 539 tests and the execution client passed 30.

* 2026-12-18 · Stage 1 acceptance remains open. Initial Release verification found a future-clock assumption in two group cases. Corrected local time anchoring and added a skew test. Gate run `89352ebc6c7b471fbb4c4abb2e0390db` on parent `d32b1f12`, tree `21f07c8d`, passed 1,480 tests with 15 opt-in skips. The independent reviewer rejected the input before inspection with `input_too_large` (1,609,129 characters, maximum 1,048,576). No review verdict or acceptance receipt was issued. See the local log under `artifacts/architecture/runs/`. Resolve the review capacity decision and repeat full acceptance with the additional changes before advancing to Stage 2.

* 2026-12-18 · Stage 1 candidate. H1 reproduced with three injected dispatch and observation failures and four malformed or wrong-identity response cases. Four admission checks reproduced competing launches. Endpoint and Orchestrator restart fixtures initially ran at the exact 24-hour boundary and beyond. Added endpoint-local ownership and checkpoint persistence, explicit rejection versus uncertainty, routed cessation checks before completion, admission under the shared gate and recovery guards. Updated the safety, recovery and system architecture documents. Read additive interruption and disposition fields conservatively, require matched services, and retain prior evidence. Debug solution build passed. Application 534 passed, Infrastructure 232 passed with two opt-in skips, Service 197 passed on targeted iterations. The first Service run failed eight assertions involving rejection precedence and settlement timing. Fixed stale Review diagnostic precedence and asserted earlier rejection and single-pass lock settlement. Full candidate acceptance and independent review pending.

* 2026-12-18 · Stage 1 preflight `13a1c16410164df6910c158bf09d7dfb`. Reviewed all 14 stages. Ruben settled abrupt interruption and desktop loss above. R2 reproduced 3/3 with a real HTTP fixture reconciling on each side of the move. Both observations were prematurely terminal. After separating the endpoint's disposition from the mismatch, `dotnet test tests/AegisSync.Service.Tests --no-restore -nodeReuse:false --filter FullyQualifiedName~FastOverwritePreservesOldFileOnStagedChecksumMismatch` passed 3/3. H1, remaining recovery cases and acceptance pending.

* 2026-12-18 · Ruben confirmed D3. Membership in the saved job makes a pair active. **Skip** in Review applies to one run. Updated the scope and regression checks for M13.

* 2026-12-18 · Ruben approved 24 hours from interruption for automatic recovery, excluding deliberate pauses. Recorded endpoint enforcement and boundary tests.

* 2026-12-18 · Recorded decisions 1A, 2A and 4A, current single-job limits and future concurrency backlog. Corrected the M13 deletion-policy example after tracing saved profile loading.

* 2026-12-18 · Planning baseline. Safeguards committed at `d32b1f12`, accepted tree `cda0bb6cdecefbcbfa775f8b353c5d661e6a687a` with 1,463 passing tests and 15 opt-in skips. Separate desktop run passed 41/41. Isolated diagnostic fixtures reproduced R1 and R2. No application finding has been closed.
