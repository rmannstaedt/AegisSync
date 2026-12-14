# Phase 11 — One-way right-to-left

**Status** Active. Implementation and automated verification complete. Live acceptance pending.  
**Created and updated** 2026-12-13  
**Related work** [Product roadmap, Phase 11](../../../docs/AegisSync-ImplementationPlan.md#phase-11---one-way-right-to-left)

## Goal and decisions

Finish the right-to-left choice already offered in the desktop app. The right side becomes authoritative. AEGIS supplies source evidence and stages approved copies. FIREBIRD verifies the payload locally and commits approved changes on the left. The two endpoint identities and the left and right columns remain fixed. A job may contain pairs in either direction when the physical path and capacity checks permit it.

Apply the existing one-way policies in both directions. **Mirror** makes the destination match the supported source tree after Review approves the specific changes. **Keep** preserves and reports destination-only items. Mirror prefers the receiving endpoint account's Recycle Bin and retains the existing permanent fallback. New desktop pairs use the existing Mirror default. Saved policy and direction remain explicit. Two-way baseline, quarantine, and rename policies are separate roadmap work. The owner deferred live acceptance until a later session and authorized Phase 11 implementation and automated verification meanwhile.

## Boundaries and risk checks

- Domain supplies the mapping between direction, sides, and managed endpoint identities. Preserve left and right paths and the mode in reviewed plans. The revision binds them together.
- Orchestrator validates direction and paths, scopes source proof and destination work, reserves capacity on the actual receiver, and signs the existing direction-bearing request shapes. The same worker code verifies and commits on whichever endpoint owns the reviewed destination. `DestinationStagingRoots` supports a separate directory for each receiver in each process's namespace. Local diagnostic copy remains separate.
- Run control and recovery route operations using durable direction from the approved run. Endpoint results and item proofs must match the reviewed operation, endpoint, direction, path, and checksum as applicable. Never use a default left-to-right interpretation for a malformed stored direction.
- No new execution topology or artifact family. Existing left-to-right data retains its meaning. Run matching builds on the orchestrator and both endpoints to use right-to-left.
- UI presents the correct arrow, paths, existing/missing sides, action counts, safety findings, and destination policy before approval. Mixed directions need per-pair context.

## Implementation stages

1. **Direction, preparation, and admission**. Add one shared direction mapping. Update plan generation, manifest and mirror selection, preflight, capacity, and cross-pair path reservations. Check both directions, a missing authoritative root, target-only policy, and mixed-direction source protection. Build and verify Domain and Application. Rollback point is before enabling dispatch for the new direction.
2. **Endpoint execution, control, and recovery**. Route signed batches, stage/publish/prove with the existing protocol, and reconcile or resume using the approved endpoint roles. Verify endpoint identity, path checks, mirrored removal evidence, correct source read-only behavior, and control delivery. Use disposable two-endpoint integration fixtures with both directions and restart-sensitive assertions.
3. **Desktop, CLI, and documentation**. Finish Review row text and approval context, the folder-pair policy header, and local CLI plan and diagnostic execution. Run focused code, architecture, and UI reviews, refresh the formal docs and user guide, and verify the full solution. Rollback remains a source revert before deployment. Keep live acceptance pending at the owner's request.

Review checkpoints are runner checks. Continue to the next authorized stage after the checks pass.

## Final User Test Instructions

From the repository, build and launch matching binaries for the Orchestrator and both endpoints
using the [test stack](../../../docs/PROJECT-GUIDE.md#isolated-two-pair-acceptance-on-h).
Create a disposable pair with a right-only file, different contents at a shared file path, and a left-only file.

1. Select **Right to left** and **Keep** under **Dest. only**, save, and prepare the run. Review should
   show leftward copy arrows and a report for the left-only file. Run the reviewed plan. Confirm the
   copied contents by SHA-256 and check that the right-side files and the left-only file are intact.
2. Select **Mirror** and prepare again. Check that removal is shown on the left. Approve with **Run**
   in Review and inspect the FIREBIRD-side outcome in the report. Repeat with a deliberately missing
   right root and confirm the pair cannot generate a removal plan.
3. Use a larger right-to-left copy to restart AEGIS during copy or FIREBIRD during verification.
   Reopen the retained Review and check that the original run finishes and distinguishes recovery from
   routine **Copied and verified.** Next, use the [two-machine staging configuration](../../../docs/PROJECT-GUIDE.md#separate-machine-paths-and-staging)
   when testing on the target network.

Keep the run IDs, approved plan, job's `endpoint-dispatch` directory, and final reports for acceptance.
Use disposable roots for destructive mirror cases and clean up those test directories only.

## Runner state

Stage 1 completed on 2026-12-13. The Release Domain and Application builds succeeded. The
filtered Application test run passed 91 tests covering generation, preparation, admission, and
preflight. The reverse planning regression verifies physical display sides and source/destination
proofs.

Stage 2 completed on 2026-12-13. The Release Service build and 18 focused Windows integration
tests passed, including both Mirror directions, Keep reporting, mixed-direction path admission,
signed mirror recovery, and independent control delivery. The initial reverse Mirror test exposed
a left-to-right-only check at the HTTP entry point. The entry point now validates the saved
direction and accepts either one-way mode.

Stage 3 completed on 2026-12-13. Review displays the physical paths and metadata with the correct
direction arrow, states the destination that Mirror can change, and retains direction when reopening
a plan. CLI `plan --mode oneway-rl` and diagnostic `execute` were exercised together, including
direction-aware interrupted-stage cleanup. The focused architecture and code checks traced direction
through saved definition validation, sealed dispatch, physical root/capacity reservation, endpoint
control, result reconciliation, and reports. The UI checks used compiled WPF markup and ViewModel
tests. The formal docs and PDF guide were refreshed, and the five edited PDF pages were rendered
and inspected.

`dotnet build AegisSync.slnx -c Release -m:1 -nodeReuse:false` passed with zero warnings and errors.
`dotnet test AegisSync.slnx -c Release --no-build --no-restore -m:1 -nodeReuse:false` passed
1,191 tests with six opt-in skips. The full suite used Windows access for disposable junction,
named-pipe, and Recycle Bin fixtures. The per-endpoint staging test checked both directions and
the recorded receiving endpoint's holding path.

The owner deferred live acceptance. Keep this plan active with the prior Mirror and recovery plans
until the relevant physical drive and SMB checks are accepted.

