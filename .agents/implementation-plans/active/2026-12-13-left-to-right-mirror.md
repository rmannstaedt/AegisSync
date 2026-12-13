# Left-to-right mirror

**Status** Active  
**Created and updated** 2026-12-13  
**Related work** Phase 10.5 in [AegisSync-ImplementationPlan.md](../../../docs/AegisSync-ImplementationPlan.md)

## Goal and current behavior

Add a reviewed left-to-right mirror for folder pairs. A completed mirror should have the same in-scope relative files, file contents, and directory structure on the right as on the left. The left remains authoritative.

The 0.93 beta run `6fea45b672fe0ff93960f2f080636fb1` for `Sync test 2` completed with 21 `Report / MissingLeft` entries. The saved pairs use `ReportOnly`. `OneWayLeftToRightPlanGenerator` always maps right-only entries to Report, and the preparation director currently uses `ReportOnly` when it builds a pair. The existing `DeletePolicy` enum names removal policies, but the reviewed action set and signed endpoint protocol have no mirror removal operation. The scan currently provides file inventory, so matching empty directories also requires a directory inventory.

The operator explicitly enables mirroring for a folder pair and approves the removal rows in Review. Copy/update pairs and saved definitions that have not opted in retain their existing policy. Keep-both conflict processing, two-way synchronization, ACL synchronization, and unattended cleanup of recovered files are outside this work.

## Decision required

Franz Ruben Mannstaedt chose permanent removal with the destination Windows Recycle Bin preferred when available. Run in the existing Review dialog approves the exact included removal actions. Review presents the removal count, possible permanent deletion, and applicable safety findings on that same screen.

## Ownership and safety

- Domain represents the policy, reviewed actions, and required evidence. Orchestrator owns inventory completeness, mirror planning, safety assessment, approval binding, and outcome aggregation. FIREBIRD observes the left. AEGIS alone commits changes on the right. Presentation and CLI expose the decisions and status.
- A missing, inaccessible, cancelled, or incomplete scan gives no basis for removal. A valid scan of an intentionally empty source is distinct and can proceed only with explicit approval of the resulting mass-removal plan. Recheck source absence and destination identity near execution. A reappearing source path, replaced destination object, or unverifiable observation requires fresh preparation or a truthful blocked result.
- Reserve removal targets and, where applicable, recovery paths as writes even for removal-only plans. Check canonical ownership across folder pairs, staging, active jobs, and endpoint path mappings. Use the existing endpoint-local path and identity checks. Include only precise reviewed paths and remove directories only when empty. Order approved replacements of file/directory conflicts against their dependent actions.
- Persist and sign endpoint requests before publication. Bind each request to the approved plan, its preconditions, and its operation identity. Keep result and recovery evidence through restart. Recognize completion only from attributable durable evidence and preserve ambiguous outcomes for inspection. Keep existing copies on their normal checksum-before-finalization path.
- Treat ordinary Fast comparison as a size-and-timestamp comparison. Provide a checksum-based basis for any claim that a completed mirror matches file contents. Reports distinguish copied, removed, recovered, skipped, pending, and failed actions. Report-only success describes completed reporting.

## Stages

1. **Decision and preparation contract**. Record the chosen policy and the scope of equality. Carry the explicit folder-pair mirror policy through profile storage, preparation, CLI and UI, and revision binding. Define the directory inventory representation and its validation. Characterize existing copy/update behavior and older saved plan interpretation before changing readers. Gate implementation on the policy choice.
2. **Planner, Review, and admission**. Generate the selected first-class actions from authoritative complete inventory. Cover right-only files, empty directory differences, and file/directory conflicts. Expose action counts, exclusions, and specific approval in Review. Extend suspicious mass-change policy and canonical write reservations, including removal-only jobs. Keep operation dispatch blocked until endpoint execution and recovery are verified. Test forged or stale approval, incomplete observation, intentional empty source, and overlapping physical roots. The rollback point is the existing copy/update admission path.
3. **Endpoint execution and recovery**. Add the signed removal operation and endpoint result projection. Revalidate exact source absence and destination preconditions, use pinned destination-local paths, and persist the removal intent before mutation. Verify request rejection for unsupported endpoints, unsigned work, changed objects, and stale evidence. Test interruption before mutation and after mutation but before result publication, cancellation, retry, and a removal-only run. Hold release until every recovery case has attributable results.
4. **Verification and documentation**. Exercise the normal profile, Prepare, Review, approve, run, and reopen report workflow with real local services and disposable files. Check original copy/update behavior, mixed copy/removal, recovered run status, and meaningful status when a row is left unapproved. Run a focused architecture, code, and UI review, then update the formal requirements, roadmap, workflow, and safety/recovery docs. Run `dotnet build AegisSync.slnx -nodeReuse:false` and the relevant service, infrastructure, presentation, and CLI tests.

## Final User Test Instructions

Manual acceptance after implementation is pending. From the AegisSync checkout, build and launch the documented test stack with fresh binaries. In a disposable pair, copy a few files left to right, then remove a file and an empty directory on the left and change another file. Enable mirroring, prepare again, and check that Review identifies and differentiates the precise removal and copy entries. Skip one removal once to confirm it is retained and reflected in the result. Prepare again, approve the remaining work, and confirm filenames, file hashes, and directory structure agree across the test trees. For the recovery policy, inspect the recovered file and its original path in the report. Repeat with a healthy empty left root and with a deliberately unavailable test source to check the different outcomes. Keep the approved plan and report for acceptance. Clean up only the directories created for the test.

## Runner state

Stage 1 is active. The removal policy and single-Run approval decision are recorded. Verified the existing report-only behavior in the live test report and traced its planner, profile setting, and endpoint boundaries on 2026-12-13. Implementation starts with the configuration and reviewed plan contract.
