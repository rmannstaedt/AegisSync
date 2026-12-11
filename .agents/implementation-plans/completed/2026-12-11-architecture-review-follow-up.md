# Architecture Review Follow-up

Status: Completed
Created: 2026-12-11
Last updated: 2026-12-11
Owner: AegisSync
Plan file: `.agents/implementation-plans/completed/2026-12-11-architecture-review-follow-up.md`

## Goal

Resolve the eight findings from the architecture review of 0.92 beta. Preserve the existing
UI, Orchestrator, FIREBIRD, and AEGIS ownership boundaries, reviewed plan revisions,
checksum proof, and durable completion ordering.

## Scope and decisions

- Enforce one-way source preservation across children of an admitted group. The group continues
  to represent independently reviewed pairs. Check path overlap before publishing any child.
- Preserve the shared-workstation control policy and immediate endpoint interruption on Pause.
  Add concurrency checks to saved job definitions and report the control decision actually made.
- Keep terminal endpoint results authoritative. Make transient observation recoverable and keep
  deep-verification polling and desktop live activity bounded.
- Use the existing batch copy path as the sole Orchestrator path for runnable copy actions.
  Keep the endpoint request protocol and the CLI's isolated diagnostic execution in scope only
  where required by these fixes.
- No up-front user decisions are pending. The existing active recovery acceptance plan tracks
  separate physical tests. It is not being run as part of this plan.

Related guidance: [System architecture](../../../docs/AegisSync-SystemArchitecture.md),
[Safety requirements](../../../docs/AegisSync-SafetyRequirements.md),
[Resume and recovery](../../../docs/AegisSync-ResumeRecoveryDesign.md),
[UI behavior](../../../docs/AegisSync-UIBehaviour.md), and
[product decisions](../../context/decisions.md).

## Boundaries and refactor verdict

Application admission owns cross-pair policy. Infrastructure owns file transport observation,
activity decoding, and atomic profile storage. The Orchestrator owns named-job and control
mutations. Presentation owns observation cursors and viewport data. Reuse an artifact-read
seam where preparation and execution have the same transport requirements. Keep policy
decisions at their callers. Remove the unreachable single-file executor path after checking
its callers and existing batch coverage. Both changes reduce divergent behavior using the
existing components and interfaces as far as practical.

## Execution and review

Verify each stage before continuing. Record actual test results and inspect changes at the
admission, endpoint, API, and presentation boundaries. Code-review the staged fixes, use the
architecture-review ownership checks for transport and storage, apply the UI review checks to
command state and row observation, and refresh the relevant documentation at closure.

### Stage 1 — Group admission safety (finding 1)

- [x] Add a group-wide source/write and destination/write overlap check before staging.
- [x] Verify conflict rejection leaves the queue and group store untouched. Verify shared
  read-only sources and disjoint roots remain admissible.

The safety check belongs in Application. Verify through the Orchestrator HTTP contract. Review
before proceeding. Rollback is confined to the new group validation and its tests.

### Stage 2 — Endpoint result observation (finding 2)

- [x] Make optional artifact reads tolerant of disappearance and transient access errors.
- [x] Recheck terminal evidence around working-request transitions and preserve result identity checks.
- [x] Verify a publication race and temporary I/O failure through the file-backed preparation client.

Reuse terminal read rules where practical. Preserve pickup and cancellation semantics and signed
request publication. Review the endpoint artifact boundary before proceeding.

### Stage 3 — Bounded deep-verification activity (finding 3)

- [x] Read activity via bounded byte-cursor pages and preserve incomplete appends for the next poll.
- [x] Coalesce synchronous snapshot writes and batch activity writes with bounded buffering.
- [x] Verify cursor behavior, terminal activity, and polling work on a large journal.

Keep complete activity discoverable and checksum work independent of observation issues. Verify
Infrastructure paging and Application hashing behavior before proceeding.

### Stage 4 — Shared-workstation mutation outcomes (findings 4 and 5)

- [x] Publish profile files atomically and carry a revision from the profile read through edits
  and deletes. Surface stale versions without losing the saved definition or the operator's draft.
- [x] Return the effective durable control decision from the same mutation and respect a pending
  cancellation in the UI's control availability.
- [x] Verify concurrent edits, interrupted saves, stale deletes, and superseded commands.

Review the HTTP contract, durable artifacts, and WPF command state before proceeding.

