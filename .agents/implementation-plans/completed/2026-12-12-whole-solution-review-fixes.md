# Implementation Plan – Whole-solution code-review fixes

Status: Completed  
Created: 2026-12-12  
Last updated: 2026-12-12  
Owner/context: Ruben and Codex. Baseline `8ec4589`. Ruben confirmed implementation of all seven fixes.

Related guidance includes [AGENTS.md](../../../AGENTS.md), the [project guide](../../../docs/PROJECT-GUIDE.md),
[safety requirements](../../../docs/AegisSync-SafetyRequirements.md), [system architecture](../../../docs/AegisSync-SystemArchitecture.md),
[recovery design](../../../docs/AegisSync-ResumeRecoveryDesign.md), [CLI reference](../../../docs/AegisSync-CliReference.md),
[UI behaviour](../../../docs/AegisSync-UIBehaviour.md), the architecture, coding, persistence, service and UI standards under
`.agents/standards/`, and the repository's implementation-plan, plan-runner, architecture-review, code-review and documentation-refresh skills.

## Goal

Correct all seven whole-solution review findings, bring authored C# comments into conformance, and verify physical path ownership
and staging capacity across FIREBIRD and AEGIS. Update the safety and recovery docs from the implemented behavior.

## Scope and ownership

Preserve the current runtime topology, layer dependencies, Windows and .NET 11 targets, signed endpoint work, explicit review,
checksum verification and the absence of implicit deletes. Keep public formats stable where the correction does not require a change.
Application owns admission and recovery decisions, Infrastructure supplies Windows filesystem evidence and I/O, the two endpoints
execute their approved roles, and Presentation consumes bounded progress. Limit refactoring to seams needed by the fixes. Record
independent SOLID and reuse findings with evidence. The active endpoint autonomous recovery plan continues to own physical acceptance.

The consequential transitions are manifest publication to plan and report, reviewed paths to actual filesystem mutations, capacity
proof to source staging, destination rename to durable item result to report, and terminal status to final journal page. Validate
each producer, identity, reader and interruption window before treating the transition as complete.

## Runner state

All implementation and automated verification stages are complete. Physical H: and SMB acceptance remain tracked by
the separate active endpoint autonomous recovery plan.

## Stages

| Stage and status | Work, evidence, and completion criterion |
| --- | --- |
| 1. Comment audit — Completed | Inventory authored classes, interfaces, enums and records, including nested types and test helpers. Add responsibility headers and document significant contracts, WPF mechanics and safety ordering where needed. Compare C# tokens before and after to verify behavior preservation. Record SOLID and reuse observations. Keep the comment delta independently reviewable. |
| 2. Focused architecture review — Completed | Trace path namespace and physical identity at admission, source staging, destination rename and recovery. Trace capacity from probe through dispatch proof and release. Record current and target owners, tradeoffs, supported deployment combinations, and remaining physical verification. Confirm the smallest viable enforceable mutation and capacity contracts before implementing Stages 4 and 5. |
| 3. Scan and filename truthfulness — Completed | Make the manifest reader require a complete ordered document and matching counts. Prevent CLI compare/plan and managed preparation from treating scan errors as absence. Keep the failed pair inspectable and isolate independently valid pairs. Preserve exact filesystem names in manifests and plans. Test interrupted and erroneous manifests, empty complete scans, and a real leading-space filename through execution. |
| 4. Physical write ownership and capacity — Completed | Resolve and check individual targets and staging against authoritative roots. Protect mutation paths at the Windows filesystem boundary, including the default endpoint policy and diagnostic CLI. Require sufficient capacity for the source batch to stage ahead and keep shared-volume reservations until terminal settlement. Exercise same-volume aliases, descendant junctions, disjoint paths, and an overwrite batch where destination verification lags. |
| 5. Commit and cancellation recovery — Completed | Preserve the actual displaced file or deny the overwrite if the operation cannot safeguard the approved prior destination. Keep checksum and same-volume guarantees. Recover any issued rename intent before declaring the row cancelled after restart. Cover crash before and after rename, stale destination, timestamp recovery, ambiguous evidence and duplicate replay. |
| 6. Terminal activity — Completed | Keep Jobs polling until the last single-run or group-child journal page has been observed. Preserve bounded activity and selection versioning. Test terminal status before journal drain and cursor reset. |
| 7. Documentation and integrated verification — Completed | Review the fixes at their intended entry points, build and run the complete standard suite, and rerun noninteractive integration checks. Update safety, recovery, architecture and CLI documentation for observed behavior. Keep the release acceptance checkpoint visible for physical H: and SMB verification. |

Targeted checks act as stop points per stage. Isolate each behavior change and its regression test so an unsuccessful stage can be
backed out without undoing other fixes. Coordinate deployment of updated Orchestrator and endpoint binaries if dispatch or durable
state semantics change. Preserve live job artifacts and resolve unsupported or ambiguous recovery evidence explicitly.

## Final User Test Instructions

From the repository root, build with `dotnet build AegisSync.slnx -m:1 -nodeReuse:false` and run
`dotnet test AegisSync.slnx --no-build -m:1 -nodeReuse:false`. For physical acceptance, use the
[isolated two-pair fixture](../../../docs/PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h)
with disposable data and distinct job, staging and payload roots. Also exercise the actual SMB mappings.
Observe an overwrite batch delayed on AEGIS, an interrupted rename followed by Cancel and restart, a
destination path redirected into the source, and a completed run with a journal backlog. The source must stay intact.
Verify the approved destination and old-file evidence, the source and destination endpoint results, the job action
journal, the final Markdown and JSON reports, and the final Jobs activity rows. Keep artifacts for inspection and use
the normal previewed cleanup when finished. Physical and interactive acceptance status is recorded at closure.

