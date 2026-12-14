# Phase 14B–D — Operational hardening

**Status** Implementation and local verification complete. Installed acceptance pending under 14A.
Created and updated 2026-12-14. Ruben requested the remaining Phase 14 work.
Codex implements and verifies it against the [roadmap](../../../docs/AegisSync-ImplementationPlan.md#phase-14---operational-hardening).

## Goal and decisions

Make approved work progress under queue contention, give the operator a current view of service
activity, and support maintenance before and after the acceptance installation. Use the existing
workstation control pipe and installed CLI. Keep the desktop as the confirmation surface for Clear
setup. The roadmap and the completed two-way plan put calendar jobs in the backlog. No automated
approval, retention deletion, new trust policy, Phase 15 benchmarks or new durable formats.
No unresolved implementation decisions. Deployment accounts and the two physical hosts remain
operator inputs for [14A](../active/2026-12-14-acceptance-installer.md).

Read AGENTS.md, README.md, docs/PROJECT-GUIDE.md, the design, requirements, architecture, safety,
recovery and CLI references, .agents/context and the architecture, coding, persistence and
service-and-job standards. Use plan-runner, code-review, architecture-review and documentation-refresh.

## Scope and verification

1. **14B · Scheduler implementation and tests.** The Orchestrator currently polls the first four
   filenames even if they all lack a committed group receipt. Give waiting candidates a fair turn,
   keep both four-slot limits, isolate transient queue failures and preserve cancellation and shutdown
   draining. Exercise real held group files followed by runnable work, observation, recovery and
   cancellation in Service.Tests. Preserve the worker lease, admission checks, endpoint scheduling,
   signed dispatch, verification, durable claims and reports. No automatic replay of ambiguous work.
2. **14C · Observability and maintenance implementation and tests.** Keep health cheap. Sample
   scheduler activity in the host and report recovery, spool observations and work that prevents
   maintenance via the local control channel. Reuse the setup gate and authoritative work records
   in Application, with file reads in Infrastructure. Add CLI text and JSON checks and a read-only
   preview using existing targets. Fail visibly on missing state and unavailable services. Exercise
   the real channel with idle, busy, unavailable and recovered states and check that preview preserves
   data. A point-in-time check grants no cleanup authority and cannot guarantee workers are online.
3. **14D · Operator guide, review and delivery.** Document maintenance, restart, acceptance evidence,
   failure handling and the existing revision-bound cleanup workflow. Update CLI, roadmap, system
   docs, solution and context. Verify the Release build and full suite, local process smokes,
   and published CLI against disposable storage. Rebuild the 14A x64 installer with matching binaries
   and offline instructions. Record its hash and separate local evidence from installed-host acceptance.

Use `dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false` and
`dotnet test AegisSync.slnx -c Release --no-build -m:1 -nodeReuse:false`. Run focused tests for
each stage and continue after review. Stop dependent work on safety or verification failures.
Rollback uses the previous matched kit with retained data and no manual edits to queue or job state.

## Final User Test Instructions

1. Use disposable storage and install the same kit on both machines using the
   [acceptance guide](../../../docs/AegisSync-AcceptanceInstallation.md). Verify the hash, build ID,
   registered roles, operator account, pairing and spools. Start endpoints before the Orchestrator.
2. From the control machine's installation directory run
   `.\Cli\aegissync.exe maintenance check` with the configured selector (default 51428).
   After the first polls expect **Idle** and both spools reachable. Check worker services locally.
3. Submit a reviewed copy large enough to observe. Look for **Busy** and the run ID. During
   accepted work `.\Cli\aegissync.exe maintenance preview --target WizardScratch` should return
   exit 2. Follow the [restart procedure](../../../docs/AegisSync-Operations.md#restart-and-collect-evidence).
   Verify the same run in Review, endpoint proofs, final hashes, reports and baseline when applicable.
4. Run `.\Cli\aegissync.exe maintenance check --wait-seconds 120`. After settlement expect exit 0.
   Repeat the preview, inspect the entries and check that all original data remains intact.
   Do not confirm Clear setup for this check. Preserve the logs and follow the removal procedure.
   Installed lifecycle, restart and separate-host SMB checks remain pending under 14A.

## Completion log

- 2026-12-14. Selected the remaining roadmap scope. Confirmed uncommitted group files can fill the
  entire first polling window. Windows Sandbox and Hyper-V VM tooling are unavailable here.
- 2026-12-14. 14B implemented. FairWorkQueue gives both Orchestrator polling loops a bounded
  turn for each waiting identity. Queue enumeration failures back off and retry. The new four-held
  child regression timed out at 15 seconds before the change, then finalized the later payload
  while retaining all four staged envelopes. Release Service.Tests filtered to DeferredRunObserver,
  OrchestratorDeferredCompletion, OrchestratorHostedServiceStartup and OrchestratorHttpContract
  passed 62 tests. Reviewed lease, cancellation, receipt validation and shutdown boundaries.
  Next is 14C. The existing display lists silently omit unreadable records. Maintenance needs
  strict reads to avoid claiming inactivity or allowing cleanup when work cannot be assessed.
- 2026-12-14. 14C implemented in the service, Application maintenance checks, Infrastructure
  stores and control client, and CLI. Health samples the two scheduler loops without filesystem
  reads. The on-demand check shares cleanup's gate and shows up to ten IDs per category. Both
  preview and confirmation block on unreadable records. No new mutation command or artifact.
  Release Service.Tests filtered to MaintenanceCheckTests and Setup_ passed 15 tests, including
  an actual local Windows pipe, lost and restored spool, held claim and unreadable records.
  All 28 CLI tests passed. Checked both help pages and a one-second unavailable pipe timeout
  (exit 1). Next is the 14D integrated verification, operator guide and matching kit.
- 2026-12-14. 14D complete locally. The Release build above had zero warnings and errors.
  The full suite passed 1,240 tests with seven opt-in skips. With `AEGISSYNC_RUN_UI_TESTS=1`,
  both `RunPreparationViewModelSmokeTests` passed separately. Reviewed project references,
  shared service launchers, the two polling loops, setup and admission serialization, strict
  job/task records, pipe selectors, read-only CLI requests, redaction and installer contents.
  Maintenance reads compact task identities and statuses. The desktop still owns confirmation.
  Domain, endpoint trust and sync policy, proof checks and recovery formats are unchanged.
- 2026-12-14. Added the offline operator guide and CLI reference to the x64 installer.
  `.\installer\build-installer.ps1` produced `20261214T084419Z-03859bd3` under
  `artifacts/acceptance-installer`. Verified all three executable hashes and runtime payloads.
  Setup SHA-256 `59BD5C77E49CD40C8FD24A20486AA26CD1408BC2F038DB27733EDF994BEAFC4B`.
  The sandbox denied a local pipe bind. The authorized retry ran three published console hosts
  and the published CLI over the Windows pipe on one machine. With a disposable profile,
  preview succeeded, an interrupted claim caused Busy and blocked preview, and a forced
  Orchestrator process restart preserved the malformed claim under failed-submissions and
  returned to Idle without removing the profile. Evidence is under
  `artifacts/phase14-smoke-9592ecc17f4344bd991a488b5e0eb67a`. No Windows services were installed.