### Stage 5 — Run display correctness and cost (findings 6 and 7)

- [x] Read or finish draining event pages after the relevant terminal state is observed.
- [x] Bound the Jobs view's retained activity while keeping plan review and reports available.
- [x] Verify a run that finishes between polls and activity beyond the retained window.

Keep review and Jobs read models tied to their selected run. Review command state and observable
collections before proceeding.

### Stage 6 — Consolidate copy execution (finding 8)

- [x] Remove the private unreachable single-file copy path and its exclusive helpers.
- [x] Verify the production batch path, ignored and non-copy actions, and executor tests.

Review the endpoint scheduling and finalization boundaries. Keep supported endpoint operation
requests and diagnostic workflows available.

### Stage 7 — Integrated verification and documentation

- [x] Document group path admission, observation costs, named-job revisions, control outcomes,
  live retention, and the bounded event API.
- [x] Build and test `AegisSync.slnx`, check diff and references, and review all eight findings
  against their acceptance criteria.
- [x] Record results and archive the completed plan with the matching solution entry.

## Final User Test Instructions

From the AegisSync repository root in PowerShell with the .NET 11 SDK, run the build and
the automated suite. The Windows filesystem and pipe tests need access to create temporary
NTFS junctions, hard links, and named pipes.

```powershell
dotnet build AegisSync.slnx -m:1 -nodeReuse:false
$env:AEGISSYNC_RUN_PERF_TESTS = '1'
dotnet test AegisSync.slnx --no-build -m:1 -nodeReuse:false
```

The regression tests cover cross-pair admission before publication, transient endpoint reads,
bounded journal and UI activity, versioned job updates, and effective control outcomes.
The [CLI reference](../../../docs/AegisSync-CliReference.md#orchestrator-http-surface) describes the
revision and event-page contracts. For a live check, launch the
[isolated H: stack](../../../docs/PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h) with fresh
scratch data. Submit a group whose first pair would write a file under the second pair's source.
Expect a path conflict before a new group or child appears in Jobs. Then submit two disjoint
pairs. Expect verified files, final reports, and `Run succeeded.` in Review. Follow the
guide's cleanup steps for the isolated stack. Physical restart acceptance is tracked in the
[endpoint recovery plan](../active/2026-06-14-endpoint-autonomous-restore-recovery-plan.md).

## Runner state

Next stage: Complete

## Completion log

- 2026-12-11 Completed preflight against the current checkout and product decisions.
- 2026-12-11 Stage 1 passed all 46 `OrchestratorHttpContractTests`. The stage compares approved
  write paths and permits disjoint writes into a shared destination. Cases cover a nested
  source overlap, a case-insensitive duplicate target, and a file/directory collision.
- 2026-12-11 Stage 2 passed all 28 preparation and execution file-client tests, including an
  exclusive progress-file handle and delayed result visibility after the request marker moved.
- 2026-12-11 Stage 3 passed 111 focused tests across Application, Infrastructure, and Service.
  Coverage includes a 128 MiB journal prefix, an incomplete append, and 500 file activity pairs
  with batched writes. Recent wizard activity is capped at 256 rows. Terminal reports use manifest
  evidence and do not wait for the UI to consume the activity journal.
- 2026-12-11 Stage 4 passed 168 focused Service, Infrastructure, and Presentation tests.
  Concurrent editors received one commit and one conflict. A cancelled write left the original
  bytes in place. A later Pause reported the existing Cancel result, including its durable revision
  when available.
- 2026-12-11 Stage 5 passed 139 focused Presentation tests. Review observes terminal status before
  reading its final page. Jobs keeps a 256-entry window for each live collection and can show a
  file again when it receives a new event after eviction.
- 2026-12-11 Stage 6 passed 48 focused executor, submission, and resume tests. The Orchestrator
  now has one copy dispatch path. The endpoint artifacts and diagnostic executor keep their
  existing contracts.
- 2026-12-11 Stage 7 built the .NET 11 solution with zero warnings and errors. The isolated test
  run with Windows filesystem and pipe access passed 1,110 tests, including the opt-in performance
  test. The additional preparation ViewModel smoke test passed against the isolated Orchestrator
  and both endpoint services. Two interactive WPF smoke tests and physical H: restart acceptance
  remain pending. The initial sandboxed test run could not create the NTFS junction, hard link,
  or Windows named pipe used by three tests. All three passed on the rerun.