## Completion log

- 2026-12-12 — Created from the whole-solution review and confirmed scope.


## Focused architecture review

Reviewed baseline: `8ec4589`, with the comment-only pass applied. Scope: physical write ownership and staging capacity
for diagnostic CLI execution, shared-workstation service runs, and the separate FIREBIRD/AEGIS SMB topology.

### Findings and decisions

- **Critical, physical ownership.** A plan revision and endpoint signature establish intent. Root normalization and volume
  grouping do not establish where each target's parent resolves. The diagnostic CLI did not perform the managed physical-root check,
  and the default endpoint filesystem allowed writes through a redirected descendant. This conflicts with SR-FILE-001.
  Application owns comparison of actual write parents and staging roots against approved source roots. The mutating host
  owns pinning the Windows path components before its I/O. Use the existing Windows path policy mechanics for structural
  checks in every write mode. A configured allowlist remains an independent, narrower rule.
- **High, capacity proof.** The current serial simulation lets a prior overwrite release bytes before the next stage.
  FIREBIRD and AEGIS are independently scheduled. Their relative speed is not an admission precondition. Carry the sum of
  approved incoming bytes per volume and the configured reserve until settlement. This is conservative for shrinking
  overwrites, sparse files and compressed files. It avoids per-file dispatch or a new distributed credit ledger. Keep serial
  capacity rules for the diagnostic executor.
- **High, finalization evidence.** The prior destination could change after revalidation, and Cancel could settle a row before
  reading its rename intent. Preserve the actual displaced file on the same volume, correlate it with the prior destination,
  and retain ambiguous evidence. Reconstruct a committed replacement before publishing a cancelled row. The destination
  endpoint owns these checks. The Orchestrator remains responsible for result reconciliation and reports.

| Boundary | Authoritative input | Consequential reader or write | Recovery and evidence gap |
| --- | --- | --- | --- |
| Review and dispatch | Reviewed plan revision, mapped endpoint paths and physical parents | Orchestrator admission and signed source/destination requests | Resolve again before dispatch. Role-local Windows writes must pin their own parents. |
| Source staging | Durable volume reservation and signed source item | FIREBIRD writes a closed stage and publishes source proof | AEGIS must not finalize an open stage. Endpoint restart can reuse a closed proof or restage the item. |
| Destination commit | Signed item, source proof, stage identity and finalization intent | AEGIS publishes the actual final and displaced identities | Recover pending evidence before interpreting an operator Cancel. Leave changed or ambiguous evidence inspectable. |
| Job settlement | Terminal endpoint results and evidence | Orchestrator releases the job reservation and publishes reports | A paused or unobservable run still owns capacity. Completed rows in cancelled jobs retain their result. |

Layering and endpoint roles remain coherent. The UI presents approval and observation. Application owns admission and
recovery decisions. Infrastructure resolves Windows identities and performs the I/O. There is no separate database,
installer or remote-command execution surface in this review. A local junction and a live SMB mapping exercise different
filesystem views. Validate Windows link and identity behavior locally, and keep physical process restart and cross-machine
alias and capacity checks open until the configured FIREBIRD/AEGIS environment is exercised.

### SOLID and reuse findings from the comment audit

- `EndpointWorkService` owns the work claim, control transitions, staging, destination finalization, and result publication.
  Its standalone and batch destination paths repeated preconditions. Reuse scoped destination-path checks and source-proof
  binding during cancellation recovery. Keep the claim, item retry and verified commit lifetimes explicit. A broader split
  is a candidate for refactor planning after restart scenarios cover the current behavior.
- CLI compare, CLI plan and the wizard repeated manifest selection and comparison policy. Share one Application comparison
  entry point so callers cannot treat missing scan evidence differently. Narrow comparers can stay independent of manifest
  persistence.
- `IFileSystem` serves artifact stores, copy execution, and Windows payload safety. A future interface split can keep
  same-volume commit and file identity contracts out of metadata-only callers. Prefer composition at the payload and journal
  boundaries. A shared base class across roles or ViewModels has no stable common lifecycle here.


### Implementation and verification record

- 2026-12-12 — Audited 924 authored C# declarations in 436 source and test files. All have responsibility headers.
  Syntax comparison against the baseline confirmed 353 updated files contained comment changes only. The remaining
  C# changes are the approved implementation and regression tests.
- 2026-12-12 — Completed the focused source architecture review and implemented all seven findings. The active
  recovery plan retains live H: restart and separate-machine SMB acceptance. Use a consistent direct UNC address
  for each shared storage location. Ruben confirmed that no existing data or in-flight work requires migration or recovery across versions.
- 2026-12-12 — Built all 16 projects with zero warnings and errors. The standard test suite passed 1,150 tests.
  The isolated service preparation smoke test and 2,000-file deep verification sample passed on opt-in runs.
  Interactive WPF smoke tests and physical endpoint acceptance were pending at this checkpoint.
- 2026-12-12 — CLI probes confirmed that a missing footer and a recorded scan error each return exit code 2
  and leave an existing plan intact. A verified overwrite preserved a leading-space filename and removed its
  attributed backup after completion. Windows integration and fault-injection tests cover the identity checks
  and restart between displacement, installation, and item state publication.

- 2026-12-12 — Franz Ruben Mannstaedt ran both interactive WPF smoke tests in Release with
  `AEGISSYNC_RUN_UI_TESTS=1` and the WpfSmokeTests filter. VSTest reported 2 passed, 0 failed,
  and 0 skipped in 14 seconds. Physical H: restart and separate-machine SMB acceptance remain pending.
